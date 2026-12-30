using System;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
// A normal chat has no native Goal. Link each continuation to one exact failed
// turn. Never infer a quota stop from a percentage, free text or HTTP 429.
internal static class Continuation {
    public const string DefaultText="继续执行上次因额度耗尽而中断的任务。请先检查已有进度和生成的文件，从中断位置继续，避免重复工作，直至完成原始任务。";
    public static Map Latest(Server server,string id,bool stopping=false,int timeoutMs=35000) {
        return server.Call("thread/turns/list",new{threadId=id,limit=1,sortDirection="desc",itemsView="summary"},
            stopping?5000:timeoutMs,stopping).Rows("data").FirstOrDefault();
    }
    public static bool Limited(Map turn) {
        return turn.Str("id")!="" && turn.Str("status")=="failed" &&
            turn.Obj("error").Str("codexErrorInfo")=="usageLimitExceeded";
    }
    public static bool SameFailure(Job job,Map turn) {
        return job.WatchTurn!="" && turn.Str("id")==job.WatchTurn && Limited(turn);
    }
    public static bool MayBeRunning(Map turn) {
        // Another app-server's live turn can look interrupted in a disk snapshot.
        return turn.Str("status")=="inProgress" ||
            (turn.Str("status")=="interrupted" && turn.ContainsKey("completedAt") && turn.Get("completedAt")==null);
    }
    public static bool Stop(Job job,string message) {
        job.Status=message;job.Enabled=false;return false;
    }
    public static bool Check(State state,Job job,Map turn,Quota quota,long now) {
        var id=turn.Str("id");
        if(id=="") {job.Status="暂无可核对的轮次";return false;}
        if(job.WatchTurn!="" && job.WatchTurn!=id) return Stop(job,"对话已更新，未续跑");
        job.WatchTurn=id;
        if(MayBeRunning(turn)) {job.Status="监测中";return false;}
        switch(turn.Str("status")) {
            case "completed":return Stop(job,"已正常完成");
            case "interrupted":return Stop(job,"已中断，未续跑");
        }
        if(!Limited(turn)) return Stop(job,"未确认额度中断");
        if(state.WasSent(job)) return Stop(job,"本轮已处理");
        if(!quota.Allowed) {
            job.WaitUntil=0;job.Status="已中断，等待额度";return false;
        }
        if(now<job.WaitUntil) {job.Status="等待额度重置";return false;}
        return true;
    }
}
}
