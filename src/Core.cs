using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal static class Json {
    public static JavaScriptSerializer Codec() { return new JavaScriptSerializer { MaxJsonLength=32*1024*1024 }; }
    public static object Get(this Map m,string k) { object v; return m!=null && m.TryGetValue(k,out v)? v:null; }
    public static Map Obj(this Map m,string k) { return m.Get(k) as Map; }
    public static string Str(this Map m,string k) { return Convert.ToString(m.Get(k)) ?? ""; }
    public static int Num(this Map m,string k) { int v; return int.TryParse(m.Str(k),out v)?v:-1; }
    public static long Long(this Map m,string k) { long v; return long.TryParse(m.Str(k),out v)?v:0; }
    public static IEnumerable<Map> Rows(this Map m,string k) { return (m.Get(k) as object[] ?? new object[0]).OfType<Map>(); }
    public static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); } }
    public static DateTime Local(long t) { return DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime; }
    public static string Short(string s,int length) {
        s=(s??"").Replace("\r"," ").Replace("\n"," ").Trim();
        return s.Length<=length?s:s.Substring(0,length-1)+"…";
    }
}
public class Quota {
    public int Five=-1, Week=-1;
    public long Reset, Weekly;
    public bool Allowed;
    public string Reason="";
    public static Quota Read(Map r) {
        var q = new Quota();
        var main = r.Obj("rateLimitsByLimitId").Obj("codex") ?? r.Obj("rateLimits");
        if (main==null || (main.Str("limitId")!="" && main.Str("limitId")!="codex"))
            throw new Exception("未找到 Codex 主额度，请检查登录状态");
        bool blocked=main.Get("rateLimitReachedType")!=null || Equals(main.Get("spendControlReached"),true);
        foreach(string k in new[]{"primary","secondary"}) {
            var w=main.Obj(k); if(w==null) continue;
            int used=w.Num("usedPercent"), minutes=w.Num("windowDurationMins");
            if(used<0 || used>100) throw new Exception("额度数据不完整");
            if(used==100) blocked=true;
            if(minutes==300) { q.Five=100-used; q.Reset=w.Long("resetsAt"); }
            if(minutes==10080) { q.Week=100-used; q.Weekly=w.Long("resetsAt"); }
        }
        if(q.Five<0) throw new Exception("未检测到 5 小时窗口");
        if(blocked || Equals(r.Get("ordinaryUsageAllowed"),false)) q.Reason="额度受限";
        else if(r.ContainsKey("ordinaryUsageAllowed") && r.Get("ordinaryUsageAllowed")==null) q.Reason="额度待确认";
        else q.Allowed=true;
        return q;
    }
}
public class RunEvidence {
    public string Thread="",Turn="",Status="";
    public long At;
}
public enum StopPhase { Scheduled, Waiting, Claimed, Sent, Review }
public class StopRule {
    public long At,RetryAt;
    public StopPhase Phase;
    public string Detail="";
}
public class Job {
    public string Id=Guid.NewGuid().ToString("N"), Name="", Kind="prompt", Thread="", Text="", Model="", Effort="", Cwd="";
    public List<string> Files=new List<string>();
    public int Priority=1;
    public bool Enabled=true, Started, Automatic, ReviewRequired, ContinueOnLimit;
    public string HelloResult="";
    public string Status="等待检测", At="08:00", GoalId="";
    public string WatchTurn="";
    public long WaitUntil;
    public long Earliest;
    public long RetryAt;
    public int ConnectionFailures;
    public RunEvidence Evidence;
    public StopRule StopRule;
    public RelayPlan Relay;
    [ScriptIgnore] public bool Running, Ready;
    [ScriptIgnore] public CancellationTokenSource RunCancellation;
    [ScriptIgnore] public string Ticket="";
    [ScriptIgnore] public bool Hello { get { return Kind=="full" || Kind=="daily"; } }
    [ScriptIgnore] public bool StartsNew { get { return Hello || Kind=="newchat"; } }
    [ScriptIgnore] public bool CanScheduleStop { get { return Kind=="resume" || Kind=="goal"; } }
    [ScriptIgnore] public int Rank { get { return Hello?int.MaxValue:Priority; } }
    [ScriptIgnore] public string Label { get { return Kind=="resume"?"普通对话续跑":Kind=="goal"?"Goal 续跑":Kind=="relay"?"双账号接力":Kind=="newchat"?(ContinueOnLimit?"新建对话并续跑":"新建对话并发送"):Kind=="prompt"?(ContinueOnLimit?"发送并自动续跑":"发送提示词"):Kind=="full"?"满额 · 新对话":"每日 "+At+" · 新对话"; } }
    public void Arm(DateTime now) {
        Enabled=true; Started=false; Status="等待检测"; Ready=false; GoalId="";WatchTurn="";WaitUntil=0;
        RetryAt=0;ConnectionFailures=0;ReviewRequired=false;
        var t=now.Date.Add(TimeSpan.Parse(At));
        if (now>=t.AddMinutes(1)) t=t.AddDays(1);
        Earliest=new DateTimeOffset(t).ToUnixTimeSeconds();
    }
}
public class State {
    public List<Job> Jobs=new List<Job>();
    public int PollSeconds=600;
    public WatchOptions Monitor=new WatchOptions();
    public HelloReview Review;
    public bool Unconfirmed;
    public Dictionary<string,string> Continued=new Dictionary<string,string>();
    public bool Paused;
    public bool KeepAwake=true;
    public string RelayUnlockToken="";
    internal bool RelayUnlocked;
    public string LastDay="";
    public string LastUpdateNotified="";
    public long LastHello, LastWindow, FullSince;
    [ScriptIgnore] public bool HasPendingStopRule {
        get { return Jobs.Any(j=>j.StopRule!=null && j.StopRule.Phase!=StopPhase.Sent); }
    }
    [ScriptIgnore] public bool HasActiveWork {
        get {
            if(Jobs.Any(j=>j.Running)) return true;
            if(Paused) return false;
            return Monitor.Enabled || Jobs.Any(j=>j.Enabled && (j.Kind!="relay" || RelayUnlocked)) ||
                Jobs.Any(j=>j.StopRule!=null && (j.StopRule.Phase==StopPhase.Scheduled ||
                    j.StopRule.Phase==StopPhase.Waiting || j.StopRule.Phase==StopPhase.Claimed));
        }
    }
    public State() {}
    public static State New() {
        var s=new State();
        s.Jobs.Add(new Job { Kind="full",Name="自动 Hello",Enabled=false,Status="未启用" });
        return s;
    }
    public void Observe(Quota q,long now) {
        if(q.Five!=100) FullSince=0;
        else if(FullSince==0) FullSince=now;
    }
    public List<Job> ExpireStops(long now) {
        var due=Jobs.Where(j=>j.StopRule!=null && j.StopRule.Phase==StopPhase.Scheduled && j.StopRule.At<=now).ToList();
        foreach(var j in due) {
            j.StopRule.Phase=StopPhase.Waiting;
            j.StopRule.Detail="已到停止时间，等待原对话空闲和满额";
            j.Enabled=false;j.Ready=false;
        }
        return due;
    }
    // A reset time can be missing or move after the first request. Do not
    // treat every newly reported timestamp as a fresh window.
    public bool HelloDue(Job job,Quota q,long now) {
        if(Review!=null && Review.Due>0) return false;
        if(HasPendingStopRule) return false;
        var local=Json.Local(now);
        job.Ticket=local.ToString("yyyyMMdd");
        if(job.Kind=="daily") return now>=job.Earliest && local.TimeOfDay>=TimeSpan.Parse(job.At) && job.Ticket!=LastDay;
        if(q.Five!=100) return false;
        if(LastHello==0) return true;
        if(Unconfirmed && FullSince<=LastHello) return false;
        if(LastWindow>LastHello && LastWindow==q.Reset) return false;
        if(LastWindow>LastHello && now<LastWindow) return false;
        return FullSince>LastHello || now-LastHello>=18000;
    }
    public bool WasSent(Job j) {
        string id;
        return Continued.TryGetValue(j.Thread,out id) && j.WatchTurn==id;
    }
    public void Claim(Job j, Quota q,long now) {
        if(j.Kind=="resume" || j.Kind=="relay") {
            if(j.WatchTurn=="" || WasSent(j)) throw new InvalidOperationException("本轮未经确认或已处理");
            Continued[j.Thread]=j.WatchTurn;
            if(j.Kind=="resume") j.WaitUntil=q.Reset>now?q.Reset:now+Math.Max(60,PollSeconds);
        }
        j.Started=true;
        if(j.Hello) {
            if(j.Kind=="daily") LastDay=j.Ticket;
            LastWindow=q.Reset; LastHello=now;Unconfirmed=false;
            Review=new HelloReview{Id=j.Id,Sent=now,Before=q.Five,Reset=q.Reset};
            j.HelloResult="";
        }
    }
    // Only eligible jobs compete. A busy conversation keeps its place at its priority.
    public List<Job> SelectBatch() {
        var batch=new List<Job>();
        if(Paused) return batch;
        var active=Jobs.Where(j=>j.Kind!="relay" && (j.Running || (j.Enabled && j.Ready))).ToList();
        if(active.Count==0) return batch;
        int rank=active.Min(j=>j.Rank);
        var occupied=new HashSet<string>(active.Where(j=>j.Running).Select(j=>j.Thread==""?j.Id:j.Thread),StringComparer.OrdinalIgnoreCase);
        foreach(var j in active.Where(j=>!j.Running && j.Rank==rank)) {
            if(!occupied.Add(j.Thread==""?j.Id:j.Thread)) { j.Status="对话忙碌"; continue; }
            batch.Add(j);
        }
        return batch;
    }
    public void Recover() {
        if(PollSeconds<1) PollSeconds=600;
        if(Review!=null && Review.Due==0) {Review=null;Unconfirmed=true;}
        foreach(var j in Jobs.Where(j=>j.StopRule!=null && j.StopRule.Phase==StopPhase.Claimed)) {
            j.StopRule.Phase=StopPhase.Review;
            j.StopRule.Detail="上次发送结果待核对";
            j.Enabled=false;
        }
        foreach(var j in Jobs.Where(j=>j.Kind=="relay" && (j.Thread=="" || j.Relay==null || !j.Relay.Bound))) {
            j.Enabled=false;j.Status="请编辑任务并选择原对话和两个账号";
        }
        foreach(var j in Jobs.Where(j=>j.Started)) {
            j.Enabled=false; j.Started=false; j.ReviewRequired=true; j.Status="上次中断，请核对";
        }
    }
}
internal class PointData {
    public long T,Reset;
    public int Five,Week,Interval=30;
    public bool Follows(long previous) {
        return previous>0 && T>previous && T-previous<=Interval+Math.Min(90L,Math.Max(15L,Interval/3));
    }
    public static PointData Nearest(List<PointData> data,double time,double edgeTolerance) {
        int low=0,high=data.Count;
        while(low<high) {
            int mid=low+(high-low)/2;
            if(data[mid].T<time) low=mid+1;
            else high=mid;
        }
        var before=low>0?data[low-1]:null;
        var after=low<data.Count?data[low]:null;
        var nearest=after;
        if(before!=null && (after==null || time-before.T<after.T-time)) nearest=before;
        if(nearest==null) return null;
        bool continuous=before!=null && after!=null && after.Follows(before.T);
        return continuous || Math.Abs(nearest.T-time)<=edgeTolerance?nearest:null;
    }
    public static long FullTime(List<PointData> data) {
        long sum=0;
        for(int i=1;i<data.Count;i++) {
            long dt=data[i].T-data[i-1].T;
            if(data[i].Follows(data[i-1].T) && data[i-1].Five==100 && data[i].Five==100) sum+=dt;
        }
        return sum;
    }
}
}
