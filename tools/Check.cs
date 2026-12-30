using System;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal static class CheckApp {
    static void Line(string value) {Console.WriteLine(value);}
    static string Value(string value) {return String.IsNullOrWhiteSpace(value)?"未报告":Json.Short(value,80);}
    static string Id(string id) {return id.Length<=8?id:id.Substring(id.Length-8);}
    static string Time(long t) {return t<=0?"未知":Json.Local(t).ToString("MM/dd HH:mm:ss");}
    internal static string Verdict(State app,Job job,Quota quota,Map thread,Map turn,Map goal,List<ModelInfo> models,string issue,long now) {
        if(!job.Enabled) return "[未就绪] 任务已停用";
        if(job.Started) {
            var proof=job.Evidence;
            bool active=proof!=null && proof.Thread==job.Thread && proof.Turn!="" && job.Status!="准备中" &&
                (proof.Status=="inProgress" || (turn.Str("id")==proof.Turn && turn.Str("status")=="inProgress"));
            return active?"[执行中] 已确认 Codex 启动并执行该轮":"[待核对] 已登记启动，等待该轮的执行证据";
        }
        if(issue!="") return "[未就绪] "+issue;
        if(app.Paused) return "[未就绪] 已暂停调度";
        if(job.Automatic && !app.Monitor.Includes(job)) return "[未就绪] 全局监控已关闭或已排除";
        if(job.Kind=="prompt" && !job.ContinueOnLimit) return "[单次发送] 不是自动续跑任务";
        if(job.Kind!="resume" && job.Kind!="goal" && job.Kind!="prompt" && job.Kind!="newchat") return "[未就绪] 任务类型未知";
        if(job.Kind=="newchat") {
            if(!String.IsNullOrWhiteSpace(job.Cwd) && !Directory.Exists(job.Cwd)) return "[未就绪] 工作目录不存在";
        } else if(thread.Str("id")!=job.Thread) return "[待核对] 目标对话与返回记录不一致";
        if(job.Kind=="newchat" || job.Kind=="prompt") {
            if(Attachments.Missing(job.Files)!="") return "[未就绪] 附件文件不存在";
        }
        string model=job.Model==""?(job.Kind=="newchat"?"":thread.Str("model")):job.Model;
        if((job.Model!="" || job.Effort!="") && (model=="" || !ModelInfo.Supports(models,model,job.Effort)))
            return "[待核对] 当前账号未确认模型或推理强度可用";
        if((job.Kind=="resume" || job.Kind=="prompt" || job.Kind=="newchat") && String.IsNullOrWhiteSpace(job.Text)) return "[未就绪] 缺少提示词";
        if(job.Kind=="goal") {
            if(job.GoalId!="" && job.GoalId!=goal.Str("createdAt")) return "[未就绪] 目标已经更换";
            if(goal.Str("status")=="active") return "[监控中] Goal 仍处于活动状态";
            if(goal.Str("status")!="usageLimited") return "[未就绪] 未发现 Goal 额度中断";
        } else if(job.Kind=="resume") {
            if(goal.Str("status")!="" && goal.Str("status")!="complete") return "[未就绪] 存在未结束 Goal";
            if(job.WatchTurn!="" && job.WatchTurn!=turn.Str("id")) return "[未就绪] 对话已更新，请重新核对目标";
            if(Continuation.MayBeRunning(turn)) return "[监控中] 对话可能仍在执行，等待轮次结束";
            if(!Continuation.Limited(turn)) return "[未就绪] 最新一轮未明确记录额度耗尽";
            if(app.Continued.StrValue(job.Thread)==turn.Str("id")) return "[未就绪] 本轮已处理，防止重复发送";
        }
        if(quota==null) return "[待核对] 无法核实额度";
        if(!quota.Allowed) return quota.Five==0 || quota.Week==0?
            (job.Kind=="newchat"?"[等待额度] 额度恢复后将新建对话并发送":job.Kind=="prompt"?"[等待额度] 额度恢复后将发送提示词并在耗尽时续跑":"[等待额度] 已识别中断，额度恢复后再检查"):
            "[待核对] 账户受限或额度待确认";
        if(job.RetryAt>now) return "[等待重试] "+Time(job.RetryAt);
        if(job.Status=="准备中") return "[等待调度] 正在进行启动前核验";
        if(job.Status=="待核对对话" || job.Status.Contains("读取失败")) return "[待核对] 调度器尚未成功读取本轮，请刷新";
        if(job.Kind=="resume" && job.WaitUntil>now) return "[等待重试] "+Time(job.WaitUntil);
        if(job.Kind!="newchat") {
            string status=thread.Obj("status").Str("type");
            if((status!="idle" && status!="notLoaded") || Continuation.MayBeRunning(turn) || job.Status.Contains("占用") || job.Status.Contains("忙碌")) return "[等待调度] 对话忙碌或当前不可用";
        }
        if(app.Jobs.Any(j=>j!=job && j.Enabled && (j.Started || j.Status=="准备中" || j.Status=="等待调度" || j.Status.Contains("占用") || j.Status.Contains("忙碌")) &&
            (j.Rank<job.Rank || (job.Thread!="" && j.Thread==job.Thread)))) return "[等待调度] 优先级或同一对话占用";
        return "[可续跑] 当前只读检查通过，等待调度";
    }
    internal static string Report(State app,string issue,CancellationToken cancellation) {
        var details=new StringBuilder();
        var jobs=app.Jobs.Where(j=>j.Kind=="resume" || j.Kind=="goal" || j.Kind=="newchat" || (j.Kind=="prompt" && j.ContinueOnLimit)).OrderBy(j=>j.Rank).ToList();
        var relays=app.Jobs.Where(j=>j.Relay!=null).ToList();
        bool relayUnlocked=relays.Count>0 && RelayUnlock.IsUnlocked(app.RelayUnlockToken);
        int verified=0,active=0,watching=0,enabled=jobs.Count(j=>j.Enabled);
        if(enabled==0 && !relays.Any(j=>j.Enabled)) details.AppendLine("当前没有已启用的续跑或接力任务。");
        details.AppendLine("检查时间  "+Time(Json.Now));
        details.AppendLine("调度器  "+(issue==""?"正常":issue));
        foreach(var job in relays) {
            details.AppendLine().AppendLine(job.Name+"  ·  双账号接力");
            if(!relayUnlocked) {details.AppendLine(RelayUnlock.Required);continue;}
            details.AppendLine(job.Relay.AccountLabel+"  ·  "+job.Status+
                (job.RetryAt>Json.Now?"  ·  下次检查 "+Time(job.RetryAt):""));
            if(job.Thread!="") details.AppendLine("原对话  "+job.Thread);
            if(job.Relay.Bound) details.AppendLine("已核对两个不同的登录账号");
            if(job.Evidence!=null) details.AppendLine("最近执行记录  "+Time(job.Evidence.At)+"  ·  "+EvidenceLabel(job.Evidence.Status));
        }
        try {
            details.AppendLine("Codex CLI  "+Server.Find());
            using(var server=new Server(cancellation)) {
                var q=server.Limits();
                details.AppendLine("剩余额度  5 小时 "+Value(q.Five<0?"":q.Five+"%")+" / 周 "+Value(q.Week<0?"":q.Week+"%")+
                    "  ·  "+(q.Allowed?"可用":q.Reason));
                details.AppendLine("重置时间  "+Time(q.Reset)+" / "+Time(q.Weekly));
                List<ModelInfo> models=null;
                if(jobs.Any(j=>j.Enabled && (j.Model!="" || j.Effort!=""))) models=ModelInfo.List(server);
                foreach(var job in jobs) {
                    cancellation.ThrowIfCancellationRequested();
                    details.AppendLine().AppendLine(job.Name+"  ·  "+job.Label+(job.Kind=="newchat"?"":"  ·  "+Id(job.Thread)));
                    details.AppendLine("配置  "+(job.Enabled?"已启用":"已停用")+"  ·  "+(job.Model==""?(job.Kind=="newchat"?"默认模型":"沿用对话"):job.Model)+" / "+(job.Effort==""?"沿用强度":job.Effort));
                if(job.Kind=="newchat") details.AppendLine("工作目录  "+(String.IsNullOrWhiteSpace(job.Cwd)?"不使用项目，启动时创建":Value(job.Cwd))+(job.Files!=null && job.Files.Count>0?"  ·  附件 "+job.Files.Count+" 个":""));
                    if(job.StopRule!=null) details.AppendLine("定时停止  "+Time(job.StopRule.At)+
                        (job.StopRule.Detail==""?"":"  ·  "+job.StopRule.Detail));
                    if(job.Evidence!=null && job.Evidence.Thread==job.Thread) {
                        var proof=job.Evidence;
                        details.AppendLine("最近执行记录  "+Time(proof.At)+"  ·  "+EvidenceLabel(proof.Status)+
                            (proof.Turn==""?"":"  ·  轮次 "+Id(proof.Turn)));
                    }
                    if(!job.Enabled) {
                        details.AppendLine("状态  "+Value(job.Status));
                        var proof=job.Evidence;
                        if(job.ReviewRequired && proof!=null && proof.Thread==job.Thread && proof.Turn!="" &&
                            (proof.Status=="submitted" || proof.Status=="inProgress")) {
                            try {
                                var saved=Continuation.Latest(server,job.Thread);
                                if(saved.Str("id")==proof.Turn)
                                    details.AppendLine("原对话轮次核验  "+EvidenceLabel(saved.Str("status")));
                            } catch(RpcError e) {details.AppendLine("轮次核验失败  "+Json.Short(e.Message,130));}
                        }
                        continue;
                    }
                    try {
                        Map thread=null,turn=null,goal=null;
                        if(job.Kind!="newchat") {
                            thread=server.Call("thread/read",new{threadId=job.Thread}).Obj("thread");
                            turn=Continuation.Latest(server,job.Thread);
                            goal=server.Goal(job.Thread);
                            var error=turn.Obj("error").Str("codexErrorInfo");
                            details.AppendLine("最近轮次  "+Value(turn.Str("status"))+(error==""?"":" / "+error)+
                                (goal==null?"":"  ·  Goal "+goal.Str("status")));
                        }
                        string verdict=Verdict(app,job,q,thread,turn,goal,models,issue,Json.Now);
                        bool canProbe=verdict.StartsWith("[可续跑]") || verdict.StartsWith("[等待额度]") ||
                            verdict.StartsWith("[等待重试]");
                        if(canProbe && !job.Started && job.Status!="准备中") {
                            if(job.Kind=="resume" && job.WatchTurn=="") job.WatchTurn=turn.Str("id");
                            if(job.Kind=="goal" && job.GoalId=="") job.GoalId=goal.Str("createdAt");
                            var check=Worker.Run(job,null,null,cancellation,checkOnly:true);
                            cancellation.ThrowIfCancellationRequested();
                            if(check.Success) {
                                verified++;
                                verdict=verdict.StartsWith("[等待额度]")?"[等待额度] 接管检查通过，额度恢复后将重新核验":
                                    verdict.StartsWith("[等待重试]")?verdict+"，接管检查通过":"[可续跑] 接管检查通过，等待调度";
                            } else {
                                verdict="[待处理] 接管检查未通过 · "+check.Message;
                                if(check.Message.Contains("占用") || check.Message.Contains("忙碌"))
                                    verdict+="。请在 Codex 中切离目标对话，再检查。";
                            }
                        } else if(verdict.StartsWith("[监控中]")) watching++;
                        else if(verdict.StartsWith("[执行中]") && issue=="") active++;
                        details.AppendLine(verdict);
                    } catch(RpcError e) {
                        details.AppendLine("[待处理] 无法读取目标或所需接口 · "+Json.Short(e.Message,150));
                    }
                }
            }
        } catch(OperationCanceledException) {
            details.AppendLine("[检查未完成] 本次检查已结束，未核验的任务请重新检查。");
        } catch(Exception e) {
            details.AppendLine("[检查未完成] "+Json.Short(e.Message,170));
            details.AppendLine("请核对上方 CLI 路径、Codex 登录和网络。");
        }
        string summary=enabled==0?(relays.Any(j=>j.Enabled)?"已启用双账号接力，见任务状态":"暂无已启用的续跑任务"):
            "接管通过 "+verified+" 项  ·  已确认执行 "+active+" 项  ·  监控中 "+watching+" 项  ·  待处理 "+(enabled-verified-active-watching)+" 项";
        if(enabled>0 && verified+active==enabled && issue=="") summary="后台续跑条件已核对\n"+summary;
        return summary+"\n\n"+details+"\n接管检查反映当前状态。自动续跑期间请保持开机、联网和唤醒，遇到审批须人工处理。全局任务的已确认执行记录可在运行日志中查阅。";
    }
    static string EvidenceLabel(string status) {
        switch(status) {
            case "submitted":return "已提交，等待执行证据";
            case "inProgress":return "已确认启动";
            case "completed":return "已完成";
            case "interrupted":return "已中断";
            case "usageLimitExceeded":return "额度耗尽";
            case "failed":return "已失败";
            default:return Value(status);
        }
    }
    static void Inspect(Server server,State app,Quota q,Job job,string id,List<ModelInfo> models,string issue) {
        if(job!=null && job.Kind=="newchat" && String.IsNullOrEmpty(id)) {
            Line("\n新建对话任务   "+job.Label+"  P"+job.Priority+"  "+(job.Enabled?"已启用":"已停用")+"  "+Json.Short(job.Status,30));
                    Line("  工作目录   "+(String.IsNullOrWhiteSpace(job.Cwd)?"不使用项目，启动时创建":Value(job.Cwd))+(job.Files!=null && job.Files.Count>0?"  附件 "+job.Files.Count+" 个":""));
            var cur=Pulse.Read();
            if(cur==null || !cur.Alive || cur.Paused || cur.Failed) issue="调度器已暂停或无有效心跳，请刷新";
            Line("  判定       "+Verdict(app,job,q,null,null,null,models,issue,Json.Now));
            return;
        }
        Line("\n对话尾号 "+Id(id)+"   "+(job==null?"未列入任务":job.Label+"  P"+job.Priority+"  "+(job.Enabled?"已启用":"已停用")+"  "+Json.Short(job.Status,30)));
        if(job!=null) Line("  下次请求   "+(job.Model==""?"沿用对话":job.Model)+" / "+(job.Effort==""?"默认或沿用":job.Effort));
        try {
            var t=server.Call("thread/read",new {threadId=id}).Obj("thread");
            var latest=Continuation.Latest(server,id);
            var goal=server.Goal(id);
            var err=latest.Obj("error").Str("codexErrorInfo");
            Line("  对话记录   "+Value(t.Str("model"))+" / "+Value(t.Str("reasoningEffort")));
            Line("  最近一轮   "+Value(latest.Str("status"))+(err==""?"":" / "+err)+(goal==null?"":"  Goal="+goal.Str("status")));
            var current=Pulse.Read();
            if(current==null || !current.Alive || current.Paused || current.Failed) issue="调度器已暂停或无有效心跳，请刷新";
            if(job!=null) Line("  判定       "+Verdict(app,job,q,t,latest,goal,models,issue,Json.Now));
            else Line("  [未就绪] "+(app.Monitor.Excluded.ContainsKey(id)?"全局监控已排除此对话":"未登记该任务，请在主程序确认"));
        } catch {Line("  [待核对] 无法核对对话，请检查账号和对话 ID。");}
    }
    static string StrValue(this Dictionary<string,string> m,string k) {string v;return m.TryGetValue(k,out v)?v:"";}
    public static void Main(string[] args) {
        bool interactive=!Console.IsInputRedirected && !Console.IsOutputRedirected;
        RunDefault(interactive);
        if(interactive && Environment.ExitCode==2) {Console.Write("回车退出");Console.ReadLine();}
    }
    internal static void RunDefault(bool interactive) {
        Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexPilot","pilot.db"),interactive);
    }
    internal static void Run(string file,bool interactive) {
        try {
            Line("CodexPilot 只读检查   "+Time(Json.Now));
            Line("不会发送、续跑或修改配置。对话按末 8 位标识。");
            var pulse=Pulse.Read();
            var self=Process.GetCurrentProcess();
            var ps=Process.GetProcessesByName("CodexPilot").Where(p=>p.Id!=self.Id && p.SessionId==self.SessionId).ToArray();
            bool running=pulse!=null && pulse.Alive && ps.Any(p=>p.Id==pulse.Pid);
            string issue=running?"":ps.Length==0?"主程序未运行":"未检测到新版调度器心跳，请启动 v1.4";
            Line("调度器       "+(running?"响应正常":issue));
            foreach(var proc in ps) {try {Line("运行版本     "+proc.MainModule.FileVersionInfo.FileVersion);}catch{} proc.Dispose();}
            var app=new State();bool fresh=false;
            if(File.Exists(file)) {
                using(var db=new Store(file,true)) {
                    app=db.Load();
                    long last=db.LastSample();
                    fresh=running && pulse.Last>0 && !pulse.Failed && last>=pulse.Last-2 && last<=Json.Now && Json.Now-last<app.PollSeconds+120L;
                    if(running && !fresh) issue="本次运行尚无有效采样或已断开，请在主程序刷新";
                    if(running && (pulse.Paused || app.Paused)) issue="已暂停调度";
                    Line("最近采样     "+Time(last)+"  间隔 "+app.PollSeconds+" 秒  "+(fresh?"近期有记录":"过期或无记录"));
                    Line("调度设置     "+(app.Paused?"已暂停":"未暂停")+"   全局监控 "+(app.Monitor.Enabled?"开":"关")+"   防休眠 "+(app.KeepAwake?"开":"关"));
                    if(app.Monitor.Enabled) Line("全局普通对话 "+(!app.Monitor.Chats?"未启用":app.Monitor.AstraMax?"6.3 Astra / max":app.Monitor.Model==""?"沿用对话设置":app.Monitor.Model+" / "+app.Monitor.Effort));
                }
            } else Line("没有找到本地任务库，请先启动 CodexPilot。");
            if(!running) {Line("[未就绪] "+issue);Environment.ExitCode=2;return;}
            Line("正在查询本机 Codex，请等待…");
            using(var server=new Server()) {
                List<ModelInfo> models=null;
                try {models=ModelInfo.List(server);}catch{}
                Line("账号模型     "+(models==null?"无法读取":models.Count+" 种，按每个任务的模型和强度核验"));
                Quota q=null;
                try {q=server.Limits();Line("5 小时剩余 "+q.Five+"%   重置 "+Time(q.Reset)+"   "+(q.Allowed?"额度可用":q.Reason));}
                catch {Line("额度未知，请检查登录和网络。");}
                var jobs=app.Jobs.Where(j=>!j.Hello).OrderBy(j=>j.Rank).ToList();
                var latestPulse=Pulse.Read();
                if(latestPulse==null || !latestPulse.Alive || latestPulse.Pid!=pulse.Pid || latestPulse.Paused || latestPulse.Failed) issue="调度器状态发生变化或已暂停";
                if(!jobs.Any(j=>j.Enabled && (j.Kind=="goal" || j.Kind=="resume" || j.Kind=="newchat" || (j.Kind=="prompt" && j.ContinueOnLimit)))) Line("[未就绪] 没有启用的续跑任务。全局监控开启不代表有目标已接管。");
                foreach(var job in jobs) Inspect(server,app,q,job,job.Thread,models,issue);
                Line("\n以上是只读快照。实际启动还取决于对话写入权、网络和审批。");
                if(interactive) {
                    while(true) {
                        Console.Write("\n核对其他对话可粘贴完整 ID，直接回车退出 > ");
                        string input=Console.ReadLine();Guid id;
                        if(String.IsNullOrWhiteSpace(input)) break;
                        if(Guid.TryParse(input.Trim(),out id)) Inspect(server,app,q,jobs.FirstOrDefault(j=>j.Thread==id.ToString()),id.ToString(),models,issue);
                        else Line("请输入完整 UUID。");
                    }
                }
            }
        } catch(Exception e) {
            Line("检查未完成（"+e.GetType().Name+"）。请确认 Codex 已安装并登录，稍后重试。");
            if(interactive) {Console.Write("回车退出");Console.ReadLine();}
            Environment.ExitCode=1;
        }
    }
}
}
