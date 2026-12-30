using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal partial class MainView {
    readonly ReadConnection connection;
    bool checking,again,closing;
    long next,last;
    string problem="";
    Quota quota;
    Tuple<DateTime,DateTime,long> polledLoginStamp;
    void Schedule() {next=0;if(checking) again=true;}
    void Change() {TrimAutomatic();db.Save(state); Table(); Schedule(); Header();}
    void PollIfDue() {
        if(!checking && !closing && !verifying &&
            (Json.Now>=next || !Equals(polledLoginStamp,connection.LoginStamp()))) Poll();
    }
    async void Poll(bool refreshLogin=false) {
        if(checking || closing || verifying) return;
        ApplyStopDeadlines();
        checking=true; again=false;
        var loginStamp=connection.LoginStamp();
        if(!Equals(polledLoginStamp,loginStamp)) {
            quota=null;
            scanned=0;
        }
        polledLoginStamp=loginStamp;
        TrimAutomatic();
        var watch=state.Jobs.Where(j=>!state.Paused && j.Enabled && !j.Running && (j.Kind=="goal" || j.Kind=="resume")).ToList();
        long scanStart=Json.Now;
        var options=state.Monitor.Enabled && !state.Paused?Json.Codec().Deserialize<WatchOptions>(Json.Codec().Serialize(state.Monitor)):null;
        var covered=new HashSet<string>(state.Jobs.Where(j=>j.Enabled || j.Running || j.Kind=="resume" || j.Kind=="goal")
            .Select(j=>j.Thread),StringComparer.OrdinalIgnoreCase);
        long previous=scanned;
        var found=new Discovery();
        var goals=new Dictionary<string,Map>();
        var turns=new Dictionary<string,Map>();
        var errors=new Dictionary<string,string>();
        try {
            var snapshot=await Task.Run(()=>connection.Query(reader=>{
                var q=reader.Limits();
                if(options!=null) {
                    try {
                        found.Scan(reader,options,covered,previous);
                        watch.AddRange(found.Jobs);
                    } catch(RpcError) {found.Complete=false;}
                }
                foreach(var j in watch) {
                    try {
                        if(j.Automatic && found.Complete && !found.Seen.Contains(j.Thread)) continue;
                        if(j.Kind=="resume") turns[j.Id]=Continuation.Latest(reader,j.Thread);
                        else if(q.Allowed) goals[j.Id]=reader.Goal(j.Thread);
                    }
                    catch(RpcError e) {errors[j.Id]=e.Message;}
                }
                return q;
            },reconnect:refreshLogin || loginStamp==null));
            if(closing) return;
            if(!Equals(loginStamp,connection.LoginStamp())) {Schedule();return;}
            ApplyStopDeadlines();
            quota=snapshot;last=Json.Now;
            if(problem!="") db.Log("已重新连接 Codex");
            problem="";
            state.Observe(quota,last);
            db.Sample(quota,state.PollSeconds);
            CheckHello(quota);
            if(!state.Paused && !again && !TryStartStopHello(quota,last)) {
                if(options!=null) {
                    string warning=!found.Complete?"对话列表暂时无法读取":found.Skipped>0?"部分对话暂时无法读取":"";
                    if(warning!="" && warning!=scanWarning) db.Log("全局监控 · "+warning);
                    scanWarning=warning;
                    if(found.Complete) {
                        if(found.Skipped==0) scanned=scanStart;
                        state.Jobs.RemoveAll(j=>j.Automatic && !j.Running && !j.ReviewRequired && j.StopRule==null && !found.Seen.Contains(j.Thread));
                        foreach(var candidate in found.Jobs) {
                            if(Covered(candidate.Thread) || state.WasSent(candidate)) continue;
                            state.Jobs.Add(candidate);db.Log("已监控 · "+candidate.Name);
                        }
                    }
                }
                foreach(var j in state.Jobs) {
                    j.Ready=false;
                    if(j.Running || !j.Enabled || j.Kind=="relay") continue;
                    if(state.RelayUnlocked && j.Thread!="" && state.Jobs.Any(r=>r.Enabled && r.Relay!=null &&
                        r.Thread==j.Thread)) {
                        j.Status="由双账号接力调度";continue;
                    }
                    if(j.RetryAt>last) continue;
                    if(j.Automatic && !found.Complete) {j.Status="待核对对话";continue;}
                    if(j.Kind=="resume") {
                        Map turn;
                        if(!turns.TryGetValue(j.Id,out turn)) {j.Status="读取失败，待重试";continue;}
                        if(!Continuation.Check(state,j,turn,quota,last)) {
                            if(j.Automatic && !j.Enabled && turn.Str("id")!=j.WatchTurn) scanned=0;
                            if(!j.Enabled) db.Log(j.Name+" · "+j.Status);
                            continue;
                        }
                    }
                    if(!quota.Allowed) {j.Status=quota.Reason;continue;}
                    if(j.Hello && state.HasPendingStopRule) {j.Status="等待定时停止规则";continue;}
                    if(j.Hello && !state.HelloDue(j,quota,last)) {
                        j.Status=j.Kind=="full"?(quota.Five==100?"本轮已触发":"等待满额"):
                            (state.LastDay==DateTime.Now.ToString("yyyyMMdd")?"今日已触发":"等待定时");
                        continue;
                    }
                    if(j.Kind=="goal") {
                        if(errors.ContainsKey(j.Id)) {
                            if(j.Automatic) {j.Status="读取失败，待重试";continue;}
                            j.Status="读取目标失败"; j.Enabled=false;
                            db.Log(j.Name+" · "+errors[j.Id]);continue;
                        }
                        if(!goals.ContainsKey(j.Id)) {again=true;continue;}
                        var goal=goals[j.Id];
                        if(j.GoalId!="" && goal.Str("createdAt")!=j.GoalId) {
                            if(j.Automatic) scanned=0;
                            j.Status="目标已更换";j.Enabled=false;continue;
                        }
                        j.GoalId=goal.Str("createdAt");
                        switch(goal.Str("status")) {
                            case "usageLimited": break;
                            case "active": j.Status="监测中";continue;
                            case "complete": j.Status="目标已完成";j.Enabled=false;continue;
                            case "paused": j.Status="目标已暂停";continue;
                            case "": j.Status="无已保存目标";j.Enabled=false;continue;
                            default: j.Status="目标受阻";j.Enabled=false;continue;
                        }
                    }
                    j.Status="等待调度";j.Ready=true;
                }
                TrimAutomatic();
                var batch=state.SelectBatch();
                foreach(var j in batch) {j.Running=true;j.Status="准备中";}
                foreach(var j in batch) Execute(j);
            }
            db.Save(state); Table(); Chart(true);
        } catch(Exception e) {
            if(closing) return;
            if(!Equals(loginStamp,connection.LoginStamp())) {Schedule();return;}
            quota=null;
            CheckHello(null);
            var message=Json.Short(e.Message,160);
            if(problem!=message) db.Log("检测失败 · "+message);
            problem=message;
        } finally {
            checking=false;
            if(!closing) {
                next=again?0:NextCheck(Json.Now,state.PollSeconds,Json.Now);
                Header();
            }
        }
    }
    void PollRelay() {
        if(!state.RelayUnlocked || closing || verifying || state.Paused || state.Jobs.Any(j=>j.Kind=="relay" && j.Running)) return;
        long now=Json.Now;
        var job=state.Jobs.Where(j=>j.Kind=="relay" && j.Enabled && j.RetryAt<=now &&
            !state.Jobs.Any(r=>r.Running && r.Thread!="" && r.Thread==j.Thread))
            .OrderBy(j=>j.Rank).FirstOrDefault();
        if(job==null) return;
        job.Running=true;
        job.Status=(job.Relay==null?"接力":job.Relay.AccountLabel)+" · 正在核对";
        SyncWakeLock();
        Table();
        Execute(job);
    }
    // The durable claim is made on the UI thread before a request can leave the process.
    async void Execute(Job j) {
        var stop=new CancellationTokenSource();
        j.RunCancellation=stop;
        bool relay=j.Kind=="relay";
        bool continuation=j.Kind=="resume" || j.Kind=="goal" || relay;
        bool trackEvidence=continuation || j.Kind=="newchat" || (j.Kind=="prompt" && j.ContinueOnLimit);
        var result=await Task.Run(()=>Worker.Run(j,q=>win.Dispatcher.Invoke(new Func<bool>(()=>{
            if(closing || state.Paused || !j.Enabled || (j.StopRule!=null && j.StopRule.At<=Json.Now) ||
                (j.Hello && !state.HelloDue(j,q,Json.Now)) ||
                (j.Automatic && (!state.Monitor.Includes(j) || state.Jobs.Any(m=>!m.Automatic && m.Enabled && m.Thread==j.Thread)))) return false;
            if(relay && (j.WatchTurn=="" || state.WasSent(j))) return false;
            state.Claim(j,q,Json.Now);
            db.Save(state);
            return true;
        })),id=>win.Dispatcher.Invoke(new Action(()=>{
            if(closing)return;
            if(j.Kind=="newchat" && !String.IsNullOrEmpty(id)) j.Thread=id;
            string choice=j.Model!="" || j.Effort!=""?" · 请求 "+(j.Model==""?"沿用模型":j.Model)+" / "+(j.Effort==""?"沿用强度":j.Effort):"";
            if(!stop.IsCancellationRequested) j.Status=relay?j.Relay.AccountLabel+" · 等待执行确认":continuation?"等待执行确认":"后台执行中";
            db.Log(j.Name+" · "+(relay?j.Relay.AccountLabel+" · ":"")+"已提交"+(j.StartsNew?" · 新对话 "+id:choice),true);db.Save(state);Table();
        })),stop.Token,observed:trackEvidence?(Action<string,string,string>)((id,turn,status)=>win.Dispatcher.Invoke(new Action(()=>{
            if(closing)return;
            j.Evidence=new RunEvidence{Thread=id,Turn=turn,Status=status,At=Json.Now};
            if(status=="inProgress" && !stop.IsCancellationRequested) {
                j.Status=relay?j.Relay.AccountLabel+" · 后台执行中":"后台执行中";
                db.Log(j.Name+" · 已确认执行 · 轮次 "+turn.Substring(Math.Max(0,turn.Length-8)));Table();
            }
            db.Save(state);
        }))):null,trackRelay:relay?(Func<string,int,bool>)((turn,account)=>win.Dispatcher.Invoke(new Func<bool>(()=>{
            if(closing || state.Paused || !j.Enabled || stop.IsCancellationRequested) return false;
            j.WatchTurn=turn;
            if(state.WasSent(j)) return false;
            j.Relay.Account=account;
            db.Save(state);
            return true;
        }))):null,relayUnlocked:state.RelayUnlocked));
        bool stopped=stop.IsCancellationRequested;
        j.RunCancellation=null;
        stop.Dispose();
        if(closing) return;
        var before=j.Started;
        if(relay && j.Relay!=null && result.FailedTurn!="" && !stopped) {
            j.WatchTurn=result.FailedTurn;
            if(j.Evidence!=null && j.Evidence.Turn==result.FailedTurn) j.Evidence.Status="usageLimitExceeded";
            var exhausted=j.Relay.AccountLabel;
            j.Relay.Exhausted(Json.Now);
            result.Message=exhausted+" 额度耗尽，正在检查"+j.Relay.AccountLabel;
        } else if(!relay && result.FailedTurn!="") {
            j.WatchTurn=result.FailedTurn;
            if((j.Kind=="prompt" || j.Kind=="newchat") && j.ContinueOnLimit) {
                j.Kind="resume";
                j.ContinueOnLimit=false;
                j.Text=Continuation.DefaultText;
                j.Files=new List<string>();
                j.WaitUntil=quota!=null && quota.Reset>Json.Now?quota.Reset:Json.Now+Math.Max(60,state.PollSeconds);
                db.Log(j.Name+" · 执行中额度耗尽，已自动转为普通对话续跑");
            }
            if(result.NextQuotaCheck>Json.Now) j.WaitUntil=result.NextQuotaCheck;
        }
        j.Started=false;j.Running=false;j.Ready=false;j.ReviewRequired=result.ReviewRequired;j.Status=result.Message;
        if(result.RetryConnection && !stopped) {
            j.ConnectionFailures=Math.Min(4,j.ConnectionFailures+1);
            j.RetryAt=Json.Now+(30 << (j.ConnectionFailures-1));
            j.Status="连接失败，等待重试";
            if(j.ConnectionFailures==1) db.Log(j.Name+" · 未提交，等待重试 · "+result.Message);
        } else {
            j.RetryAt=0;j.ConnectionFailures=0;
            if(relay && result.Wait && result.FailedTurn=="" && !stopped) {
                // Once both accounts actually reported a block, a new allowance is fresh.
                if(result.BothUnavailable) j.Relay.FirstWait=j.Relay.SecondWait=0;
                long now=Json.Now;
                j.RetryAt=result.NextQuotaCheck>now?Math.Min(now+state.PollSeconds,result.NextQuotaCheck+1):now+state.PollSeconds;
            }
        }
        if(stopped && result.Wait) j.Status=before?"已停止":"已停止，未发送";
        if(!result.Wait && !(j.Hello && result.Success)) j.Enabled=false;
        if(j.Hello && state.Review!=null && state.Review.Id==j.Id) {
            if(result.Success) {state.Review.Due=Json.Now;j.Status="正在核验";}
            else {state.Review=null;state.Unconfirmed=true;}
        }
        if(stopped || !result.Wait || before) db.Log(j.Name+" · "+j.Status);
        TrimAutomatic();
        SyncWakeLock();
        db.Save(state); Table();Chart(true);
        if(stopped || !result.Wait || (j.StopRule!=null && j.StopRule.Phase==StopPhase.Waiting)) Schedule();
        else if(result.RetryConnection && next>0) next=Math.Min(next,j.RetryAt);
    }
    void RequestStop(Job job) {
        var stop=job.RunCancellation;
        if(stop==null || stop.IsCancellationRequested) return;
        job.Enabled=false;job.Status="正在停止";
        stop.Cancel();
    }
    void TogglePause() {
        state.Paused=!state.Paused;
        if(state.Paused) {
            foreach(var job in state.Jobs.Where(j=>j.Running)) RequestStop(job);
            if(stopHelloCancellation!=null) stopHelloCancellation.Cancel();
        }
        db.Log(state.Paused?"已暂停调度，已请求停止后台任务":"已恢复调度");
        Change();
    }
    void Edit(Job old) {
        if(old!=null && (old.Running || stopHelloOwner==old)) return;
        if(old!=null && old.Kind=="relay" && !EnsureRelayAccess(win)) return;
        var editor=new Editor(win,old,state.Jobs.Any(j=>j.Hello),connection,EnsureRelayAccess);
        var result=editor.Show();
        if(result==null) return;
        if(old!=null && (old.Running || stopHelloOwner==old)) {
            MessageBox.Show(win,"该任务已在编辑期间启动，未保存更改。","CodexPilot");return;
        }
        if(old!=null) state.Jobs[state.Jobs.IndexOf(old)]=result;
        else state.Jobs.Add(result);
        db.Log(result.Name+(old==null?" · 已添加":" · 已保存"));
        Change();
    }
    void Toggle(Job job) {
        if(job.Running) {RequestStop(job);Change();return;}
        if(job.Enabled) {job.Enabled=false;job.Status="已停用";}
        else {
            if(job.StopRule!=null && (job.StopRule.Phase!=StopPhase.Scheduled || job.StopRule.At<=Json.Now)) return;
            if(job.Kind=="relay" && !EnsureRelayAccess(win)) return;
            job.Arm(DateTime.Now);
        }
        db.Log(job.Name+(job.Enabled?" · 已启用":" · 已停用"));
        Change();
    }
    void Remove(Job job) {
        if(stopHelloOwner==job) return;
        string note=job.StopRule==null?"原对话会保留。":"此任务的定时停止规则也会移除，原对话会保留。";
        if(MessageBox.Show(win,"删除任务「"+job.Name+"」？"+note,"CodexPilot",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK ||
            job.Running || stopHelloOwner==job) return;
        state.Jobs.Remove(job);db.Log(job.Name+" · 已删除");Change();
    }
}
}
