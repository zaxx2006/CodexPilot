using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;

namespace CodexPilot {
public sealed class RelayPlan {
    public string FirstHome="",SecondHome="",FirstKey="",SecondKey="";
    public int Account=1;
    public long FirstWait,SecondWait;
    [ScriptIgnore] public string AccountLabel {get {return Account==2?"账号 2":"账号 1";}}
    [ScriptIgnore] public bool Bound {get {return FirstKey!="" && SecondKey!="" && FirstKey!=SecondKey;}}

    internal static string OrdinaryPath(string path) {
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase)) return @"\\"+path.Substring(8);
        if(path.StartsWith(@"\\?\",StringComparison.Ordinal) && path.Length>=7 && path[5]==':' && path[6]=='\\')
            return path.Substring(4);
        return path;
    }
    internal static bool SamePath(string first,string second) {
        return String.Equals(OrdinaryPath(first),OrdinaryPath(second),StringComparison.OrdinalIgnoreCase);
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint GetFileAttributesW(string path);
    internal static bool HasRollout(string path) {
        if(String.IsNullOrEmpty(path) || path.IndexOf('\0')>=0) return false;
        string normal=OrdinaryPath(path);
        if(normal==path) return Path.IsPathRooted(path) && File.Exists(path);
        // Legacy .NET Framework rejects the Win32 extended prefix. Query the
        // original path, including for long names, and pass it to Codex unchanged.
        uint attributes=GetFileAttributesW(path);
        return attributes!=UInt32.MaxValue && (attributes & (uint)FileAttributes.Directory)==0;
    }
    internal bool SameSettings(RelayPlan other) {
        return other!=null && FirstKey==other.FirstKey && SecondKey==other.SecondKey;
    }
    // A just-failed account can still report its old allowance for a short time.
    internal void Exhausted(long now) {
        if(Account==1) FirstWait=now+60; else SecondWait=now+60;
        Account=3-Account;
    }
}

internal static partial class Worker {
    static long Earlier(long a,long b) {
        return b<=Json.Now?a:a<=Json.Now?b:Math.Min(a,b);
    }
    static long RelayReset(Quota quota) {
        return Earlier(quota.Five==0?quota.Reset:0,quota.Week==0?quota.Weekly:0);
    }
    static Outcome RunRelay(Job job,Func<Quota,bool> claim,Action<string> accepted,CancellationToken cancellation,
        Action<string,string,string> observed,Func<string,int,bool> track,ref bool requested) {
        var plan=job.Relay;
        string id=job.Thread,path,failed;
        if(String.IsNullOrWhiteSpace(id)) return new Outcome("请编辑任务并选择原对话");
        if(plan==null || !plan.Bound || !Directory.Exists(plan.FirstHome) || !Directory.Exists(plan.SecondHome) ||
            RelayPlan.SamePath(plan.FirstHome,plan.SecondHome))
            return new Outcome("请重新选择两个不同的已登录账号");

        // The picker and this read use the same default Codex home. Never take a
        // rollout path from the task text or a secondary account's thread index.
        using(var source=new Server(cancellation)) {
            var thread=source.Call("thread/read",new{threadId=id}).Obj("thread");
            if(thread.Str("id")!=id) return Review("无法确认原对话 ID，未发送");
            var latest=Continuation.Latest(source,id);
            failed=latest.Str("id");
            if(failed=="") return new Outcome("未取得原对话轮次，等待核对",true);
            if(job.WatchTurn!="" && job.WatchTurn!=failed) return new Outcome("原对话已更新，未续跑");
            if(track!=null && !track(failed,plan.Account)) return new Outcome("本轮已处理或任务已停止");
            if(Continuation.MayBeRunning(latest) || !Idle(thread.Obj("status")))
                return new Outcome("原对话执行中，正在监测",true);
            if(!Continuation.Limited(latest)) {
                if(latest.Str("status")=="completed") return new Outcome("已正常完成");
                if(latest.Str("status")=="interrupted") return new Outcome("已中断，未续跑");
                return new Outcome("未确认额度中断，未续跑");
            }
            var goal=source.Goal(id).Str("status");
            if(goal!="" && goal!="complete") return new Outcome("原对话有未结束的 Goal，未发送");
            path=thread.Str("path");
            if(!RelayPlan.HasRollout(path))
                return Review("无法确认原对话文件，未发送");
        }

        long next=0;
        bool stale=false;
        foreach(int account in new[]{plan.Account,3-plan.Account}) {
            bool second=account==2;
            string key=second?plan.SecondKey:plan.FirstKey;
            long wait=second?plan.SecondWait:plan.FirstWait;
            using(var server=new Server(cancellation,second?plan.SecondHome:plan.FirstHome,true)) {
                if(LoginAccount.Read(server).Key!=key) return new Outcome("账号 "+account+" 的登录身份已变化，请重新选择");
                var quota=server.Limits();
                if(!quota.Allowed) {next=Earlier(next,RelayReset(quota));continue;}
                if(wait>Json.Now) {stale=true;next=Earlier(next,wait);continue;}
                if(track!=null && !track(failed,account)) return new Outcome("本轮已处理或任务已停止");
                var opened=server.Call("thread/resume",new{threadId=id,path=path,excludeTurns=true,modelProvider="openai"}).Obj("thread");
                if(opened.Str("id")!=id || !RelayPlan.SamePath(opened.Str("path"),path))
                    return Review("接管结果与原对话不一致，未发送");
                quota=server.Limits();
                if(!quota.Allowed) {next=Earlier(next,RelayReset(quota));continue;}
                if(LoginAccount.Read(server).Key!=key) return new Outcome("登录身份已变化，未发送");
                if(!Idle(server.Status(id))) return new Outcome("原对话被占用，等待释放",true);
                var goal=server.Goal(id).Str("status");
                if(goal!="" && goal!="complete") return new Outcome("原对话已有 Goal，未发送");
                var current=Continuation.Latest(server,id);
                if(Continuation.MayBeRunning(current)) return new Outcome("原对话被占用，等待释放",true);
                if(current.Str("id")!=failed || !Continuation.Limited(current)) return new Outcome("原对话已更新，未续跑");
                if(!claim(quota)) return new Outcome("未取得本轮发送权限");
                cancellation.ThrowIfCancellationRequested();
                requested=true;
                string turn=server.Call("turn/start",new{threadId=id,input=new[]{new{type="text",text=job.Text}}},
                    finishRequest:true).Obj("turn").Str("id");
                if(turn=="") return Review("提交结果待核对，未返回轮次 ID");
                if(observed!=null) observed(id,turn,"submitted");
                accepted(id);
                return Monitor(server,job,id,turn,observed);
            }
        }
        return new Outcome("等待任一账号额度恢复",true){NextQuotaCheck=next,BothUnavailable=!stale};
    }
}
}
