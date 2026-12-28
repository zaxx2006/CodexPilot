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
    static void Expect(bool ok,string name) {
        if(!ok) throw new Exception("FAILED: "+name);
        Console.WriteLine("PASS "+name); n++;
    }
    static Map Parse(string s){return (Map)Json.Codec().DeserializeObject(s);}
    static object Limits(int used=0) {
        return new {ordinaryUsageAllowed=true,rateLimits=new{limitId="codex",
            primary=new {usedPercent=used,windowDurationMins=300,resetsAt=Json.Now+3600},
            secondary=new {usedPercent=10,windowDurationMins=10080,resetsAt=Json.Now+86400}}};
    }
    static void Reply(object o) {Console.WriteLine(Json.Codec().Serialize(o));Console.Out.Flush();}
    // This child only exchanges JSON over pipes with the test client.
    static void Fake() {
        Console.SetIn(new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false),false));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)));
        string line; bool resumed=false,attached=false,loseHelloResponse=false;
        string activeTurn="",goalStatus="usageLimited";
        while((line=Console.ReadLine())!=null) {
            if(line=="" || line=="\uFEFF") continue;
            var m=Parse(line);var p=m.Obj("params");int id=m.Num("id");var method=m.Str("method");
            if(method=="initialized") continue;
            object result=new {};
            var tid=p.Str("threadId");
            switch(method) {
                case "initialize":Console.WriteLine("Mock App Server starting");Console.Out.Flush();break;
                case "account/read":result=new{userId="simulated",account=new{type="chatgpt",workspaceName="demo"}};break;
                case "model/list":result=new{data=new[]{
                    new{model=Server.Astra,displayName="GPT-6.3 Astra",defaultReasoningEffort="high",supportedReasoningEfforts=new[]{new{reasoningEffort="high"},new{reasoningEffort="max"}}},
                    new{model="test-model",displayName="Test",defaultReasoningEffort="medium",supportedReasoningEfforts=new[]{new{reasoningEffort="medium"}}}}};break;
                case "account/rateLimits/read": result=Limits(Environment.GetEnvironmentVariable("CODEXPILOT_TEST_EXHAUSTED")=="1"?100:0);break;
                case "thread/list":result=new {data=new[]{
                    new{id="01234567-1122-3344-5566-778899aabbcc",name="测试任务",preview="整理实验曲线",cwd=@"C:\Demo\report",updatedAt=Json.Now},
                    new{id="01234567-1122-3344-5566-778899aabbdd",name="回归分析",preview="分析样本数据与拟合误差",cwd=@"C:\Demo\data",updatedAt=Json.Now-600}}};break;
                case "thread/goal/get":
                    if(tid.EndsWith("cc")) result=new{goal=new{status="active",createdAt=23}};
                    else if(tid=="goal-stop") result=new{goal=new{status=goalStatus,createdAt=23}};
                    else if(!tid.StartsWith("normal") && !tid.EndsWith("dd")) result=new{goal=new{status=resumed?"complete":"usageLimited",createdAt=23}};break;
                case "thread/read":
                    if(tid=="normal-hello-lost") loseHelloResponse=true;
                    result=new {thread=new {id=tid,model=Server.Astra,status=new{type=activeTurn==""?"idle":"active"}}};break;
                case "thread/turns/list":
                    if(p.Str("itemsView")=="notLoaded") {result=new {data=new[]{new{id="open",status="inProgress"}}};break;}
                    if(tid=="normal-external-live") {result=new {data=new[]{new{id="open",status="inProgress"}}};break;}
                    if(tid=="goal-stop" && activeTurn!="") {result=new {data=new[]{new{id=activeTurn,status="inProgress"}}};break;}
                    if(tid.StartsWith("normal")) {
                        result=new{data=new[]{new{id=tid=="normal-race" && attached?"changed":"source",status="failed",error=new{codexErrorInfo="usageLimitExceeded"}}}};break;
                    }
                    result=new {data=new[]{new{status="completed",items=new object[]{
                    new{type="userMessage",content=new[]{new{type="text",text="请按组统计误差。"}}},
                    new{type="agentMessage",text="已完成分组统计，并导出报表。"}}}}};break;
                case "thread/resume":
                    if(tid=="normal-retry") return;
                    if(tid=="normal-busy") {
                        Reply(new{id=id,error=new{message="thread already has an active writer"}});
                        continue;
                    }
                    attached=true;result=new {thread=new{id=tid}};break;
                case "thread/start":
                    if(p.Str("sandbox")!="read-only" || p.Str("ephemeral")!="False") throw new Exception();
                    result=new {thread=new{id="new-thread"}};break;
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
                    if(tid=="normal-send-lost") return;
                    if(tid=="new-thread" && loseHelloResponse) return;
                    if(tid=="normal-max" && (p.Str("model")!=Server.Astra || p.Str("effort")!="max")) throw new Exception("wrong request");
                    if(p.Rows("input").Single().Str("text")!=(tid=="new-thread"?"hello":"测试\n内容")) throw new Exception();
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
                Reply(new{method="turn/started",@params=new{threadId=tid,turn=new{id="turn-1"}}});
                if(activeTurn!="") continue;
                if(tid=="approval") Reply(new{id=77,method="item/commandExecution/requestApproval",@params=new{threadId=tid}});
                else if(tid=="normal-again") Reply(new{method="turn/completed",@params=new{threadId=tid,turn=new{id="turn-1",status="failed",error=new{codexErrorInfo="usageLimitExceeded"}}}});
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
        var rows=new[]{new Conversation{Id="x",Updated=19,Created=1},new Conversation{Id="y",Updated=10,Created=9},
            new Conversation{Id="z",Updated=1,Created=3},new Conversation{Id="w",ProjectId="native",Updated=6,Created=2},
            new Conversation{Id="r",Directory=@"D:\B\data",Updated=11,Created=5},new Conversation{Id="s",Updated=50,Created=8}};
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
    static void Integration() {
        Environment.SetEnvironmentVariable("CODEXPILOT_CLI",Assembly.GetExecutingAssembly().Location);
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
            Expect(!Object.ReferenceEquals(hit,lib.Load(server,"",true,false)),"manual refresh bypasses cache");
            foreach(string f in Directory.GetFiles(path,"*.cache")) File.Delete(f);
            Directory.Delete(path);
            var page=Conversation.ReadPage(server,"");
            Expect(page.Rows.First().Title=="测试任务","read local conversations");
            Expect(page.Rows[1].Matches("样本") && page.Rows[0].Matches("REPORT"),"search preview and project");
            Expect(page.Rows[0].ReadDetail(server).Contains("分组统计"),"last reply");
            var discovery=new Discovery();
            discovery.Scan(server,new WatchOptions{Enabled=true,Since=Json.Now},new HashSet<string>(),0);
            Expect(discovery.Jobs.Count==2 && discovery.Jobs[0].Kind=="goal" && discovery.Jobs[1].Kind=="resume","scan active threads without sending");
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
            string waiting=CheckApp.Report(reportState,"",CancellationToken.None);
            Expect(waiting.Contains("后台续跑条件已核对") && waiting.Contains("[等待额度] 接管检查通过"),
                "exhausted quota can pass handoff checks and still waits for reset");
        } finally {Environment.SetEnvironmentVariable("CODEXPILOT_TEST_EXHAUSTED",null);}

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
    [STAThread] public static int Main(string[] args) {
        if(args.Length>0 && args[0]=="app-server") {Fake();return 0;}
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
                    Expect(ui.ProjectChecks(),"one-click project collapse preserves selected target, search and pinned rows");
                    Expect(ui.DiagnosticChecks(),"main window shows live diagnostics and retains uncertain automatic Goal");
                    Expect(ui.TimedStopChecks(),"timed stop interrupts its task, waits for full quota, sends once and guards lost replies");
                }
            } finally {SynchronizationContext.SetSynchronizationContext(previous);}
        }
        Console.WriteLine(n+" checks passed");return 0;
    }
}
internal partial class MainView {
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
            new Conversation{Id="r",Group="@other",Title="最近",GroupOrder=1,Preview=""}
        });
        render.Invoke(picker,null);
        Func<System.Windows.Controls.Button> projectButton=()=>rows.Items.Cast<System.Windows.Controls.ListBoxItem>()
            .Select(row=>row.Content as System.Windows.Controls.Button).First(button=>button!=null && button.Content is System.Windows.Controls.StackPanel);
        Func<string,bool> has=id=>rows.Items.Cast<System.Windows.Controls.ListBoxItem>().Any(row=>row.Tag is Conversation && ((Conversation)row.Tag).Id==id);
        rows.SelectedItem=rows.Items.Cast<System.Windows.Controls.ListBoxItem>().First(row=>ReferenceEquals(row.Tag,entries[0]));
        projectButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if(has("a") || !has("p") || !has("r") || picker.Target!="a") return false;
        search.Text="目标";
        if(!has("a") || projectButton().IsEnabled) return false;
        search.Text="";
        if(has("a") || picker.Target!="a") return false;
        projectButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        picker.Close();
        return has("a") && picker.Target=="a";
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
            TogglePause();win.Close();passed=passed && !win.IsVisible && state.Paused;
            Restore();TogglePause();passed=passed && win.IsVisible && !state.Paused;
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
