using System;
using System.IO;
using System.Text;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal static class Tests {
    static int n;
    internal static void Expect(bool ok,string name) {
        if(!ok) throw new Exception("FAILED: "+name);
        Console.WriteLine("PASS "+name); n++;
    }
    static Map Parse(string s){return (Map)Json.Codec().DeserializeObject(s);}
    static object Limits(int used=0,int weeklyUsed=10) {
        return new {ordinaryUsageAllowed=true,rateLimits=new{limitId="codex",
            primary=new {usedPercent=used,windowDurationMins=300,resetsAt=Json.Now+3600},
            secondary=new {usedPercent=weeklyUsed,windowDurationMins=10080,resetsAt=Json.Now+86400}}};
    }
    static void Reply(object o) {Console.WriteLine(Json.Codec().Serialize(o));Console.Out.Flush();}
    // This child only exchanges JSON over pipes with the test client.
    static void Fake() {
        Console.SetIn(new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false),false));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)));
        string line; bool resumed=false,attached=false,loseHelloResponse=false;
        string activeTurn="",goalStatus="usageLimited",systemErrorThread="";
        bool quotaRestored=Environment.GetEnvironmentVariable("CODEXPILOT_TEST_SYSTEM_QUOTA_RESTORED")=="1";
        int systemErrorReads=0;
        string home=Environment.GetEnvironmentVariable("CODEX_HOME")??"";
        string profile=Path.GetFileName(home);
        string auth=Path.Combine(home,"auth.json");
        string keyring=Path.Combine(home,"test-keyring.txt");
        string login=profile.StartsWith("pilot-switch-test-",StringComparison.Ordinal)?
            (File.Exists(auth)?File.ReadAllText(auth):File.Exists(keyring)?File.ReadAllText(keyring):"signed-out"):"";
        bool relayOne=profile=="pilot-relay-one" || profile=="pilot-relay-same";
        bool relayTwo=profile=="pilot-relay-two";
        bool experimental=false;
        string relayPath=Environment.GetEnvironmentVariable("CODEXPILOT_TEST_RELAY_PATH");
        string previous=Environment.GetEnvironmentVariable("CODEXPILOT_TEST_RELAY_TURN")??"source";
        string relayTurn=previous+"-next";
        while((line=Console.ReadLine())!=null) {
            if(line=="" || line=="\uFEFF") continue;
            var m=Parse(line);var p=m.Obj("params");int id=m.Num("id");var method=m.Str("method");
            if(method=="initialized") continue;
            object result=new {};
            var tid=p.Str("threadId");
            switch(method) {
                case "initialize":experimental=Equals(p.Obj("capabilities").Get("experimentalApi"),true);
                    Console.WriteLine("Mock App Server starting");Console.Out.Flush();break;
                case "account/login/start":
                    if(p.Str("type")!="chatgpt") throw new Exception("unexpected login type");
                    Reply(new{method="account/login/completed",@params=new{loginId="other",success=false}});
                    result=new{type="chatgpt",loginId="mine",authUrl="https://auth.openai.com/authorize?test=secret"};
                    if(profile!="login-cancel")
                        Reply(new{method="account/login/completed",@params=new{loginId="mine",success=profile!="login-error"}});
                    break;
                case "account/login/cancel":if(p.Str("loginId")!="mine") throw new Exception();break;
                case "account/read":
                    if(profile=="login-lost") break;
                    if(login=="signed-out") break;
                    result=new{userId=login!=""?login:relayOne?"relay-account-one":relayTwo?"relay-account-two":"simulated",
                    account=new{type="chatgpt",email=profile+"@example.test",planType="plus",workspaceName="demo"}};break;
                case "model/list":result=new{data=new[]{
                    new{model=Server.Astra,displayName="GPT-6.3 Astra",defaultReasoningEffort="high",supportedReasoningEfforts=new[]{new{reasoningEffort="high"},new{reasoningEffort="max"}}},
                    new{model="test-model",displayName="Test",defaultReasoningEffort="medium",supportedReasoningEfforts=new[]{new{reasoningEffort="medium"}}}}};break;
                case "account/rateLimits/read":
                    if(login=="signed-out") {
                        Reply(new{id=id,error=new{message="login required"}});
                        continue;
                    }
                    if(login!="") {result=Limits(login=="account-a"?20:60);break;}
                    if(systemErrorThread!="") {result=systemErrorThread=="normal-system-weekly"?Limits(50,100):Limits(100);break;}
                    string flag=relayOne?"CODEXPILOT_TEST_RELAY_ONE_READY":"CODEXPILOT_TEST_RELAY_TWO_READY";
                    result=Limits(Environment.GetEnvironmentVariable("CODEXPILOT_TEST_EXHAUSTED")=="1" ||
                        ((relayOne || relayTwo) && Environment.GetEnvironmentVariable(flag)!="1")?100:0);break;
                case "thread/list":
                    if((p.Num("limit")==60 || p.ContainsKey("includedThreadIds")) && !Equals(p.Get("currentAccountOnly"),false))
                        throw new Exception("manual picker must include other local accounts");
                    if(p.Num("limit")==100 && !p.ContainsKey("includedThreadIds") && !Equals(p.Get("currentAccountOnly"),true))
                        throw new Exception("automatic scan must stay on current account");
                    result=new {data=new[]{
                    new{id="01234567-1122-3344-5566-778899aabbcc",name="测试任务",preview="整理实验曲线",cwd=@"C:\Demo\report",updatedAt=Json.Now},
                    new{id="01234567-1122-3344-5566-778899aabbdd",name="回归分析",preview="分析样本数据与拟合误差",cwd=@"C:\Demo\data",updatedAt=Json.Now-600}}};break;
                case "thread/goal/get":
                    if(tid.StartsWith("relay-")) break;
                    if(tid.EndsWith("cc")) result=new{goal=new{status="active",createdAt=23}};
                    else if(tid=="goal-stop") result=new{goal=new{status=goalStatus,createdAt=23}};
                    else if(!tid.StartsWith("normal") && !tid.EndsWith("dd")) result=new{goal=new{status=resumed?"complete":"usageLimited",createdAt=23}};break;
                case "thread/read":
                    if(tid=="relay-missing" || (relayTwo && !attached && tid=="relay-original")) {
                        Reply(new{id=id,error=new{message="no rollout found for thread id "+tid}});
                        continue;
                    }
                    if(tid.StartsWith("relay-")) {
                        result=new{thread=new{id=tid,path=@"\\?\"+relayPath,status=new{type="idle"}}};break;
                    }
                    if(tid=="normal-hello-lost") loseHelloResponse=true;
                    result=new {thread=new {id=tid,model=Server.Astra,status=new{type=activeTurn==""?"idle":"active"}}};break;
                case "thread/turns/list":
                    if(tid==systemErrorThread || (quotaRestored && tid=="normal-system-limit")) {
                        if(tid=="normal-system-no-detail") {
                            Reply(new{id=id,error=new{message="turn detail unavailable"}});
                            continue;
                        }
                        bool pending=tid=="normal-system-late" && systemErrorReads++==0;
                        result=new{data=new[]{new{id=tid=="normal-system-other-turn"?"source":"turn-1",status=pending?"inProgress":"failed",
                            error=new{codexErrorInfo=tid=="normal-system-other-error"?"internalServerError":"usageLimitExceeded"}}}};
                        break;
                    }
                    if(tid.StartsWith("relay-")) {
                        string status=tid=="relay-active"?"inProgress":tid=="relay-done"?"completed":(tid=="relay-stop" || tid=="relay-external")?"interrupted":"failed";
                        result=new{data=new[]{new{id=attached && tid=="relay-race"?"newer":previous,status=status,completedAt=tid=="relay-external"?(long?)null:Json.Now,
                            error=new{codexErrorInfo=tid=="relay-error"?"rateLimitExceeded":"usageLimitExceeded"}}}};
                        break;
                    }
                    if(p.Str("itemsView")=="notLoaded") {result=new {data=new[]{new{id="open",status="inProgress"}}};break;}
                    if(tid=="normal-external-live") {result=new {data=new[]{new{id="open",status="inProgress"}}};break;}
                    if(tid=="normal-external-pending" || (tid=="normal-external-race" && attached) || tid=="normal-external-ended") {
                        result=new{data=new[]{new{id="open",status="interrupted",completedAt=tid=="normal-external-ended"?(long?)Json.Now:null}}};break;
                    }
                    if(tid=="goal-stop" && activeTurn!="") {result=new {data=new[]{new{id=activeTurn,status="inProgress"}}};break;}
                    if(tid.StartsWith("normal")) {
                        result=new{data=new[]{new{id=tid=="normal-race" && attached?"changed":"source",status="failed",error=new{codexErrorInfo="usageLimitExceeded"}}}};break;
                    }
                    result=new {data=new[]{new{status="completed",items=new object[]{
                    new{type="userMessage",content=new[]{new{type="text",text="请按组统计误差。"}}},
                    new{type="agentMessage",text="已完成分组统计，并导出报表。"}}}}};break;
                case "thread/resume":
                    if(tid=="normal-external-pending") throw new Exception("must not take over an occupied conversation");
                    if(tid.StartsWith("relay-")) {
                        if(!experimental || p.Str("modelProvider")!="openai" || p.Str("path")!=@"\\?\"+relayPath || !File.Exists(relayPath))
                            throw new Exception("must resume authoritative path");
                        if(tid!="relay-locked") {
                            attached=true;
                            result=new{thread=new{id=tid=="relay-wrong"?"different":tid,path=tid=="relay-copy"?relayPath+"-copy":relayPath}};
                            break;
                        }
                    }
                    if(tid=="normal-retry") return;
                    if(tid=="normal-busy" || tid=="relay-locked") {
                        Reply(new{id=id,error=new{message="thread already has an active writer"}});
                        continue;
                    }
                    attached=true;result=new {thread=new{id=tid}};break;
                case "thread/start":
                    if(relayOne || relayTwo) throw new Exception("relay must never create a conversation");
                    if(p.Str("ephemeral")!="False") throw new Exception();
                    if(String.Equals(p.Str("cwd"),Discovery.HelloFolder,StringComparison.OrdinalIgnoreCase)) {
                        if(p.Str("sandbox")!="read-only") throw new Exception();
                        result=new {thread=new{id="new-thread"}};break;
                    }
                    if(p.Str("cwd")=="" || p.ContainsKey("sandbox")) throw new Exception("newchat must pass cwd and preserve the configured sandbox");
                    if(String.Equals(Path.GetDirectoryName(p.Str("cwd")),Worker.NewChatRoot,StringComparison.OrdinalIgnoreCase)) {
                        string folder=Path.GetFileName(p.Str("cwd"));
                        Guid key;
                        if(!Guid.TryParseExact(folder,"N",out key) || !Directory.Exists(p.Str("cwd"))) throw new Exception("missing private new-chat cwd");
                        result=new {thread=new{id="newchat-local-"+folder}};break;
                    }
                    result=new {thread=new{id=p.Str("cwd").EndsWith("newchat-again",StringComparison.OrdinalIgnoreCase)?"newchat-again":"newchat-thread"}};break;
                case "thread/goal/set":
                    if(p.ContainsKey("objective")) throw new Exception();
                    if(tid=="goal-stop") {
                        if(p.Str("origin")!="user") throw new Exception("goal must be changed by user");
                        goalStatus=p.Str("status");
                        if(goalStatus=="active") activeTurn="turn-1";
                        else if(goalStatus!="paused") throw new Exception("invalid goal status");
                        result=new{goal=new{status=goalStatus,createdAt=23}};
                        break;
                    }
                    if(p.Str("status")!="active") throw new Exception();
                    resumed=true;break;
                case "turn/start":
                    if(relayOne || relayTwo) {
                        string prompt=p.Rows("input").Single().Str("text");
                        if(!attached || p.ContainsKey("cwd") || prompt!="测试接力" ||
                            (tid!="relay-original" && tid!="relay-uncertain")) throw new Exception("wrong relay target");
                        if(tid=="relay-uncertain") return;
                        result=new{turn=new{id=relayTurn}};break;
                    }
                    if(tid=="normal-system-limit" && quotaRestored) {
                        if(p.Rows("input").Single().Str("text")!=Continuation.DefaultText) throw new Exception("must resume the failed turn");
                        result=new{turn=new{id="turn-2"}};break;
                    }
                    if(tid=="normal-send-lost") return;
                    if(tid=="new-thread" && loseHelloResponse) return;
                    if(tid=="normal-max" && (p.Str("model")!=Server.Astra || p.Str("effort")!="max")) throw new Exception("wrong request");
                    if(tid=="newchat-thread" || tid=="newchat-again" || tid.StartsWith("newchat-local-",StringComparison.Ordinal)) {
                        var items=p.Rows("input").ToList();
                        if(items.Count==0 || items[0].Str("type")!="text" || !items[0].Str("text").Contains("测试\n内容"))
                            throw new Exception("newchat input missing text");
                    } else if(p.Rows("input").Single().Str("text")!=(tid=="new-thread"?"hello":"测试\n内容")) throw new Exception();
                    if(tid.StartsWith("normal-stop")) activeTurn="turn-1";
                    result=new {turn=new{id="turn-1"}};break;
                case "turn/interrupt":
                    if(tid=="normal-finished") {
                        Reply(new{id=id,error=new{message="turn already completed"}});continue;
                    }
                    if(tid.StartsWith("normal-stop") || tid=="goal-stop") {
                        if(activeTurn=="" || p.Str("turnId")!=activeTurn || (tid=="goal-stop" && goalStatus!="paused"))
                            throw new Exception("must interrupt the owned turn after pausing its goal");
                    }
                    break;
                default:throw new Exception(method);
            }
            Reply(new{id=id,result=result});
            if(method=="turn/interrupt" && activeTurn!="") {
                Reply(new{method="turn/completed",@params=new{threadId="another-thread",turn=new{id=activeTurn,status="interrupted"}}});
                if(tid!="normal-stop-no-confirm") {
                    Reply(new{method="turn/completed",@params=new{threadId=tid,turn=new{id=activeTurn,status="interrupted"}}});
                    activeTurn="";
                }
            }
            if(method=="turn/start" || (method=="thread/goal/set" && p.Str("status")=="active")) {
                if(tid=="normal-system-limit" && quotaRestored) {
                    Reply(new{method="turn/completed",@params=new{threadId=tid,turn=new{id="turn-2",status="completed"}}});
                    continue;
                }
                if(relayOne || relayTwo) {
                    string turn=relayTurn;
                    Reply(new{method="turn/started",@params=new{threadId=tid,turn=new{id=turn}}});
                    if(Environment.GetEnvironmentVariable("CODEXPILOT_TEST_RELAY_DONE")!="1") Reply(new{method="turn/completed",@params=new{threadId=tid,
                        turn=new{id=turn,status="failed",error=new{codexErrorInfo="usageLimitExceeded"}}}});
                    else Reply(new{method="turn/completed",@params=new{threadId=tid,turn=new{id=turn,status="completed"}}});
                    continue;
                }
                Reply(new{method="turn/started",@params=new{threadId=tid,turn=new{id="turn-1"}}});
                if(activeTurn!="") continue;
                if(tid.StartsWith("normal-system-")) {
                    systemErrorThread=tid;
                    Reply(new{method="thread/status/changed",@params=new{threadId=tid,status=new{type="systemError"}}});
                    continue;
                }
                if(tid=="approval") Reply(new{id=77,method="item/commandExecution/requestApproval",@params=new{threadId=tid}});
                else if(tid=="normal-again" || tid=="newchat-again") Reply(new{method="turn/completed",@params=new{threadId=tid,turn=new{id="turn-1",status="failed",error=new{codexErrorInfo="usageLimitExceeded"}}}});
                else Reply(new{method="turn/completed",@params=new{threadId=tid,turn=new{id="turn-1",status="completed"}}});
            }
        }
    }
    static void NewFeatures() {
        var meta=new Map {
            {"local-projects",new Map{{"a",new Map{{"name","A"}}},{"b",new Map{{"name","B"},{"rootPaths",new object[]{@"D:\B"}}}}}},
            {"project-order",new object[]{"b","a"}},{"pinned-thread-ids",new object[]{"z","y"}},
            {"thread-project-assignments",new Map{{"x",new Map{{"projectId","a"}}}}},
            {"app-server-project-id-by-legacy-project-id-by-host",new Map{{"local",new Map{{"b","native"}}}}}
        };
        var sidebar=Sidebar.Parse(meta);
        Expect(sidebar.Projects().Count==1 && sidebar.Projects()[0].Name=="B" && sidebar.Projects()[0].Path==@"D:\B","project options parsed in order");
        var rows=new[]{new Conversation{Id="x",Updated=19,Created=1},new Conversation{Id="y",Updated=10,Created=9},
            new Conversation{Id="z",Updated=1,Created=3},new Conversation{Id="w",ProjectId="native",Updated=6,Created=2},
            new Conversation{Id="r",Directory=@"\\?\D:\B\data",Updated=11,Created=5},new Conversation{Id="s",Updated=50,Created=8}};
        foreach(var item in rows) sidebar.Resolve(item);
        Expect(String.Concat(Sidebar.Sorted(rows,0).Select(row=>row.Id))=="zyrwxs","pin order + projects + fallback");
        Expect(Sidebar.Sorted(rows,1).First().Id=="s" && Sidebar.Sorted(rows,2).First().Id=="y","updated / created sorting");
        var state=new State();
        var job=new Job{Kind="resume",Thread="t"};
        var turn=new Map{{"id","one"},{"status","inProgress"}};
        var q=new Quota{Allowed=true,Reset=800};
        Expect(!Continuation.Check(state,job,turn,q,1) && job.Enabled,"monitor live chat");
        var err=new Map{{"codexErrorInfo","usageLimitExceeded"}};
        turn["status"]="failed";turn["error"]=err;q.Allowed=false;
        Expect(!Continuation.Check(state,job,turn,q,2) && job.Enabled,"wait for available quota");
        q.Allowed=true;
        Expect(Continuation.Check(state,job,turn,q,3),"explicit usage failure eligible");
        state.Claim(job,q,3);
        using(var store=new Store(":memory:")) {
            store.Save(state);
            Expect(!Continuation.Check(store.Load(),new Job{Kind="resume",Thread="t"},turn,q,5000),"persist exact turn deduplication");
        }
        turn["id"]="two";
        Expect(!Continuation.Check(state,job,turn,q,900) && !job.Enabled,"reject a newer unrelated turn");
        job.WatchTurn="two";job.Enabled=true;
        Expect(!Continuation.Check(state,job,turn,q,5) && Continuation.Check(state,job,turn,q,801),"avoid rapid repeats, permit next window");
        foreach(var status in new[]{"interrupted","completed"}) {
            turn["status"]=status;
            Expect(!Continuation.Limited(turn),"ignore "+status);
        }
        turn["status"]="failed";
        foreach(var code in new[]{"rateLimitExceeded","contextWindowExceeded","sessionBudgetExceeded","unauthorized","internalServerError",""}) {
            err["codexErrorInfo"]=code;err["message"]="usage limit";
            Expect(!Continuation.Limited(turn),"exclude non-quota error "+code);
        }
    }
    static void CheckVerdicts() {
        var app=new State();
        var job=new Job{Kind="resume",Thread="abc",WatchTurn="one",Text="go",Model=Server.Astra,Effort="max"};
        var quota=new Quota{Allowed=true,Five=80};
        var models=new List<ModelInfo>{new ModelInfo{Id=Server.Astra,Efforts=new[]{"max"}}};
        var turn=new Map{{"status","failed"},{"error",new Map{{"codexErrorInfo","usageLimitExceeded"}}},{"id","one"}};
        var thread=new Map{{"id","abc"},{"status",new Map{{"type","idle"}}}};
        Func<string> verdict=()=>CheckApp.Verdict(app,job,quota,thread,turn,null,models,"",Json.Now);
        Expect(verdict().StartsWith("[可续跑]"),"ready requires checked failure");
        job.Status="准备中";
        Expect(verdict().StartsWith("[等待调度]"),"preparing is not ready");
        job.Status="读取失败，待重试";
        Expect(verdict().StartsWith("[待核对]"),"failed poll is not ready");
        job.Status="等待检测";
        quota.Allowed=false;quota.Five=0;
        Expect(verdict().StartsWith("[等待额度]"),"quota wait separate from ready");
        quota.Allowed=true;quota.Five=20;
        job.Effort="other";
        Expect(verdict().StartsWith("[待核对]"),"invalid effort");
        job.Effort="max";app.Paused=true;
        Expect(verdict().StartsWith("[未就绪]"),"paused is never ready");
        app.Paused=false;turn["status"]="completed";
        Expect(verdict().StartsWith("[未就绪]"),"completed is never ready");
        var promptJob=new Job{Kind="prompt",Thread="abc",Text="go"};
        turn["status"]="interrupted";
        Expect(CheckApp.Verdict(app,promptJob,quota,thread,turn,null,models,"",Json.Now).StartsWith("[单次发送]"),
            "plain prompt stays one-shot in check");
        promptJob.ContinueOnLimit=true;
        Expect(CheckApp.Verdict(app,promptJob,quota,thread,turn,null,models,"",Json.Now).StartsWith("[可续跑]"),
            "auto-continue prompt accepts interrupted thread when quota is allowed");
        quota.Allowed=false;quota.Five=0;
        Expect(CheckApp.Verdict(app,promptJob,quota,thread,turn,null,models,"",Json.Now).StartsWith("[等待额度]"),
            "auto-continue prompt waits cleanly when quota is exhausted");
        quota.Allowed=true;quota.Five=20;
        using(var pulse=new Pulse()) {
            pulse.Start();pulse.Tick(Json.Now,Json.Now+10,false,false,false);
            Expect(Pulse.Read().Alive,"heartbeat visible");
        }
    }
    static void WindowTests() {
        var opts=new WatchOptions();
        var thread=new Map{{"id","watch"},{"name","demo"}};
        var live=new Map{{"id","1"},{"status","inProgress"}};
        var goal=new Map{{"status","active"},{"createdAt",5}};
        Expect(Discovery.Candidate(opts,thread,live,goal)==null,"global monitoring opt-in");
        opts.Enabled=true;opts.Since=100;
        var automatic=Discovery.Candidate(opts,thread,live,null);
        Expect(automatic.Kind=="resume" && automatic.Priority==2 && automatic.Automatic && automatic.WatchTurn=="1","ordinary global enrollment");
        Expect(Discovery.Candidate(opts,thread,live,goal).Kind=="goal","native goal preferred");
        opts.Goals=false;
        Expect(Discovery.Candidate(opts,thread,live,goal)==null,"never replace a disabled Goal with plain text");
        opts.Goals=true;opts.Excluded["watch"]="demo";
        Expect(Discovery.Candidate(opts,thread,live,null)==null,"excluded conversation");
        opts.Excluded.Clear();thread["cwd"]=Discovery.HelloFolder;
        Expect(Discovery.Candidate(opts,thread,live,null)==null,"exclude automatic Hello threads");
        thread["cwd"]="test";
        live["status"]="failed";live["error"]=new Map{{"codexErrorInfo","usageLimitExceeded"}};live["completedAt"]=98;
        Expect(Discovery.Candidate(opts,thread,live,null)==null,"ignore old quota failures");
        live["completedAt"]=104;
        Expect(Discovery.Candidate(opts,thread,live,null)!=null,"detect failure between polls");
        live["status"]="interrupted";
        Expect(Discovery.Candidate(opts,thread,live,null)==null,"manual stop ignored globally");
        var review=new HelloReview{Sent=100,Before=100,Attempts=1};
        Expect(review.Evaluate(new Quota{Reset=18100,Five=99},110)=="检测到新窗口","detect reset start near Hello");
        Expect(review.Evaluate(new Quota{Reset=750,Five=100},110)=="","wait for delayed quota update");
        review.Attempts++;
        Expect(review.Evaluate(null,135)=="新窗口未确认","no false positive without evidence");
        review.Reset=800;
        Expect(review.Evaluate(new Quota{Reset=800,Five=95},135)=="原窗口内发送","existing quota window");
        var previous=new State{LastHello=100,FullSince=90,Unconfirmed=true};
        Expect(!previous.HelloDue(new Job{Kind="full"},new Quota{Five=100},19000),"no repeat after unconfirmed Hello");
        var spans=WindowSpan.Build(new[]{new PointData{T=100,Reset=3000}},0,86400,8000,21000);
        Expect(spans.First().Kind=="已结束" && spans[1].Kind=="当前" && spans[2].Kind=="预计" && spans.Last().Start<86400,"past + current + predicted windows");
        Expect(WindowSpan.Build(new PointData[0],0,86400,8000,0).Count==0,"no forecast without reset time");
        var midnight=WindowSpan.Build(new PointData[0],0,86400,86000,95000);
        Expect(midnight.Count==1 && midnight[0].End==95000,"current window crosses midnight");
        var legacy=Json.Codec().Deserialize<State>("{\"PollSeconds\":73,\"Jobs\":[{\"Name\":\"original\"}]}");
        Expect(!legacy.Monitor.Enabled && legacy.PollSeconds==73 && legacy.Jobs.Single().Name=="original","upgrade keeps tasks and settings, monitor off");
        using(var store=new Store(":memory:")) {
            store.Sample(new Quota{Reset=18100},600);
            store.Save(new State{Monitor=opts,Review=review});
            Expect(store.Read(0).Single().Reset==18100 && store.Load().Monitor.Enabled && store.Load().Review.Sent==100,"timeline, opt-in and outstanding review persisted");
        }
    }
    static void AccountSwitchChecks() {
        string home=Path.Combine(Path.GetTempPath(),"pilot-switch-test-"+Guid.NewGuid().ToString("N"));
        string previousHome=Environment.GetEnvironmentVariable("CODEX_HOME");
        string auth=Path.Combine(home,"auth.json");
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("CODEX_HOME",home);
        var connection=new ReadConnection();
        try {
            File.WriteAllText(auth,"account-a");
            var before=connection.Query(s=>LoginAccount.Read(s).Key);
            var initialServer=connection.Query(s=>s);
            Expect(connection.Query(s=>ReferenceEquals(s,initialServer) && s.Limits().Five==80),
                "shared connection reuses the server for an unchanged login");
            File.WriteAllText(auth,"account-b");
            File.SetLastWriteTimeUtc(auth,DateTime.UtcNow.AddSeconds(-10));
            var after=connection.Query(s=>LoginAccount.Read(s).Key);
            Expect(before!="" && after!="" && before!=after &&
                connection.Query(s=>s.Limits()).Five==40,"shared connection follows a changed login and quota");
            var uiContext=SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            try {
                using(var db=new Store(":memory:")) new MainView(db).AccountSwitchChecks(auth);
            } finally {SynchronizationContext.SetSynchronizationContext(uiContext);}
        } finally {
            connection.Close();
            Environment.SetEnvironmentVariable("CODEX_HOME",previousHome);
            File.Delete(auth);
            File.Delete(Path.Combine(home,"test-keyring.txt"));
            Directory.Delete(home);
        }
    }
    static void Integration() {
        Environment.SetEnvironmentVariable("CODEXPILOT_CLI",Assembly.GetExecutingAssembly().Location);
        AccountSwitchChecks();
        LoginChecks();
        using(var server=new Server()) {
            var options=ModelInfo.List(server);
            Expect(ModelInfo.Supports(options,Server.Astra,"max") && !ModelInfo.Supports(options,"test-model","max"),"efforts follow model");
            var path=Path.Combine(Path.GetTempPath(),"pilot-tests-"+Guid.NewGuid().ToString("N"));
            var lib=new Library(path);
            var saved=lib.Load(server,"",false,false);
            string snippet=lib.Detail(server,saved.Rows.First());
            var hit=lib.Load(server,"",false,false);
            Expect(Object.ReferenceEquals(hit,saved) && hit.Rows.First().Detail==snippet,"reopening uses shared cache");
            var disk=new Library(path).Load(server,"",false,false);
            Expect(disk.Rows.First().Detail==snippet && !Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(path,"*.cache").Single())).Contains("测试任务"),"protected persistent cache roundtrip");
            var cacheFile=Directory.GetFiles(path,"*.cache").Single();
            var entropy=Encoding.UTF8.GetBytes(Path.GetFileNameWithoutExtension(cacheFile).Substring("threads-".Length));
            var legacy=Encoding.UTF8.GetBytes(Json.Codec().Serialize(new{Rows=new object[0],At=Json.Now,Next="old-cursor"}));
            File.WriteAllBytes(cacheFile,System.Security.Cryptography.ProtectedData.Protect(legacy,entropy,System.Security.Cryptography.DataProtectionScope.CurrentUser));
            var reloaded=new Library(path).Load(server,"",false,false);
            Expect(reloaded.AllLocalAccounts && reloaded.Rows.Count>0 && reloaded.Next!="old-cursor","old current-account-only cache cannot hide local history");
            Expect(!Object.ReferenceEquals(hit,lib.Load(server,"",true,false)),"manual refresh bypasses cache");
            foreach(string f in Directory.GetFiles(path,"*.cache")) File.Delete(f);
            Directory.Delete(path);
            var page=Conversation.ReadPage(server,"");
            Expect(page.Rows.First().Title=="测试任务","manual picker reads all locally accessible accounts");
            Expect(page.Rows[1].Matches("样本") && page.Rows[0].Matches("REPORT"),"search preview and project");
            Expect(page.Rows[0].ReadDetail(server).Contains("分组统计"),"last reply");
            var discovery=new Discovery();
            discovery.Scan(server,new WatchOptions{Enabled=true,Since=Json.Now},new HashSet<string>(),0);
            Expect(discovery.Jobs.Count==2 && discovery.Jobs[0].Kind=="goal" && discovery.Jobs[1].Kind=="resume","automatic scan stays on current account without sending");
            var filtered=new Discovery();
            filtered.Scan(server,new WatchOptions{Enabled=true,Since=Json.Now},new HashSet<string>{page.Rows[0].Id},0);
            Expect(filtered.Jobs.Count==1,"manual task takes precedence");
        }
        string accepted="";
        var r=Worker.Run(new Job{Kind="full"},q=>q.Five==100,id=>accepted=id);
        Expect(r.Success && accepted=="new-thread","new read-only thread + hello");
        r=Worker.Run(new Job{Kind="full"},q=>{throw new Exception("target still running");},
            id=>{},stoppedThread:"normal-external-live");
        Expect(r.Wait && r.Message.Contains("仍在执行"),"one-shot Hello waits for an externally owned active turn");
        r=Worker.Run(new Job{Thread="existing",Text="测试\n内容"},q=>true,id=>accepted=id);
        Expect(r.Success && accepted=="existing","resume + UTF-8 prompt");
        foreach(string threadId in new[]{"normal-external-pending","normal-external-race","normal-busy"}) {
            r=Worker.Run(new Job{Thread=threadId,Text="测试\n内容"},q=>{throw new Exception("must not claim an occupied thread");},
                id=>{throw new Exception("must not send into an occupied thread");});
            Expect(r.Wait && !r.Success && r.Message.Contains("占用"),
                "existing-chat prompt waits without sending: "+threadId);
        }
        r=Worker.Run(new Job{Thread="normal-external-ended",Text="测试\n内容"},q=>true,id=>accepted=id);
        Expect(r.Success && accepted=="normal-external-ended","existing-chat prompt can send after the external turn ends");
        r=Worker.Run(new Job{Thread="approval",Text="测试\n内容"},q=>true,id=>accepted=id);
        Expect(!r.Success && r.Message=="需人工确认","stop on approval");
        var normal=new Job{Kind="resume",Thread="normal",WatchTurn="source",Text="测试\n内容"};
        r=Worker.Run(normal,q=>true,id=>accepted=id);
        Expect(r.Success && accepted=="normal","ordinary resume in original conversation");
        var option=new WatchOptions{AstraMax=true,Prompt="测试\n内容"};
        var explicitJob=new Job{Kind="resume",Thread="normal-max",WatchTurn="source"};
        option.Apply(explicitJob);
        r=Worker.Run(explicitJob,q=>true,id=>accepted=id);
        Expect(r.Success && accepted=="normal-max","6.3 max is forwarded to turn/start");
        explicitJob.Model="unknown";accepted="";
        r=Worker.Run(explicitJob,q=>true,id=>accepted=id);
        Expect(!r.Success && accepted=="" && r.Message.Contains("未发送"),"unknown Max support stops before sending");
        normal.Thread="normal-race";accepted="";
        r=Worker.Run(normal,q=>true,id=>accepted=id);
        Expect(!r.Success && accepted=="","new user turn during handoff cancels resume");
        normal.Thread="normal-again";
        r=Worker.Run(normal,q=>true,id=>accepted=id);
        Expect(r.Wait && r.FailedTurn=="turn-1","second quota stop stays armed");
        r=Worker.Run(new Job{Thread="existing",Kind="goal",GoalId="23"},q=>true,id=>accepted=id);
        Expect(r.Success,"native Goal lifecycle");
        normal.Thread="normal-retry";
        r=Worker.Run(normal,q=>{throw new Exception("preflight failed before claim");},id=>{});
        Expect(r.Wait && r.RetryConnection,"connection failure before submit stays enabled for automatic retry");
        normal.Thread="normal-send-lost";
        r=Worker.Run(normal,q=>true,id=>{});
        Expect(!r.Wait && !r.RetryConnection && r.ReviewRequired,"lost submit response cannot cause a repeated prompt");

        normal.Thread="normal-inspect";
        accepted="";
        r=Worker.Run(normal,q=>{throw new Exception("checks may not claim");},id=>accepted=id,checkOnly:true);
        Expect(r.Success && accepted=="","handoff inspection takes the same preparation path without sending");
        var evidence=new List<string>();
        r=Worker.Run(normal,q=>true,id=>{},observed:(id,turn,status)=>evidence.Add(status+":"+turn));
        Expect(r.Success && evidence.SequenceEqual(new[]{"submitted:turn-1","inProgress:turn-1","completed:turn-1"}),
            "submission, confirmed execution and final result are distinct");
        var reportState=new State();
        reportState.Jobs.Add(new Job{Kind="resume",Thread="normal-inspect",Name="可接管",Text="测试\n内容"});
        reportState.Jobs.Add(new Job{Kind="resume",Thread="normal-busy",Name="被桌面端占用",Text="测试\n内容"});
        reportState.Jobs.Add(new Job{Kind="goal",Thread="goal-inspect",Name="目标续跑"});
        string report=CheckApp.Report(reportState,"",CancellationToken.None);
        Expect(report.Contains("接管通过 2 项") && report.Contains("待处理 1 项") && report.Contains("切离目标对话"),
            "report checks actual write ownership, including a Goal not yet observed by scheduler");
        Environment.SetEnvironmentVariable("CODEXPILOT_TEST_EXHAUSTED","1");
        try {
            reportState.Jobs.RemoveAt(1);
            reportState.Jobs.Add(new Job{Kind="prompt",ContinueOnLimit=true,Thread="interrupted-thread",Name="发送后自动续跑",Text="测试\n内容"});
            string waiting=CheckApp.Report(reportState,"",CancellationToken.None);
            Expect(waiting.Contains("后台续跑条件已核对") && waiting.Contains("[等待额度] 接管检查通过") && waiting.Contains("发送并自动续跑"),
                "exhausted quota can pass handoff checks for resume and auto-continue prompt");
        } finally {Environment.SetEnvironmentVariable("CODEXPILOT_TEST_EXHAUSTED",null);}
        var oneShot=Worker.Run(new Job{Kind="prompt",Thread="normal-again",Text="测试\n内容"},q=>true,id=>{});
        Expect(!oneShot.Wait && oneShot.FailedTurn=="","one-shot prompt does not arm continuation on quota limit");
        var autoPrompt=Worker.Run(new Job{Kind="prompt",ContinueOnLimit=true,Thread="normal-again",Text="测试\n内容"},q=>true,id=>{});
        Expect(autoPrompt.Wait && autoPrompt.FailedTurn=="turn-1","auto-continue prompt captures failed turn on quota limit");
        foreach(var suffix in new[]{"limit","late"}) {
            var systemLimit=Worker.Run(new Job{Kind="prompt",ContinueOnLimit=true,Thread="normal-system-"+suffix,Text="测试\n内容"},q=>true,id=>{});
            Expect(systemLimit.Wait && systemLimit.FailedTurn=="turn-1" && systemLimit.NextQuotaCheck>Json.Now,
                "systemError verifies the current turn and exhausted five-hour window: "+suffix);
        }
        foreach(var suffix in new[]{"other-error","other-turn","weekly","no-detail","limit"}) {
            var failed=Worker.Run(new Job{Kind="prompt",ContinueOnLimit=suffix!="limit",Thread="normal-system-"+suffix,Text="测试\n内容"},q=>true,id=>{});
            Expect(!failed.Wait && failed.FailedTurn=="" && failed.Message=="对话发生错误","systemError keeps original result: "+suffix);
        }
        string newDir=Path.Combine(Path.GetTempPath(),"codexpilot-newchat-"+Guid.NewGuid().ToString("N"));
        string againDir=Path.Combine(newDir,"newchat-again");
        Directory.CreateDirectory(againDir);
        string imgFile=Path.Combine(newDir,"shot.png");
        string txtFile=Path.Combine(newDir,"note.md");
        string binFile=Path.Combine(newDir,"doc.pdf");
        File.WriteAllBytes(imgFile,new byte[]{137,80,78,71});
        File.WriteAllText(txtFile,"hello spec");
        File.WriteAllBytes(binFile,new byte[]{37,80,68,70,0,1});
        try {
            var built=Attachments.BuildInput("测试\n内容",new List<string>{imgFile,txtFile,binFile});
            var serialized=Json.Codec().Deserialize<object[]>(Json.Codec().Serialize(built)).OfType<Map>().ToList();
            Expect(serialized.Count==2 && serialized[0].Str("type")=="text" && serialized[0].Str("text").Contains("hello spec") &&
                serialized[0].Str("text").Contains("doc.pdf") && serialized[1].Str("type")=="localImage" &&
                serialized[1].Str("path").EndsWith("shot.png"),"attachments build native localImage + inline text + binary path");
            string createdId="";
            var newOk=Worker.Run(new Job{Kind="newchat",Cwd=newDir,Text="测试\n内容",Files=new List<string>{imgFile,txtFile}},
                q=>true,id=>{createdId=id;});
            Expect(newOk.Success && createdId=="newchat-thread","newchat starts thread in cwd with attachments");
            createdId="";
            try {
                var noProject=new Job{Kind="newchat",Text="测试\n内容",Files=new List<string>{imgFile,txtFile}};
                var verdict=CheckApp.Verdict(new State(),noProject,new Quota{Allowed=true,Five=100},null,null,null,null,"",Json.Now);
                Expect(verdict.StartsWith("[可续跑]"),"newchat without a project passes the readiness check");
                var local=Worker.Run(noProject,q=>true,id=>{createdId=id;});
                Expect(local.Success && createdId.StartsWith("newchat-local-",StringComparison.Ordinal),"newchat without a project starts in a dedicated folder and sends attachments");
            } finally {
                Guid key;
                if(createdId.StartsWith("newchat-local-",StringComparison.Ordinal) && Guid.TryParseExact(createdId.Substring(14),"N",out key))
                    Directory.Delete(Path.Combine(Worker.NewChatRoot,key.ToString("N")));
            }
            var newMissing=Worker.Run(new Job{Kind="newchat",Cwd=Path.Combine(newDir,"missing"),Text="测试\n内容"},q=>true,id=>{});
            Expect(!newMissing.Success && newMissing.Message.Contains("工作目录不存在"),"newchat rejects missing cwd");
            var newAgain=Worker.Run(new Job{Kind="newchat",ContinueOnLimit=true,Cwd=againDir,Text="测试\n内容"},q=>true,id=>{createdId=id;});
            Expect(newAgain.Wait && newAgain.FailedTurn=="turn-1" && createdId=="newchat-again","newchat auto-continue captures failed turn");
            var ncBatch=new State{Jobs=new List<Job>{
                new Job{Kind="newchat",Cwd=newDir,Text="a",Ready=true,Priority=1},
                new Job{Kind="newchat",Cwd=againDir,Text="b",Ready=true,Priority=1}}};
            Expect(ncBatch.SelectBatch().Count==2,"two P1 newchat jobs do not collide on empty thread id");
            var ncVerdict=CheckApp.Verdict(new State(),new Job{Kind="newchat",Cwd=newDir,Text="go",Files=new List<string>{imgFile}},
                new Quota{Allowed=false,Five=0},null,null,null,null,"",Json.Now);
            Expect(ncVerdict.StartsWith("[等待额度]"),"newchat check waits cleanly when quota exhausted");
        } finally {
            Directory.Delete(newDir,true);
        }

        using(var stop=new CancellationTokenSource()) {
            r=Worker.Run(new Job{Thread="normal-stop",Text="测试\n内容"},q=>{stop.Cancel();return true;},
                id=>{throw new Exception("cancelled prompt was sent");},stop.Token);
            Expect(r.Message=="已停止，未发送","pause during preparation never sends the prompt");
        }
        foreach(string thread in new[]{"normal-stop","goal-stop","normal-finished","normal-stop-no-confirm"}) {
            var job=new Job{Thread=thread,Kind=thread=="goal-stop"?"goal":"resume",GoalId="23",WatchTurn="source",Text="测试\n内容"};
            using(var stop=new CancellationTokenSource()) {
                r=Worker.Run(job,q=>true,id=>stop.Cancel(),stop.Token);
                if(thread=="normal-finished") Expect(r.Success,"completion racing with stop is still reported as complete");
                else if(thread=="normal-stop-no-confirm")
                    Expect(!r.Success && r.Message.Contains("停止待核对"),"other thread event cannot confirm cancellation");
                else Expect(r.Message=="已停止" && !r.Wait,"owning connection stops "+thread);
            }
        }
    }
    static void LoginChecks() {
        string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var added=LoginAccount.Add(CancellationToken.None,url=>{},root);
            Expect(LoginAccount.SavedHomes(root).Single()==added.Home &&
                LoginAccount.Load(added.Home,CancellationToken.None).Key==added.Key,"new managed profile discovered after restart");
            File.Delete(Path.Combine(added.Home,".pilot-login"));
            Directory.Delete(added.Home);
            foreach(var profile in new[]{"login-ok","login-cancel","login-error","login-lost"}) {
                string home=Directory.CreateDirectory(Path.Combine(root,profile)).FullName;
                using(var stop=new CancellationTokenSource()) {
                    bool opened=false;
                    try {
                        var account=LoginAccount.Login(home,stop.Token,url=>{
                            opened=true;
                            if(profile=="login-cancel") stop.Cancel();
                        });
                        var again=LoginAccount.Load(home,stop.Token);
                        Expect(profile=="login-ok" && opened && again.Key!="" && account.Key==again.Key &&
                            again.ToString().Contains("login-ok@example.test"),"official login completion matched by ID and remembered after restart");
                    } catch(OperationCanceledException) {
                        Expect(profile=="login-cancel" && opened,"cancelling authorization does not select an account");
                    } catch(InvalidOperationException e) {
                        Expect((profile=="login-error" || profile=="login-lost") && opened && !e.Message.Contains("secret"),
                            profile+" rejected without exposing the URL");
                    }
                }
                Directory.Delete(home);
            }
        } finally {Directory.Delete(root);}
        Expect(!LoginAccount.Trusted("https://auth.openai.com.example.org/") && !LoginAccount.Trusted("file:///C:/test") &&
            LoginAccount.Trusted("https://chatgpt.com/auth/"),"login opens only official HTTPS origins");
    }
    [STAThread] public static int Main(string[] args) {
        if(args.Length>0 && args[0]=="app-server") {Fake();return 0;}
        if(args.Length>0 && args[0]=="release-probe") {
            try {
                var release=ReleaseUpdate.CheckAsync(new Version(0,0,0)).GetAwaiter().GetResult();
                Expect(release!=null,"read public GitHub release metadata through the application client");
                Console.WriteLine(release.Tag+" "+release.Url);
                return 0;
            } catch(Exception error) {
                for(var cause=error;cause!=null;cause=cause.InnerException)
                    Console.Error.WriteLine(cause.GetType().Name+" "+cause.Message);
                return 1;
            }
        }
        if(args.Length>0 && args[0]=="relay-unlock") {
            var password=Environment.GetEnvironmentVariable("CODEXPILOT_TEST_RELAY_PASSWORD");
            Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_PASSWORD",null);
            var token=RelayUnlock.CreateToken(password);
            Expect(token!=null && token!=password && RelayUnlock.IsUnlocked(token),"supplied release password creates a protected unlock token");
            using(var db=new Store(":memory:")) {
                db.Save(new State{RelayUnlockToken=token});
                Expect(new MainView(db).RelayAccessChecks(),"restart restores a valid unlock and rejects an invalid token");
            }
            return 0;
        }
        if(args.Length==2 && args[0]=="activate-test") {
            using(var signal=EventWaitHandle.OpenExisting(args[1])) Desktop.RequestActivation(signal);
            return 0;
        }
        if(args.Length==2 && args[0]=="migration") {
            using(var db=new Store(args[1])) {
                var old=db.Load();
                Expect(old.PollSeconds==77 && old.Jobs.Single().Name=="migration" && !old.Monitor.Enabled,"legacy database configuration retained");
                Expect(db.Read(0).Single().Reset==0 && db.Read(0).Single().Five==73,"legacy history retained without guessing reset times");
            }
            return 0;
        }
        if(args.Length>0 && args[0]=="relay") {
            Environment.SetEnvironmentVariable("CODEXPILOT_CLI",Assembly.GetExecutingAssembly().Location);
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            using(var db=new Store(":memory:")) Expect(new MainView(db).RelayChecks(),"repeated same-thread relay");
            return 0;
        }
        if(args.Length>0 && args[0]=="account") {
            var current=LoginAccount.Load(null,CancellationToken.None);
            Expect(current.Key!="" && Directory.Exists(current.Home) &&
                LoginAccount.Load(current.Home,CancellationToken.None).Key==current.Key,"live current account resolved and confirmed by directory");
            return 0;
        }
        if(args.Length>0 && args[0]=="models") {
            using(var s=new Server()) {
                var models=new Library(null).Models(s);
                Expect(models.Any(x=>x.Efforts.Length>0),"live model list with supported efforts");
                Console.WriteLine("Models "+models.Count+"; 6.3 Astra max "+ModelInfo.Supports(models,Server.Astra,"max"));
            }
            return 0;
        }
        if(args.Length>0 && args[0]=="probe") {
            using(var s=new Server()) {
                var q=s.Limits();
                Expect(q.Five>=0,"real 5h window");Expect(q.Week>=0,"real weekly window");
                Console.WriteLine("Usage allowed: "+q.Allowed);
                var layout=Sidebar.Read();
                var page=layout.Fetch(s,"",0,"");
                Console.WriteLine("Metadata: "+layout.Available+"; groups: "+page.Rows.Select(row=>row.Group).Distinct().Count());
                Expect(page.Rows.Any(row=>row.GroupOrder>=0 && row.GroupOrder<int.MaxValue),"mapped local project");
                var chronological=layout.Fetch(s,"",2,"").Rows;
                Expect(chronological.Select(row=>row.Created).SequenceEqual(chronological.Select(row=>row.Created).OrderByDescending(v=>v)),"real created_at order");
                var target=page.Rows.First().Id;
                var header=s.Call("thread/turns/list",new {threadId=target,limit=1,itemsView="notLoaded"}).Rows("data").FirstOrDefault();
                Expect(header.Str("id")!="" && header.Str("status")!="","metadata only turn status");
                Expect(Continuation.Latest(s,target).Str("id")!="","real latest turn ID");
                s.Goal(target);
                Expect(true,"read native goal status before continuation");
                Expect(page.Rows.Count>0,"real conversation list (contents omitted)");
                Expect(page.Rows.Any(row=>row.Preview!=""),"real preview");
                Expect(page.Rows.First().ReadDetail(s)!="","recent exchange available (contents omitted)");
            }
            return 0;
        }
        CheckVerdicts();
        NewFeatures();
        WindowTests();
        var q1=Quota.Read(Parse(Json.Codec().Serialize(Limits())));
        Expect(Json.Codec().Deserialize<State>("{\"Jobs\":[]}").PollSeconds==600,"old settings default to 10 min");
        Expect(Json.Codec().Deserialize<State>("{\"Jobs\":[]}").KeepAwake,"old settings default to keep awake enabled");
        var wakeState=new State();
        Expect(!wakeState.HasActiveWork,"idle state needs no wake lock");
        var wakeJob=new Job{Kind="resume",Enabled=true};
        wakeState.Jobs.Add(wakeJob);
        Expect(wakeState.HasActiveWork,"enabled task activates wake lock");
        wakeState.Paused=true;
        Expect(!wakeState.HasActiveWork,"paused state without running jobs releases wake lock");
        wakeJob.Running=true;
        Expect(wakeState.HasActiveWork,"running job retains wake lock until stopped");
        wakeJob.Running=false;wakeJob.Enabled=false;wakeState.Paused=false;
        wakeState.Monitor.Enabled=true;
        Expect(wakeState.HasActiveWork,"global monitor activates wake lock");
        wakeState.Monitor.Enabled=false;
        wakeJob.StopRule=new StopRule{Phase=StopPhase.Waiting};
        Expect(wakeState.HasActiveWork,"waiting stop rule activates wake lock");
        wakeJob.StopRule.Phase=StopPhase.Review;
        Expect(!wakeState.HasActiveWork,"review stop rule releases wake lock");
        var calls=new List<uint>();
        bool failWake=false;
        using(var lockObj=new WakeLock(flags=>{calls.Add(flags);return failWake?0u:WakeLock.EsContinuous;})) {
            Expect(!lockObj.Update(false) && calls.Count==0,"idle wake lock issues no call");
            Expect(lockObj.Update(true) && lockObj.Active && calls.Last()==(WakeLock.EsContinuous|WakeLock.EsSystemRequired),"acquire wake lock");
            Expect(!lockObj.Update(true) && calls.Count==1,"redundant acquire skipped");
            Expect(lockObj.Update(false) && !lockObj.Active && calls.Last()==WakeLock.EsContinuous,"release wake lock");
            failWake=true;
            Expect(lockObj.Update(true) && !lockObj.Active && lockObj.Failed,"record failed wake lock");
            failWake=false;
            Expect(lockObj.Update(true) && lockObj.Active && !lockObj.Failed,"recover from failed wake lock");
        }
        Expect(calls.Last()==WakeLock.EsContinuous,"dispose releases active wake lock");
        int seconds;
        Expect(MainView.Seconds(" 90 ",out seconds) && seconds==90 && MainView.Seconds("1",out seconds),"custom positive seconds");
        Expect(!MainView.Seconds("0",out seconds) && !MainView.Seconds("-1",out seconds) && !MainView.Seconds("2.5",out seconds) && !MainView.Seconds("abc",out seconds),"invalid intervals rejected");
        Expect(MainView.Presets.SequenceEqual(new[]{60,300,600,900,1800}),"preset choices");
        Expect(PointData.FullTime(new List<PointData>{new PointData{T=10,Five=100},new PointData{T=610,Five=100,Interval=600},new PointData{T=2410,Five=100,Interval=1800}})==2400,"long intervals counted");
        Expect(q1.Five==100 && q1.Week==90 && q1.Allowed,"remaining vs used");
        var raw=Parse(Json.Codec().Serialize(Limits()));
        raw["ordinaryUsageAllowed"]=null;
        Expect(!Quota.Read(raw).Allowed,"unknown backend permission");
        raw["ordinaryUsageAllowed"]=true;raw.Obj("rateLimits").Obj("secondary")["usedPercent"]=100;
        Expect(!Quota.Read(raw).Allowed,"weekly exhaustion");
        var a=new Job{Thread="a",Ready=true};var b=new Job{Thread="b",Ready=true};
        var c=new Job{Thread="a",Ready=true};var d=new Job{Thread="d",Ready=true,Priority=2};
        var hello=new Job{Kind="full",Ready=true};var state=new State{Jobs=new List<Job>{hello,a,b,c,d}};
        Expect(state.SelectBatch().SequenceEqual(new[]{a,b}),"same rank + conversation mutex");
        a.Running=true;b.Ready=false;Expect(!state.SelectBatch().Any(),"wait for active peer");
        a.Running=false;a.Ready=false;c.Ready=false;Expect(state.SelectBatch().Single()==d,"next rank");
        d.Ready=false;Expect(state.SelectBatch().Single()==hello,"hello last");
        state.Paused=true;Expect(!state.SelectBatch().Any(),"pause");
        long now=Json.Now;state.Observe(q1,now);
        Expect(state.HelloDue(hello,q1,now),"first full window");state.Claim(hello,q1,now);
        Expect(!state.HelloDue(hello,q1,now+30),"no duplicate");
        q1.Reset+=3600;Expect(!state.HelloDue(hello,q1,now+90),"moving reset timestamp");
        q1.Five=70;state.Observe(q1,now+100);
        Expect(!state.HelloDue(hello,q1,now+120),"skip if used");
        q1.Five=100;state.Observe(q1,now+4000);
        Expect(state.HelloDue(hello,q1,now+4000),"next full window");
        var day=new Job{Kind="daily",At="07:00"};
        DateTime t=DateTime.Today.AddHours(7);day.Arm(t.AddMinutes(-1));
        long due=new DateTimeOffset(t).ToUnixTimeSeconds();
        Expect(!state.HelloDue(day,q1,due-1) && state.HelloDue(day,q1,due),"daily local time");
        state.Claim(day,q1,due);Expect(!state.HelloDue(day,q1,due+60),"daily once");
        day.Arm(t.AddHours(1));Expect(!state.HelloDue(day,q1,due+7200),"do not backfill");
        long cutoff;
        Expect(MainView.TryStopTime(DateTime.Today.AddDays(1),"08:00",Json.Now,out cutoff) &&
            Json.Local(cutoff)==DateTime.Today.AddDays(1).AddHours(8) &&
            !MainView.TryStopTime(DateTime.Today.AddDays(-1),"08:00",Json.Now,out cutoff),"stop time uses an explicit future local date");
        using(var db=new Store(":memory:")) {
            var guarded=new State();
            guarded.Jobs.Add(new Job{Kind="resume",StopRule=new StopRule{At=now+1}});
            guarded.Jobs.Add(new Job{Kind="goal"});
            db.Save(guarded);guarded=db.Load();
            Expect(guarded.ExpireStops(now).Count==0 && !guarded.HelloDue(new Job{Kind="full"},q1,now),
                "before the persisted deadline, regular Hello yields to the rule");
            Expect(guarded.ExpireStops(now+1).Count==1 && !guarded.Jobs[0].Enabled && guarded.Jobs[1].Enabled,
                "only the selected task expires at its deadline");
            guarded.Jobs[0].StopRule.Phase=StopPhase.Claimed;
            db.Save(guarded);guarded=db.Load();guarded.Recover();
            Expect(guarded.Jobs[0].StopRule.Phase==StopPhase.Review && !guarded.Jobs[0].Enabled &&
                guarded.ExpireStops(now+2).Count==0,"restart after a claimed Hello does not schedule a second send");
        }
        using(var db=new Store(":memory:")) {
            a.Text="测试 ' 中文\nhello";db.Save(state);var s=db.Load();s.Recover();
            Expect(s.Jobs.Count==5 && s.Jobs[1].Text==a.Text && !s.Jobs[0].Enabled && s.LastDay==state.LastDay,"SQLite + crash guard");
            state.PollSeconds=73;db.Save(state);Expect(db.Load().PollSeconds==73,"custom interval persists");
            db.Sample(q1,73);db.Log("test",true);Expect(db.Read(0).Single().Interval==73 && db.Count(0)==1,"sampling and logs");
        }
        Expect(PointData.FullTime(new List<PointData>{new PointData{T=1,Five=100},new PointData{T=31,Five=100},new PointData{T=510,Five=100}})==30,"exclude offline gaps");
        var hoverSamples=new List<PointData>{new PointData{T=10},new PointData{T=40},new PointData{T=510}};
        Expect(PointData.Nearest(hoverSamples,16,3)==hoverSamples[0] && PointData.Nearest(hoverSamples,510,3)==hoverSamples[2] &&
            PointData.Nearest(hoverSamples,37,3)==hoverSamples[1] && PointData.Nearest(hoverSamples,300,3)==null &&
            PointData.Nearest(hoverSamples,520,3)==null,"trend hover resolves real samples without bridging offline gaps");
        Expect(RelayUnlock.CreateToken("wrongkey")==null && !RelayUnlock.IsUnlocked("") && !RelayUnlock.IsUnlocked("bad-token"),
            "wrong relay password and invalid unlock token are rejected");
        var payment=RelayUnlock.ReadPaymentImage();
        Expect(payment.PixelWidth==1080 && payment.PixelHeight==1620 && RelayUnlock.PaymentInstructions.Contains("1579222504@qq.com"),
            "relay payment panel has the bundled Alipay image and contact text");
        var installed=new Version(1,9,4,0);
        const string stableRelease="{\"tag_name\":\"v1.10.0\",\"draft\":false,\"prerelease\":false}";
        var newer=ReleaseUpdate.FromRelease(stableRelease,installed);
        Expect(newer!=null && newer.Url=="https://github.com/zaxx2006/CodexPilot/releases/tag/v1.10.0",
            "GitHub release versions are compared numerically and linked to the official repository");
        Expect(ReleaseUpdate.FromRelease(stableRelease,new Version(1,10,0,0))==null &&
            ReleaseUpdate.FromRelease(stableRelease,new Version(1,10,1,0))==null &&
            ReleaseUpdate.FromRelease(stableRelease.Replace("1.10.0","1.10.0-beta"),installed)==null &&
            ReleaseUpdate.FromRelease(stableRelease.Replace("\"draft\":false","\"draft\":true"),installed)==null &&
            ReleaseUpdate.FromRelease(stableRelease.Replace("\"prerelease\":false","\"prerelease\":true"),installed)==null,
            "equal, older, draft, and prerelease builds do not trigger notifications");
        if(args.Length>0 && args[0]=="smoke") {
            Environment.SetEnvironmentVariable("CODEXPILOT_CLI",Assembly.GetExecutingAssembly().Location);
            new Application();
            using(var db=new Store(":memory:")) {
                var ui=new MainView(db);
                ui.Smoke(args.Length>1?args[1]:null);
            }
            Expect(true,"window, tray, editor, concurrent batch, lower priority, pause + restore");
        } else if(args.Length>1 && args[0]=="preview") {
            new Application();
            using(var db=new Store(":memory:")) {
                var ui=new MainView(db);ui.Preview(args[1]);
            }
        } else {
            Integration();
            var previous=SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            try {
                using(var db=new Store(":memory:")) {
                    var ui=new MainView(db);
                    Expect(ui.ActivationChecks(),"second process posts a restore request to the existing UI dispatcher");
                    Expect(ui.StopChecks(),"global pause, resume and per-task stop from the window controls");
                    Expect(ui.ProjectChecks(),"project and recent sections collapse independently while preserving selection and search");
                    Expect(ui.NewChatEditorChecks(),"editor preserves existing folders, offers no project, and accepts file drops over the prompt and attachment area");
                    Expect(ui.RelayUnlockEntryChecks(),"clicking relay requests an unlock and cancel keeps the original task type");
                    Expect(ui.DiagnosticChecks(),"main window shows live diagnostics and retains uncertain automatic Goal");
                    Expect(ui.WatchTooltipChecks(),"watch tooltip explains quota continuation and preserves monitoring warnings");
                    Expect(ui.TrendHoverChecks(),"today and seven-day charts show recorded time and both quotas, with no trend overlay in the timeline");
                    Expect(ui.ReleaseUpdateChecks(newer),"a newer release exposes the update button and clearing it hides the button");
                    Expect(ui.TimedStopChecks(),"timed stop interrupts its task, waits for full quota, sends once and guards lost replies");
                    Expect(ui.RelayChecks(),"same conversation across repeated quota resets and account changes");
                    Expect(ui.PromptContinueChecks(),"auto-continue prompt promotes to resume on quota limit and finishes normally on completion");
                }
                using(var db=new Store(":memory:")) {
                    var ui=new MainView(db);
                    Expect(ui.SystemErrorContinueChecks(),"systemError keeps the prompt queued until quota is restored, then resumes once in the same thread");
                }
                using(var db=new Store(":memory:")) {
                    var trace=new List<uint>();
                    using(var wake=new WakeLock(flags=>{trace.Add(flags);return WakeLock.EsContinuous;})) {
                        var ui=new MainView(db,null,wake);
                        Expect(ui.WakeLockChecks(trace),"wake lock UI toggle, banner states, persistence and pause/resume lifecycle");
                    }
                    Expect(trace.Count>0 && trace.Last()==WakeLock.EsContinuous,"wake lock released on cleanup");
                }
            } finally {SynchronizationContext.SetSynchronizationContext(previous);}
        }
        Console.WriteLine(n+" checks passed");return 0;
    }
}
internal partial class MainView {
    public void AccountSwitchChecks(string auth) {
        state.Paused=true;
        try {
            PollIfDue();
            Tests.Expect(PumpUntil(()=>!checking && quota!=null && quota.Five==40 && next>Json.Now),
                "monitor samples the current account with scheduling paused");
            File.Delete(auth);
            PollIfDue();
            Tests.Expect(PumpUntil(()=>!checking && quota==null && problem.Contains("login required") && next>Json.Now),
                "sign-out clears the previous quota ahead of the scheduled poll");
            File.WriteAllText(auth,"account-a");
            PollIfDue();
            Tests.Expect(PumpUntil(()=>!checking && quota!=null && quota.Five==80 && next>Json.Now),
                "sign-in refreshes the quota ahead of the scheduled poll");
            var unchanged=connection.LoginStamp();
            File.WriteAllText(auth,"account-b");
            File.SetLastWriteTimeUtc(auth,unchanged.Item1);
            Tests.Expect(Equals(unchanged,connection.LoginStamp()),"fixture preserves login file metadata");
            Btn("Refresh").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Tests.Expect(PumpUntil(()=>!checking && quota!=null && quota.Five==40),
                "manual refresh reloads the login even when file metadata is unchanged");
            var keyring=Path.Combine(Path.GetDirectoryName(auth),"test-keyring.txt");
            File.WriteAllText(keyring,"account-b");
            File.Delete(auth);
            PollIfDue();
            Tests.Expect(PumpUntil(()=>!checking && quota!=null && quota.Five==40 && next>Json.Now),
                "monitor can read a login stored outside auth.json");
            File.WriteAllText(keyring,"account-a");
            next=Json.Now;
            PollIfDue();
            Tests.Expect(PumpUntil(()=>!checking && quota!=null && quota.Five==80),
                "scheduled poll reloads a login stored outside auth.json");
        } finally {connection.Close();}
    }
    public bool RelayChecks() {
        bool previousAccess=state.RelayUnlocked;
        string fixture=Path.Combine(Path.GetTempPath(),"codexpilot-relay-test-"+Guid.NewGuid().ToString("N"));
        var plan=new RelayPlan{FirstHome=Path.Combine(fixture,"pilot-relay-one"),
            SecondHome=Path.Combine(fixture,"pilot-relay-two")};
        string same=Path.Combine(fixture,"pilot-relay-same");
        var folders=new[]{plan.FirstHome,plan.SecondHome,same};
        foreach(string folder in folders) Directory.CreateDirectory(folder);
        var path=Path.Combine(fixture,"rollout-test.jsonl");
        File.WriteAllText(path,"");
        if(!RelayPlan.HasRollout(path) || !RelayPlan.HasRollout(@"\\?\"+path) ||
            RelayPlan.HasRollout(@"\\?\"+path+".missing") || RelayPlan.HasRollout(@"\\?\"+fixture) ||
            !RelayPlan.SamePath(@"\\?\UNC\host\share\file",@"\\host\share\file") ||
            !RelayPlan.SamePath(@"\\?\"+path,path)) throw new Exception("extended rollout path handling");
        Console.WriteLine("PASS extended paths, missing files and directory rejection");
        Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_PATH",path);
        try {
            var panel=new System.Windows.Controls.StackPanel{Background=Brushes.White};
            var choices=new RelayAccounts(win,panel,plan);
            choices.Start(fixture);
            var configured=new RelayPlan();
            if(!PumpUntil(()=>choices.Apply(configured)=="") || !configured.Bound || configured.FirstHome!=plan.FirstHome || configured.SecondHome!=plan.SecondHome) return false;
            var a=Private<System.Windows.Controls.ComboBox>(choices,"first");
            var b=Private<System.Windows.Controls.ComboBox>(choices,"second");
            var current=b.SelectedItem;
            b.SelectedItem=a.SelectedItem;
            if(choices.Apply(new RelayPlan())=="") return false;
            b.SelectedItem=current;
            panel.Measure(new Size(510,250));panel.Arrange(new Rect(0,0,510,250));panel.UpdateLayout();
            if(a.ActualWidth<250 || b.ActualWidth<250 || panel.DesiredSize.Height>220) return false;
            var preview=Environment.GetEnvironmentVariable("CODEXPILOT_TEST_ACCOUNT_PREVIEW");
            if(!String.IsNullOrEmpty(preview)) {
                var img=new RenderTargetBitmap(510,220,96,96,PixelFormats.Pbgra32);
                img.Render(panel);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
                using(var output=File.Open(preview,FileMode.CreateNew,FileAccess.Write)) png.Save(output);
            }
            choices.Close();
            var changed=new RelayPlan{FirstHome=same,SecondHome=plan.SecondHome,
                FirstKey=configured.SecondKey,SecondKey=configured.FirstKey};
            var mismatch=Worker.Run(new Job{Kind="relay",Thread="relay-original",Relay=changed},q=>{throw new Exception("wrong identity");},id=>{},relayUnlocked:true);
            if(!mismatch.Message.Contains("身份已变化")) return false;
            Console.WriteLine("PASS account choices, duplicate rejection, layout and identity change guard");
            plan=configured;
            var job=new Job{Kind="relay",Name="接力测试",Thread="relay-original",Text="测试接力",Relay=plan};
            state.Jobs.Add(job);
            long previous=db.Count(0);
            state.RelayUnlocked=false;PollRelay();
            var blocked=Worker.Run(job,q=>{throw new Exception("locked relay claimed a task");},id=>{throw new Exception("locked relay sent a turn");});
            if(job.Running || job.Started || job.WatchTurn!="" || db.Count(0)!=previous || !blocked.Wait || blocked.Message!=RelayUnlock.Required)
                throw new Exception("locked relay must block dispatch");
            Console.WriteLine("PASS locked existing relay waits without claiming or dispatching");
            state.RelayUnlocked=true;
            PollRelay();
            if(!PumpUntil(()=>!job.Running) || !job.Enabled || job.WatchTurn!="source" ||
                plan.Account!=1 || db.Count(0)!=previous || job.RetryAt<=Json.Now) throw new Exception("initial wait "+job.Status);
            Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_ONE_READY","1");
            foreach(string suffix in new[]{"","active","external","done","stop","error","missing","locked","wrong","copy","race","uncertain"}) {
                var probe=new Job{Kind="relay",Thread=suffix==""?"":"relay-"+suffix,Relay=plan,Text="测试接力"};
                bool attempted=false;
                var answer=Worker.Run(probe,q=>{attempted=true;return true;},id=>{},relayUnlocked:true);
                if(attempted!=(suffix=="uncertain") || answer.Wait!=(suffix=="active" || suffix=="external" || suffix=="locked") ||
                   answer.ReviewRequired!=(suffix=="uncertain" || suffix=="wrong" || suffix=="copy"))
                    throw new Exception("relay "+suffix+" "+answer.Message);
            }
            Console.WriteLine("PASS no new conversation, no replay on manual stop, unrelated failure, stale turn, wrong ID/path or lost response");

            string turn="source";
            for(int cycle=0;cycle<5;cycle++) {
                bool first=cycle%2==0 && cycle!=4;
                Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_ONE_READY",first?"1":null);
                Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_TWO_READY",first?null:"1");
                if(cycle==4) Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_DONE","1");
                job.RetryAt=0;PollRelay();
                if(!PumpUntil(()=>!job.Running) || job.Evidence==null || job.Evidence.Thread!=job.Thread ||
                    job.Evidence.Turn!=turn+"-next" || db.Count(0)!=previous+cycle+1 ||
                    state.Continued[job.Thread]!=turn || job.Relay.Account!=(cycle==4?2:first?2:1)) throw new Exception("cycle "+cycle+" "+job.Status);
                turn=job.Evidence.Turn;
                if(cycle==4) return !job.Enabled && job.Status=="已完成" && job.Evidence.Status=="completed";
                if(!job.Enabled || job.WatchTurn!=turn || job.Relay.Account!=(first?2:1)) return false;
                var saved=db.Load().Jobs.Single(j=>j.Id==job.Id);
                if(saved.Relay.Account!=job.Relay.Account || saved.WatchTurn!=turn) return false;
                state.Jobs[state.Jobs.IndexOf(job)]=saved;job=saved;
                Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_TURN",turn);
                Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_ONE_READY",null);
                Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_TWO_READY",null);
                PollRelay();
                if(!PumpUntil(()=>!job.Running) || !job.Enabled || db.Count(0)!=previous+cycle+1 ||
                    job.RetryAt<=Json.Now) throw new Exception("reset wait "+cycle+" "+job.Status);
                if(job.Relay.FirstWait!=0 || job.Relay.SecondWait!=0) return false;
            }
            return false;
        } finally {
            state.RelayUnlocked=previousAccess;
            foreach(var key in new[]{"ONE_READY","TWO_READY","TURN","PATH","DONE"})
                Environment.SetEnvironmentVariable("CODEXPILOT_TEST_RELAY_"+key,null);
            File.Delete(path);
            foreach(string folder in folders) Directory.Delete(folder);
            Directory.Delete(fixture);
        }
    }
    public bool ActivationChecks() {
        var dispatcher=win.Dispatcher;
        bool restored=false;
        string key=@"Local\CodexPilot.Activate.Test."+Guid.NewGuid().ToString("N");
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,key)) {
            var wait=Desktop.ListenForActivation(signal,dispatcher,()=>restored=dispatcher.CheckAccess());
            try {
                var launch=new System.Diagnostics.ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"activate-test "+key) {
                    UseShellExecute=false,CreateNoWindow=true
                };
                using(var child=System.Diagnostics.Process.Start(launch))
                    return PumpUntil(()=>restored) && child.WaitForExit(2000) && child.ExitCode==0;
            } finally {wait.Unregister(null);}
        }
    }
    public bool TimedStopChecks() {
        var owner=new Job{Kind="resume",Thread="normal-stop-deadline",WatchTurn="source",Name="定时停止测试",
            Text="测试\n内容",StopRule=new StopRule{At=Json.Now+600},Running=true};
        state.Jobs.Add(owner);Execute(owner);
        if(!PumpUntil(()=>owner.Status=="后台执行中")) return false;
        owner.StopRule.At=Json.Now;
        ApplyStopDeadlines();
        if(owner.Enabled || owner.StopRule.Phase!=StopPhase.Waiting ||
            !PumpUntil(()=>!owner.Running && owner.Status=="已停止")) return false;
        var full=new Quota{Allowed=true,Five=100,Week=90};
        if(TryStartStopHello(new Quota{Allowed=true,Five=99},Json.Now)) return false;
        var count=db.Count(0);
        if(!TryStartStopHello(full,Json.Now) || !PumpUntil(()=>stopHelloOwner==null)) return false;
        var saved=db.Load().Jobs.Single(j=>j.Id==owner.Id);
        if(saved.Enabled || saved.StopRule.Phase!=StopPhase.Sent || db.Count(0)!=count+1) return false;
        state.Review=null;
        if(TryStartStopHello(full,Json.Now)) return false;
        var unknown=new Job{Kind="resume",Thread="normal-hello-lost",Name="发送结果未知",StopRule=new StopRule{At=Json.Now}};
        state.Jobs.Add(unknown);ApplyStopDeadlines();
        if(!TryStartStopHello(full,Json.Now) || !PumpUntil(()=>stopHelloOwner==null)) return false;
        return db.Load().Jobs.Single(j=>j.Id==unknown.Id).StopRule.Phase==StopPhase.Review &&
            !TryStartStopHello(full,Json.Now) && db.Count(0)==count+1;
    }
    public bool DiagnosticChecks() {
        var job=new Job{Kind="resume",Thread="normal-inspect",Name="待核验",Text="测试\n内容"};
        var unknown=new Job{Kind="goal",Thread="goal-inspect",Automatic=true,Enabled=false,
            ReviewRequired=true,Status="提交结果待核对"};
        state.Jobs.Add(job);state.Jobs.Add(unknown);TrimAutomatic();
        if(!state.Jobs.Contains(unknown)) return false;
        pulse.Start();
        try {
            last=Json.Now;Header();
            Btn("Diagnostic").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var panel=Element<System.Windows.Controls.DockPanel>("DiagnosticPane");
            if(panel.Visibility!=Visibility.Visible || Btn("Diagnostic").IsEnabled || !PumpUntil(()=>!verifying)) return false;
            string report=Element<System.Windows.Controls.TextBox>("DiagnosticText").Text;
            Btn("CloseDiagnostic").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            return report.Contains("后台续跑条件已核对") && report.Contains("提交结果待核对") &&
                panel.Visibility==Visibility.Collapsed && !job.Started && job.Enabled;
        } finally {pulse.Dispose();}
    }
    public bool ProjectChecks() {
        var picker=new Picker(win,connection,"");
        var rows=Private<System.Windows.Controls.ListBox>(picker,"list");
        var entries=Private<List<Conversation>>(picker,"entries");
        var search=Private<System.Windows.Controls.TextBox>(picker,"search");
        var render=typeof(Picker).GetMethod("Filter",BindingFlags.Instance|BindingFlags.NonPublic);
        entries.AddRange(new[]{
            new Conversation{Id="a",Group="project",Title="目标对话",Detail="最近问答",GroupLabel="项目名称",Preview=""},
            new Conversation{Id="p",Group="@pins",Title="置顶",GroupOrder=-1,Preview=""},
            new Conversation{Id="r",Group="@other",Title="近期对话",Detail="最近问答",GroupOrder=1,Preview=""}
        });
        render.Invoke(picker,null);
        Func<string,System.Windows.Controls.Button> section=group=>rows.Items.Cast<System.Windows.Controls.ListBoxItem>()
            .Select(row=>row.Content as System.Windows.Controls.Button).First(button=>button!=null &&
                System.Windows.Automation.AutomationProperties.GetName(button).Contains(group));
        Func<System.Windows.Controls.Button> projectButton=()=>section("所有项目");
        Func<System.Windows.Controls.Button> recentButton=()=>section("最近对话");
        Func<string,bool> has=id=>rows.Items.Cast<System.Windows.Controls.ListBoxItem>().Any(row=>row.Tag is Conversation && ((Conversation)row.Tag).Id==id);
        rows.SelectedItem=rows.Items.Cast<System.Windows.Controls.ListBoxItem>().First(row=>ReferenceEquals(row.Tag,entries[0]));
        projectButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if(has("a") || !has("p") || !has("r") || picker.Target!="a") return false;
        search.Text="目标";
        if(!has("a") || projectButton().IsEnabled) return false;
        search.Text="";
        if(has("a") || picker.Target!="a") return false;
        projectButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if(!has("a") || picker.Target!="a") return false;
        rows.SelectedItem=rows.Items.Cast<System.Windows.Controls.ListBoxItem>().First(row=>ReferenceEquals(row.Tag,entries[2]));
        recentButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if(has("r") || !has("p") || !has("a") || picker.Target!="r") return false;
        search.Text="近期";
        if(!has("r") || recentButton().IsEnabled) return false;
        search.Text="";
        if(has("r") || picker.Target!="r") return false;
        recentButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        picker.Close();
        return has("r") && picker.Target=="r";
    }
    static bool PumpUntil(Func<bool> condition) {
        var frame=new System.Windows.Threading.DispatcherFrame();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(30)};
        timer.Tick+=(sender,args)=>{if(condition() || clock.Elapsed.TotalSeconds>=10) frame.Continue=false;};
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        timer.Stop();
        return condition();
    }
    public bool StopChecks() {
        var tasks=new[]{"normal-stop","normal-stop-second","normal-stop-third"}.Select(id=>new Job{
            Name=id,Thread=id,Text="测试\n内容"}).ToArray();
        state.Jobs.AddRange(tasks);
        foreach(var job in tasks.Take(2)) {job.Running=true;Execute(job);}
        if(!PumpUntil(()=>tasks.Take(2).All(j=>j.Status=="后台执行中"))) return false;
        Btn("Pause").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if(!state.Paused || !tasks[2].Enabled ||
            !PumpUntil(()=>tasks.Take(2).All(j=>!j.Running && !j.Enabled && j.Status=="已停止"))) return false;
        Btn("Pause").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var last=tasks[2];
        last.Running=true;Execute(last);
        if(state.Paused || !PumpUntil(()=>last.Status=="后台执行中")) return false;
        var rows=Element<System.Windows.Controls.StackPanel>("Rows");
        var row=(System.Windows.Controls.Grid)((System.Windows.Controls.Border)rows.Children[2]).Child;
        var button=row.Children.OfType<System.Windows.Controls.StackPanel>().Single().Children
            .OfType<System.Windows.Controls.Button>().First();
        if(!button.IsEnabled || !Equals(button.Content,"停止")) return false;
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        return PumpUntil(()=>!last.Running && !last.Enabled && last.Status=="已停止") &&
            db.Load().Jobs.Where(j=>tasks.Any(task=>task.Id==j.Id)).All(j=>!j.Enabled && !j.Started);
    }
    public bool WakeLockChecks(List<uint> trace) {
        var box=Element<System.Windows.Controls.CheckBox>("KeepAwake");
        var lead=(System.Windows.Documents.Run)win.FindName("NoticeLead");
        if(box.IsChecked!=true || wakeLock.Active || !lead.Text.Contains("待命") || trace.Count!=0) return false;
        var job=new Job{Kind="resume",Name="防休眠测试",Thread="wake-thread",Text="go",Enabled=true};
        state.Jobs.Add(job);Change();
        if(!wakeLock.Active || !lead.Text.Contains("已生效") || trace.Last()!=(WakeLock.EsContinuous|WakeLock.EsSystemRequired)) return false;
        TogglePause();
        if(wakeLock.Active || !lead.Text.Contains("待命") || trace.Last()!=WakeLock.EsContinuous) return false;
        TogglePause();
        if(!wakeLock.Active || !lead.Text.Contains("已生效")) return false;
        box.IsChecked=false;box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.CheckBox.ClickEvent));
        if(state.KeepAwake || db.Load().KeepAwake || wakeLock.Active || !lead.Text.Contains("请勿关机") || trace.Last()!=WakeLock.EsContinuous) return false;
        box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.CheckBox.ClickEvent));
        if(!state.KeepAwake || !db.Load().KeepAwake || !wakeLock.Active || !lead.Text.Contains("已生效")) return false;
        job.Enabled=false;Change();
        return !wakeLock.Active && lead.Text.Contains("待命") && trace.Last()==WakeLock.EsContinuous;
    }
    public bool PromptContinueChecks() {
        var promote=new Job{Kind="prompt",ContinueOnLimit=true,Name="发送后转续跑",Thread="normal-again",Text="测试\n内容"};
        var finish=new Job{Kind="prompt",ContinueOnLimit=true,Name="发送直接完成",Thread="prompt-done",Text="测试\n内容"};
        state.Jobs.Add(promote);state.Jobs.Add(finish);
        promote.Running=true;Execute(promote);
        if(!PumpUntil(()=>!promote.Running)) return false;
        var saved=db.Load().Jobs.Single(j=>j.Id==promote.Id);
        if(saved.Kind!="resume" || saved.ContinueOnLimit || !saved.Enabled || saved.WatchTurn!="turn-1" ||
            saved.Text!=Continuation.DefaultText || saved.WaitUntil<=Json.Now || saved.Status!="再次中断，等待额度") return false;
        finish.Running=true;Execute(finish);
        if(!PumpUntil(()=>!finish.Running)) return false;
        var done=db.Load().Jobs.Single(j=>j.Id==finish.Id);
        if(done.Kind!="prompt" || done.Enabled || done.Status!="已完成") return false;
        string ncDir=Path.Combine(Path.GetTempPath(),"codexpilot-nc-exec-"+Guid.NewGuid().ToString("N"),"newchat-again");
        Directory.CreateDirectory(ncDir);
        try {
            var nc=new Job{Kind="newchat",ContinueOnLimit=true,Name="新建后转续跑",Cwd=ncDir,Text="测试\n内容"};
            state.Jobs.Add(nc);
            nc.Running=true;Execute(nc);
            if(!PumpUntil(()=>!nc.Running)) return false;
            var promoted=db.Load().Jobs.Single(j=>j.Id==nc.Id);
            return promoted.Kind=="resume" && promoted.Thread=="newchat-again" && !promoted.ContinueOnLimit &&
                promoted.Enabled && promoted.WatchTurn=="turn-1" && promoted.Text==Continuation.DefaultText;
        } finally {Directory.Delete(Path.GetDirectoryName(ncDir),true);}
    }
    public bool SystemErrorContinueChecks() {
        var job=new Job{Kind="prompt",ContinueOnLimit=true,Name="额度恢复测试",Thread="normal-system-limit",Text="测试\n内容"};
        state.Jobs.Clear();state.Jobs.Add(job);
        job.Running=true;Execute(job);
        if(!PumpUntil(()=>!job.Running)) return false;
        var saved=db.Load().Jobs.Single();
        if(saved.Kind!="resume" || !saved.Enabled || saved.WatchTurn!="turn-1" || saved.WaitUntil<=Json.Now ||
            saved.Evidence.Status!="failed" || db.Count(0)!=1) return false;
        const string restored="CODEXPILOT_TEST_SYSTEM_QUOTA_RESTORED",exhausted="CODEXPILOT_TEST_EXHAUSTED";
        try {
            Environment.SetEnvironmentVariable(restored,"1");
            Environment.SetEnvironmentVariable(exhausted,"1");
            Poll(true);
            if(!PumpUntil(()=>!checking) || job.Running || !job.Enabled || job.Status!="已中断，等待额度" || db.Count(0)!=1) return false;
            Environment.SetEnvironmentVariable(exhausted,null);
            Poll(true);
            return PumpUntil(()=>!checking && !job.Running) && !job.Enabled && job.Status=="已完成" &&
                job.Thread=="normal-system-limit" && job.Evidence.Turn=="turn-2" && state.WasSent(job) && db.Count(0)==2;
        } finally {
            Environment.SetEnvironmentVariable(restored,null);
            Environment.SetEnvironmentVariable(exhausted,null);
            connection.Close();
        }
    }
    public bool NewChatEditorChecks() {
        string first=Path.GetTempFileName(),second=Path.GetTempFileName();
        var original=new Job{Kind="newchat",Cwd=Path.GetDirectoryName(first)};
        Editor editor=null;
        try {
            new System.Windows.Interop.WindowInteropHelper(win).EnsureHandle();
            editor=new Editor(win,original,true,connection);
            var projects=Private<System.Windows.Controls.ComboBox>(editor,"projectBox");
            if(!RelayPlan.SamePath(Private<string>(editor,"currentCwd"),original.Cwd) || projects.SelectedIndex<=0) return false;
            projects.SelectedIndex=0;
            if(Private<string>(editor,"currentCwd")!="" || projects.SelectedItem.ToString()!="不使用项目") return false;
            var prompt=Private<System.Windows.Controls.TextBox>(editor,"text");
            var attachments=Private<System.Windows.Controls.Border>(editor,"attachBox");
            var constructor=typeof(DragEventArgs).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
            foreach(var target in new System.Windows.UIElement[]{prompt,attachments}) {
                var data=new DataObject(DataFormats.FileDrop,target==prompt?new[]{first}:new[]{first,second});
                var args=(DragEventArgs)constructor.Invoke(new object[]{data,(DragDropKeyStates)0,DragDropEffects.Copy,target,new Point()});
                args.RoutedEvent=DragDrop.PreviewDragOverEvent;target.RaiseEvent(args);
                if(!args.Handled || args.Effects!=DragDropEffects.Copy) return false;
                args=(DragEventArgs)constructor.Invoke(new object[]{data,(DragDropKeyStates)0,DragDropEffects.Copy,target,new Point()});
                args.RoutedEvent=DragDrop.PreviewDropEvent;target.RaiseEvent(args);
                if(!args.Handled) return false;
            }
            return Private<List<string>>(editor,"attachedFiles").SequenceEqual(new[]{first,second});
        } finally {
            if(editor!=null) Private<Window>(editor,"win").Close();
            File.Delete(first);File.Delete(second);
        }
    }
    public bool WatchTooltipChecks() {
        bool enabled=state.Monitor.Enabled;
        string warning=scanWarning;
        try {
            state.Monitor.Enabled=false;scanWarning="部分对话暂时无法读取";Table();
            var disabled=Btn("Watch").ToolTip as string;
            state.Monitor.Enabled=true;Table();
            var watching=Btn("Watch").ToolTip as string;
            return disabled!=null && disabled.Contains("额度恢复再续跑") && disabled.Contains("手动任务") &&
                watching!=null && watching.StartsWith(disabled) && watching.Contains(scanWarning);
        } finally {state.Monitor.Enabled=enabled;scanWarning=warning;Table();}
    }
    public bool ReleaseUpdateChecks(ReleaseUpdate update) {
        var notice=Btn("ReleaseUpdate");
        if(notice.Visibility!=Visibility.Collapsed) return false;
        ShowAvailableUpdate(update);
        if(notice.Visibility!=Visibility.Visible || (string)notice.Content!="可更新至 "+update.Tag || availableUpdate!=update) return false;
        ShowAvailableUpdate(null);
        return notice.Visibility==Visibility.Collapsed && availableUpdate==null;
    }
    public bool RelayAccessChecks() {
        if(!state.RelayUnlocked) return false;
        var saved=db.Load();
        if(saved.RelayUnlocked || !RelayUnlock.IsUnlocked(saved.RelayUnlockToken)) return false;
        var damaged=Convert.FromBase64String(saved.RelayUnlockToken);
        damaged[damaged.Length-1]^=1;
        saved.RelayUnlockToken=Convert.ToBase64String(damaged);db.Save(saved);
        return !new MainView(db).state.RelayUnlocked;
    }
    public bool RelayUnlockEntryChecks() {
        new System.Windows.Interop.WindowInteropHelper(win).EnsureHandle();
        int requests=0;
        var editor=new Editor(win,new Job{Kind="newchat"},true,connection,owner=>{requests++;return false;});
        try {
            var type=Private<System.Windows.Controls.ComboBox>(editor,"kind");
            int original=type.SelectedIndex;
            var button=Private<Dictionary<string,System.Windows.Controls.Button>>(editor,"pills")["relay"];
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            return requests==1 && type.SelectedIndex==original;
        } finally {Private<Window>(editor,"win").Close();}
    }
    public bool TrendHoverChecks() {
        var graph=Element<System.Windows.Controls.Canvas>("Graph");
        graph.Measure(new Size(800,180));graph.Arrange(new Rect(0,0,800,180));
        long t=new DateTimeOffset(DateTime.Today.AddHours(12)).ToUnixTimeSeconds();
        string expected=Json.Local(t).ToString("yyyy-MM-dd HH:mm:ss")+"\n5 小时剩余  42%\n周剩余  73%";
        var previous=data;
        try {
            data=new List<PointData>{new PointData{T=t,Five=42,Week=73}};
            var plot=TrendPlot(graph);
            foreach(bool weeklyRange in new[]{false,true}) {
                seven=weeklyRange;Chart(false);
                double x=plot.Left+plot.Width*(t-trendFrom)/(trendTo-trendFrom);
                ShowTrendDetails(graph,new Point(x,plot.Top+10));
                if(trendCallout.Visibility!=Visibility.Visible || Math.Abs(trendCursor.X1-x)>.01 ||
                    ((System.Windows.Controls.TextBlock)trendCallout.Child).Text!=expected || !graph.Children.Contains(trendCallout)) return false;
                ShowTrendDetails(graph,new Point(plot.Left,plot.Top+10));
                if(trendCallout.Visibility!=Visibility.Collapsed) return false;
            }
            timeline=true;Chart(false);
            ShowTrendDetails(graph,new Point(plot.Left+10,plot.Top+10));
            return !graph.Children.Contains(trendCallout) && trendCallout.Visibility==Visibility.Collapsed;
        } finally {data=previous;timeline=false;seven=false;Chart(false);}
    }
    static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject {
        if(root is T) yield return (T)root;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
    static T Private<T>(object x,string key) {
        return (T)x.GetType().GetField(key,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(x);
    }
    public void Smoke(string screenshot) {
        win.Opacity=0;win.ShowInTaskbar=false;win.ShowActivated=false;
        var tasks=new[]{"first","second","third"}.Select((id,i)=>new Job{
            Name=id, Thread=id, Text="测试\n内容",Priority=i==2?2:1}).ToArray();
        state.Jobs.AddRange(tasks);
        var timeout=System.Diagnostics.Stopwatch.StartNew();
        var pulse=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(120)};
        bool opened=false,passed=false,pickerPassed=false;
        pulse.Tick+=(s,e)=>{
            if(!opened) {
                opened=true;
                var box=Element<System.Windows.Controls.ComboBox>("Interval");
                if(box.SelectedIndex!=2) throw new Exception("Default selector");
                box.SelectedIndex=4;
                if(db.Load().PollSeconds!=1800) throw new Exception("Preset selection");
                SetInterval(73);FillInterval(box);
                box.SelectedIndex=0;box.SelectedIndex=5;
                if(db.Load().PollSeconds!=73) throw new Exception("Restore custom seconds");
                box.SelectedIndex=2;
                var editor=new Editor(win,null,true,connection);
                var picker=Private<Picker>(editor,"picker");
                var modal=Private<Window>(editor,"win");
                modal.Opacity=0;modal.ShowInTaskbar=false;modal.ShowActivated=false;
                var check=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                check.Tick+=(o,a)=>{
                    if(timeout.Elapsed.TotalSeconds>24) {check.Stop();modal.Close();return;}
                    var rows=Private<System.Windows.Controls.ListBox>(picker,"list");
                    if(rows.Items.Count<3) return;
                    if(rows.SelectedIndex<0) {
                        var type=Private<System.Windows.Controls.ComboBox>(editor,"kind");
                        type.SelectedIndex=2;
                        rows.SelectedItem=rows.Items.Cast<System.Windows.Controls.ListBoxItem>().First(row=>row.Tag is Conversation && ((Conversation)row.Tag).Id.EndsWith("dd"));return;
                    }
                    if(picker.Selected==null || picker.Selected.Detail==null) return;
                    check.Stop();
                    var menu=Private<ModelChoice>(editor,"choice");
                    menu.Models.SelectedIndex=2;
                    if(menu.Efforts.Items.Contains("max") || menu.Effort!="medium") throw new Exception("stale effort");
                    menu.Models.SelectedIndex=1;menu.Efforts.SelectedItem="max";
                    modal.UpdateLayout();
                    if(screenshot!=null) {
                        var el=(FrameworkElement)modal.Content;el.UpdateLayout();
                        var img=new RenderTargetBitmap((int)el.ActualWidth,(int)el.ActualHeight,96,96,PixelFormats.Pbgra32);
                        img.Render(el);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
                        using(var output=File.Create(screenshot)) png.Save(output);
                    }
                    var filter=Private<System.Windows.Controls.TextBox>(picker,"search");
                    filter.Text="样本";
                    pickerPassed=rows.Items.Cast<System.Windows.Controls.ListBoxItem>().Count(z=>z.Tag is Conversation)==1 && picker.Target.EndsWith("dd") && picker.Selected.Detail.Contains("分组统计");
                    filter.Text="实验";
                    pickerPassed=pickerPassed && rows.Items.Cast<System.Windows.Controls.ListBoxItem>().Count(z=>z.Tag is Conversation)==1 && picker.Target=="";
                    rows.SelectedItem=rows.Items.Cast<System.Windows.Controls.ListBoxItem>().First(z=>z.Tag is Conversation);
                    pickerPassed=pickerPassed && picker.Target.EndsWith("cc");
                    pickerPassed=pickerPassed && Private<System.Windows.Controls.TextBox>(editor,"text").Text==Continuation.DefaultText;
                    if(!menu.Valid) throw new Exception("invalid choice");
                    Private<System.Windows.Controls.TextBox>(editor,"text").Text="仅测试保存";
                    Private<System.Windows.Controls.Button>(editor,"ok").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    if(modal.IsVisible) modal.Close();
                };
                modal.ContentRendered+=(sender,args)=>check.Start();
                pulse.Stop();
                var saved=editor.Show();
                pickerPassed=pickerPassed && saved!=null && saved.Kind=="resume" && saved.Thread.EndsWith("cc") && saved.Name=="测试任务" && saved.Text=="仅测试保存" && saved.Model==Server.Astra && saved.Effort=="max";
                bool monitorPassed=false;
                var inspect=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(140)};
                inspect.Tick+=(sender,args)=>{
                    var panel=win.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.Title=="全局监控");
                    if(panel==null) return;
                    var grid=(FrameworkElement)panel.Content;grid.UpdateLayout();
                    var boxes=Visuals<System.Windows.Controls.ListBox>(grid).ToList();
                    if(boxes.Count!=2 || boxes[0].Items.Count==0) {
                        if(timeout.Elapsed.TotalSeconds>23) {inspect.Stop();panel.Close();}
                        return;
                    }
                    inspect.Stop();
                    boxes[0].SelectedItem=boxes[0].Items.Cast<System.Windows.Controls.ListBoxItem>().First(z=>z.Tag is Conversation);
                    var controls=Visuals<System.Windows.Controls.Button>(grid).ToList();
                    var press=new Action<string>(label=>controls.First(b=>label.Equals(b.Content)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)));
                    press("排除左侧对话");
                    monitorPassed=grid.ActualWidth>600 && !state.Monitor.Enabled;
                    monitorPassed=monitorPassed && boxes[1].Items.Count==1;
                    boxes[1].SelectedIndex=0;press("移出排除列表");
                    monitorPassed=monitorPassed && boxes[1].Items.Count==0;grid.UpdateLayout();
                    if(screenshot!=null) {
                        var picture=new RenderTargetBitmap((int)grid.ActualWidth,(int)grid.ActualHeight,96,96,PixelFormats.Pbgra32);
                        picture.Render(grid);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
                        using(var output=File.Create(screenshot+".monitor.png")) encoder.Save(output);
                    }
                    panel.Close();
                };
                EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((ctrl,evt)=>{
                    var panel=(Window)ctrl;
                    if(panel.Title=="全局监控") {panel.Opacity=0;panel.ShowInTaskbar=false;}
                }));
                inspect.Start();MonitorDialog();
                pickerPassed=pickerPassed && monitorPassed;
                pulse.Start();
            }
            if(timeout.Elapsed.TotalSeconds<35 && tasks.Any(j=>j.Enabled)) return;
            pulse.Stop();
            passed=pickerPassed && tasks.All(j=>j.Status=="已完成") && db.Count(0)==3 && !state.Jobs[0].Enabled;
            passed=passed && !wakeLock.Active && keepAwakeItem!=null && keepAwakeItem.Checked;
            TogglePause();win.Close();passed=passed && !win.IsVisible && state.Paused;
            Restore();TogglePause();passed=passed && win.IsVisible && !state.Paused;
            ToggleKeepAwake(false);passed=passed && !state.KeepAwake && !keepAwakeItem.Checked;
            ToggleKeepAwake(true);passed=passed && state.KeepAwake && keepAwakeItem.Checked;
            closing=true;Application.Current.Shutdown();
        };
        pulse.Start();Start();
        if(!passed) throw new Exception("Window smoke failure "+db.Logs());
    }
    public void Preview(string path) {
        var root=(FrameworkElement)win.Content;
        quota=new Quota{Five=74,Week=86,Allowed=true,Reset=Json.Now+9310,Weekly=Json.Now+99000};last=Json.Now;
        state.Jobs.Add(new Job{Name="实验结果复核",Kind="goal",Running=true,Status="执行中",
            StopRule=new StopRule{At=Json.Now+3600}});
        state.Jobs.Add(new Job{Name="文献整理",Ready=true,Priority=2,Status="等待调度"});
        Table();Header();Chart(true);
        for(int i=0;i<1440;i++) data.Add(new PointData{T=new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds()+i*60,Interval=60,Five=100-(i%300)/4,Week=100-i/100});
        foreach(var width in new[]{870,732}) {
            var size=new Size(width,width==870?698:594);
            root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
            Header();Chart(false);root.UpdateLayout();
            var img=new RenderTargetBitmap(width,(int)size.Height,96,96,PixelFormats.Pbgra32);
            img.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
            using(var output=File.Create(path+width+".png")) png.Save(output);
            timeline=true;Chart(false);root.UpdateLayout();
            var time=new RenderTargetBitmap(width,(int)size.Height,96,96,PixelFormats.Pbgra32);
            time.Render(root);var export=new PngBitmapEncoder();export.Frames.Add(BitmapFrame.Create(time));
            using(var output=File.Create(path+"time"+width+".png")) export.Save(output);
            timeline=false;Chart(true);
        }
    }
}
}
