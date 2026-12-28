using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal class RpcError:Exception {
    public RpcError(string message):base(message){}
    public bool Busy { get {
        var s=Message.ToLowerInvariant();
        return s.Contains("writer lock") || s.Contains("active writer") || s.Contains("already active") || s.Contains("already running");
    }}
}
internal class Server:IDisposable {
    static string cached;
    internal static string Find() {
        if(!String.IsNullOrEmpty(cached) && File.Exists(cached)) return cached;
        var direct=Environment.GetEnvironmentVariable("CODEXPILOT_CLI");
        if(!String.IsNullOrEmpty(direct) && File.Exists(direct)) return cached=direct;
        foreach(var raw in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')) {
            string dir=raw.Trim().Trim('"');
            if(dir.Length<3 || !Path.IsPathRooted(dir)) continue;
            var target=Path.Combine(dir,"codex.exe");
            if(File.Exists(target)) return cached=target;
        }
        try {
            var psi=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1 -ExpandProperty InstallLocation\""){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8};
            using(var p=Process.Start(psi)) {
                if(p.WaitForExit(12000)) {
                    var root=p.StandardOutput.ReadToEnd().Trim();
                    if(Path.IsPathRooted(root)) {
                        string file=Path.Combine(root,@"app\resources\codex.exe");
                        if(File.Exists(file)) return cached=file;
                    }
                } else p.Kill();
            }
        } catch {}
        string npm=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"npm\node_modules\@openai\codex");
        if(Directory.Exists(npm)) {
            string file=Directory.EnumerateFiles(npm,"codex.exe",SearchOption.AllDirectories).FirstOrDefault();
            if(file!=null) return cached=file;
        }
        throw new Exception("未找到 codex.exe，请安装 Codex 或设置 CODEXPILOT_CLI");
    }
    readonly Process proc;
    readonly BlockingCollection<Map> inbox=new BlockingCollection<Map>();
    readonly Queue<Map> events=new Queue<Map>();
    readonly StreamWriter input;
    readonly CancellationToken cancellation;
    int seq,closed;
    public Server(CancellationToken cancellation=default(CancellationToken)) {
        this.cancellation=cancellation;
        cancellation.ThrowIfCancellationRequested();
        var psi=new ProcessStartInfo(Find(),"app-server --stdio") {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardOutputEncoding=new UTF8Encoding(false),RedirectStandardError=true,
            WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        proc=Process.Start(psi);
        try {
            proc.BeginErrorReadLine();
            var pipe=proc.StandardInput;
            input=new StreamWriter(pipe.BaseStream,new UTF8Encoding(false)){AutoFlush=true};
            // .NET Framework may already have emitted its console encoding preamble.
            // Keep those bytes off the first JSON line.
            if(pipe.Encoding.GetPreamble().Length!=0) input.WriteLine();
            new Thread(Read){IsBackground=true,Name="Codex stdio"}.Start();
            try {Call("initialize",new{clientInfo=new{name="codexpilot",version=Assembly.GetExecutingAssembly().GetName().Version.ToString(3)}});}
            catch(IOException e) {throw new IOException("App Server 在 initialize 阶段关闭",e);}
            Send(new{method="initialized"});
        } catch {Dispose(); throw;}
    }
    void Read() {
        try {
            var codec=Json.Codec();
            string line;
            while((line=proc.StandardOutput.ReadLine())!=null) {
                Map m;
                try {m=codec.DeserializeObject(line.TrimStart('\uFEFF')) as Map;}
                catch(ArgumentException) {continue;}
                catch(InvalidOperationException) {continue;}
                var key=m.Str("method");
                if(m!=null && (m.ContainsKey("id") || key=="thread/status/changed" || key=="turn/started" || key=="turn/completed"))
                    inbox.Add(m);
            }
        } catch(Exception) {} finally {inbox.CompleteAdding();}
    }
    void Send(object o) { input.WriteLine(Json.Codec().Serialize(o)); }
    Map Next(int ms,CancellationToken token) {
        Map m;
        if(inbox.TryTake(out m,ms,token)) return m;
        if(inbox.IsCompleted) throw new IOException("Codex 连接已关闭");
        return null;
    }
    public Map Event(int ms,bool finishRequest=false) {
        var token=finishRequest?CancellationToken.None:cancellation;
        token.ThrowIfCancellationRequested();
        return events.Count==0?Next(ms,token):events.Dequeue();
    }
    public Map Call(string method,object args=null,int timeoutMs=35000,bool finishRequest=false) {
        var token=finishRequest?CancellationToken.None:cancellation;
        token.ThrowIfCancellationRequested();
        var id=++seq;
        Send(new {id=id,method=method,@params=args??new{}});
        var timer=Stopwatch.StartNew();
        while(timer.ElapsedMilliseconds<timeoutMs) {
            var m=Next(Math.Max(1,timeoutMs-(int)timer.ElapsedMilliseconds),token);
            if(m==null) break;
            if(m.Str("method")!="" || m.Num("id")!=id) { events.Enqueue(m); continue; }
            if(m.Obj("error")!=null) throw new RpcError(method+"  "+Json.Short(m.Obj("error").Str("message"),160));
            return m.Obj("result")??new Map();
        }
        throw new TimeoutException(method+" 响应超时");
    }
    public Quota Limits() { return Quota.Read(Call("account/rateLimits/read")); }
    public const string Astra="gpt-6.3-astra";
    public Map Goal(string id) { return Call("thread/goal/get",new {threadId=id}).Obj("goal"); }
    public Map Status(string id) { return Call("thread/read",new {threadId=id}).Obj("thread").Obj("status"); }
    public void Dispose() {
        if(Interlocked.Exchange(ref closed,1)!=0) return;
        try {proc.StandardInput.Close();}catch{}
        try {if(!proc.WaitForExit(1800)) {proc.Kill();proc.WaitForExit(1800);}} catch{}
        proc.Dispose();
    }
}
// The list, excerpt reader and quota timer share a single serialized read connection.
internal sealed class ReadConnection {
    public readonly Library Cache;
    public ReadConnection(string cacheDir=null) {Cache=new Library(cacheDir);}
    readonly object gate=new object();
    Server server;
    volatile bool closed;
    public T Query<T>(Func<Server,T> action) {
        lock(gate) {
            if(closed) throw new ObjectDisposedException("Codex");
            if(server==null) server=new Server();
            try {return action(server);}
            catch(RpcError) {throw;}
            catch {server.Dispose();server=null;throw;}
        }
    }
    public void Close() {
        closed=true;
        if(!Monitor.TryEnter(gate,200)) return;
        try {if(server!=null) server.Dispose();server=null;}
        finally {Monitor.Exit(gate);}
    }
}
internal class Outcome {
    public string Message;
    public string FailedTurn="";
    public bool Wait,Success,RetryConnection,ReviewRequired;
    public Outcome(string msg,bool wait=false,bool success=false) {Message=msg; Wait=wait; Success=success;}
}
internal static class Worker {
    const int StopTimeout=5000;
    const string StopUnconfirmed="已关闭后台连接，停止待核对";
    static Outcome Review(string message) {return new Outcome(message){ReviewRequired=true};}
    static bool Idle(Map status) {return status.Str("type")=="idle" || status.Str("type")=="notLoaded";}
    public static Outcome Run(Job job,Func<Quota,bool> claim,Action<string> accepted,
        CancellationToken cancellation=default(CancellationToken),bool checkOnly=false,Action<string,string,string> observed=null,
        string stoppedThread=null,string uncertainTurn=null) {
        bool requested=false;
        try {
            using(var server=new Server(cancellation)) {
                var id=job.Thread;
                if(job.Model!="" || job.Effort!="") {
                    string model=job.Model;
                    if(model=="" && !job.Hello) model=server.Call("thread/read",new{threadId=id}).Obj("thread").Str("model");
                    if(model=="" || !ModelInfo.Supports(ModelInfo.List(server),model,job.Effort))
                        return new Outcome("未确认模型或强度可用，未发送");
                }
                if(!job.Hello) {
                    if(!Idle(server.Status(id))) return new Outcome("对话忙碌",true);
                    var recent=Continuation.Latest(server,id);
                    if(recent.Str("status")=="inProgress") return new Outcome("对话忙碌",true);
                    if(job.Kind=="resume" && !Continuation.SameFailure(job,recent)) return new Outcome("对话已更新，未续跑");
                    if(job.Kind=="goal" || job.Kind=="resume") {
                        var savedGoal=server.Goal(id);
                        string status=savedGoal.Str("status");
                        if(job.Kind=="goal" && (savedGoal.Str("createdAt")!=job.GoalId || status!="usageLimited"))
                            return new Outcome("目标或额度中断状态已变化");
                        if(job.Kind=="resume" && status!="" && status!="complete") return new Outcome("已有 Goal，请核对");
                    }
                    var options=new Map{{"threadId",id},{"excludeTurns",true}};
                    if(job.Kind=="goal") {
                        if(job.Model!="") options["model"]=job.Model;
                        if(job.Effort!="") options["config"]=new Map{{"model_reasoning_effort",job.Effort}};
                    }
                    var result=server.Call("thread/resume",options);
                    if(job.Kind=="goal" && ((job.Model!="" && result.Str("model")!=job.Model) ||
                        (job.Effort!="" && result.Str("reasoningEffort")!=job.Effort))) return new Outcome("Goal 未确认模型设置，未启动");
                    var r=result.Obj("thread");
                    if(r.Str("id")!=id) return new Outcome("对话 ID 不匹配");
                    if(!Idle(server.Status(id))) return new Outcome("对话忙碌",true);
                    if(job.Kind=="goal") {
                        var goal=server.Goal(id);
                        if(goal.Str("createdAt")!=job.GoalId || goal.Str("status")!="usageLimited") return new Outcome("目标状态已变化");
                    }
                }
                if(stoppedThread!=null) {
                    var thread=server.Call("thread/read",new{threadId=stoppedThread}).Obj("thread");
                    if(thread.Str("id")!=stoppedThread || !Idle(thread.Obj("status")))
                        return new Outcome("原对话仍忙，等待停止",true);
                    var previous=Continuation.Latest(server,stoppedThread);
                    string status=previous.Str("status");
                    bool ended=status=="completed" || status=="interrupted" || status=="failed";
                    if(status=="inProgress" || server.Goal(stoppedThread).Str("status")=="active")
                        return new Outcome("原对话仍在执行，等待停止",true);
                    if((previous.Str("id")!="" && !ended) ||
                        (uncertainTurn!=null && (uncertainTurn=="" || previous.Str("id")!=uncertainTurn || !ended)))
                        return new Outcome("原对话停止结果待核对",true);
                }
                var q=server.Limits();
                if(stoppedThread!=null && (!q.Allowed || q.Five!=100))
                    return new Outcome("等待 5 小时额度满额",true);
                if(!q.Allowed && !checkOnly) return new Outcome("等待额度",true);
                if(job.Kind=="resume") {
                    var native=server.Goal(id).Str("status");
                    if(native!="" && native!="complete") return new Outcome("已有 Goal，请核对");
                    if(!Continuation.SameFailure(job,Continuation.Latest(server,id)) || !Idle(server.Status(id)))
                        return new Outcome("对话状态已变化");
                }
                if(checkOnly) return new Outcome("接管检查通过",false,true);
                if(!claim(q)) return new Outcome("等待检测",true);
                string turn="";
                if(job.Kind=="goal") {
                    cancellation.ThrowIfCancellationRequested();
                    requested=true;
                    server.Call("thread/goal/set",new{threadId=id,status="active",origin="user"},finishRequest:true);
                } else {
                    if(job.Hello) {
                        var folder=Discovery.HelloFolder;
                        Directory.CreateDirectory(folder);
                        var start=new Map{{"cwd",folder},{"ephemeral",false},{"sandbox","read-only"}};
                        if(job.Model!="") start["model"]=job.Model;
                        id=server.Call("thread/start",start).Obj("thread").Str("id");
                        if(String.IsNullOrEmpty(id)) throw new Exception("未取得新对话 ID");
                    }
                    var p=new Map {{"threadId",id},{"input",new[]{new{type="text",text=job.Hello?"hello":job.Text}}}};
                    if(job.Model!="") p["model"]=job.Model;
                    if(job.Effort!="") p["effort"]=job.Effort;
                    cancellation.ThrowIfCancellationRequested();
                    requested=true;
                    turn=server.Call("turn/start",p,finishRequest:true).Obj("turn").Str("id");
                }
                if(observed!=null) observed(id,turn,"submitted");
                accepted(id);
                return Monitor(server,job,id,turn,observed);
            }
        } catch(OperationCanceledException) {
            return new Outcome("已停止，未发送");
        } catch(RpcError e) {
            if(cancellation.IsCancellationRequested) return requested?Review(StopUnconfirmed):new Outcome("已停止，未发送");
            if(e.Busy && !job.Started) return new Outcome("对话被占用",true);
            return new Outcome(Json.Short(e.Message,170));
        } catch(Exception e) {
            if(cancellation.IsCancellationRequested) return requested?Review(StopUnconfirmed):new Outcome("已停止，未发送");
            bool retry=!checkOnly && !requested && !job.Started && (e is TimeoutException || e is IOException || e is Win32Exception);
            if(requested && (e is TimeoutException || e is IOException)) return Review("提交或执行结果待核对 · "+Json.Short(e.Message,115));
            return new Outcome(Json.Short(e.Message,130),retry){RetryConnection=retry};
        }
    }
    static Outcome Monitor(Server server,Job job,string id,string turn,Action<string,string,string> observed) {
        bool goal=job.Kind=="goal";
        var idle=Stopwatch.StartNew();
        var check=Stopwatch.StartNew();
        string last="";
        try {
            while(true) {
                var e=server.Event(3000);
                var p=e.Obj("params");
                string method=e.Str("method");
                if(p.Str("threadId")!="" && p.Str("threadId")!=id) continue;
                Map status=null;
                if(method=="turn/started" && (goal || turn=="" || turn==p.Obj("turn").Str("id"))) {
                    turn=p.Obj("turn").Str("id");idle.Restart();
                    if(observed!=null && p.Str("threadId")==id && turn!="") observed(id,turn,"inProgress");
                }
                if(method=="turn/completed" && (turn=="" || p.Obj("turn").Str("id")==turn)) {
                    var completed=p.Obj("turn");
                    if(observed!=null && p.Str("threadId")==id && completed.Str("id")!="") observed(id,completed.Str("id"),completed.Str("status"));
                    if(job.Kind=="resume" && Continuation.Limited(p.Obj("turn")))
                        return new Outcome("再次中断，等待额度",true){FailedTurn=p.Obj("turn").Str("id")};
                    last=p.Obj("turn").Str("status"); turn=""; idle.Restart();
                    if(!goal) return last=="completed"?new Outcome("已完成",false,true):new Outcome("执行未完成 "+last);
                }
                if(method=="thread/status/changed") { status=p.Obj("status"); idle.Restart(); }
                if(check.Elapsed.TotalSeconds>=5) { status=server.Status(id); check.Restart(); }
                var flags=status.Get("activeFlags") as object[] ?? new object[0];
                if((e!=null && e.ContainsKey("id")) || flags.Contains("waitingOnApproval") || flags.Contains("waitingOnUserInput")) {
                    if(turn=="") turn=p.Str("turnId");
                    if(turn!="") {
                        try {server.Call("turn/interrupt",new{threadId=id,turnId=turn});}
                        catch(OperationCanceledException) {throw;}
                        catch {}
                    }
                    return new Outcome("需人工确认");
                }
                if(status==null) continue;
                if(status.Str("type")=="systemError") return new Outcome("对话发生错误");
                if(!Idle(status)) {idle.Restart(); continue;}
                if(idle.Elapsed.TotalSeconds<15) continue;
                if(!goal) return new Outcome("结果待核对");
                string gs=server.Goal(id).Str("status");
                if(gs=="usageLimited") return new Outcome("等待额度",true);
                if(gs=="complete") return new Outcome("目标已完成",false,true);
                return new Outcome("目标停止 "+gs);
            }
        } catch(OperationCanceledException) {return Stop(server,job,id,turn,observed);}
    }
    static Outcome Stop(Server server,Job job,string id,string turn,Action<string,string,string> observed) {
        bool goalPaused=true;
        try {
            if(job.Kind=="goal") {
                // Pause the saved goal first so it cannot schedule another turn after interruption.
                var goal=server.Call("thread/goal/get",new{threadId=id},StopTimeout,true).Obj("goal");
                if(goal.Str("createdAt")==job.GoalId && goal.Str("status")=="active") {
                    try {
                        var paused=server.Call("thread/goal/set",new{threadId=id,status="paused",origin="user"},StopTimeout,true).Obj("goal");
                        goalPaused=paused.Str("status")=="paused";
                    } catch(RpcError) {goalPaused=false;}
                }
                var latest=Continuation.Latest(server,id,true);
                if(latest.Str("status")=="inProgress" && goal.Str("createdAt")==job.GoalId) turn=latest.Str("id");
                if(turn=="") {
                    var status=server.Call("thread/read",new{threadId=id},StopTimeout,true).Obj("thread").Obj("status");
                    return Idle(status) && goalPaused?new Outcome("已停止"):Review(StopUnconfirmed);
                }
            }
            if(turn=="") return Review(StopUnconfirmed);
            // A turn can finish between the click and the RPC. Its final event still settles the outcome.
            try {server.Call("turn/interrupt",new{threadId=id,turnId=turn},StopTimeout,true);}
            catch(RpcError) {}
            var timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<StopTimeout) {
                var message=server.Event(Math.Max(1,StopTimeout-(int)timer.ElapsedMilliseconds),true);
                if(message==null) break;
                var args=message.Obj("params");
                var end=args.Obj("turn");
                if(message.Str("method")!="turn/completed" || args.Str("threadId")!=id || end.Str("id")!=turn) continue;
                if(observed!=null) observed(id,turn,end.Str("status"));
                if(!goalPaused) return Review("轮次已结束，Goal 暂停待核对");
                if(end.Str("status")=="interrupted") return new Outcome("已停止");
                if(end.Str("status")=="completed") return new Outcome("已完成",false,true);
                return new Outcome("执行未完成 "+end.Str("status"));
            }
        } catch(RpcError) {}
        catch(IOException) {}
        catch(TimeoutException) {}
        return Review(StopUnconfirmed);
    }
}
}
