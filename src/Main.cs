using System;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Reflection;
using System.Threading;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Forms=System.Windows.Forms;

[assembly: AssemblyTitle("CodexPilot")]
[assembly: AssemblyVersion("1.4.5.0")]
namespace CodexPilot {
internal partial class MainView {
    readonly Store db;
    readonly State state;
    readonly Window win;
    readonly Pulse pulse=new Pulse();
    readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
    Forms.NotifyIcon tray;
    Forms.ToolStripMenuItem pauseItem;
    bool seven,timeline;
    List<PointData> data=new List<PointData>();
    T Element<T>(string name) where T:FrameworkElement {return (T)win.FindName(name);}
    Button Btn(string name) {return Element<Button>(name);}
    TextBlock Txt(string name) {return Element<TextBlock>(name);}
    public static SolidColorBrush Brush(string color) {
        var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));b.Freeze();return b;
    }
    public MainView(Store store,string cacheDir=null) {
        connection=new ReadConnection(cacheDir);
        db=store;state=db.Load();state.Recover();db.Save(state);
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            win=(Window)XamlReader.Load(stream);
        win.MinHeight=Math.Min(win.MinHeight,SystemParameters.WorkArea.Height);
        win.Height=Math.Min(win.Height,SystemParameters.WorkArea.Height);
        win.MinWidth=Math.Min(win.MinWidth,SystemParameters.WorkArea.Width);
        win.Width=Math.Min(win.Width,SystemParameters.WorkArea.Width);
        var scroll=Element<ScrollViewer>("TaskScroll");
        scroll.ScrollChanged+=(s,e)=>Element<Grid>("TableHeader").Margin=
            new Thickness(29,0,29+(scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible?SystemParameters.VerticalScrollBarWidth:0),0);
        InitInterval();
        Btn("Pause").Click+=(s,e)=>TogglePause();
        Btn("Add").Click+=(s,e)=>Edit(null);
        Btn("Watch").Click+=(s,e)=>MonitorDialog();
        Btn("Refresh").Click+=(s,e)=>{Schedule();Poll();};
        Btn("Today").Click+=(s,e)=>{timeline=false;seven=false;Chart(true);};
        Btn("Seven").Click+=(s,e)=>{timeline=false;seven=true;Chart(true);};
        Btn("Timeline").Click+=(s,e)=>{timeline=true;seven=false;Chart(true);};
        Btn("Logs").Click+=(s,e)=>ShowLogs();
        Btn("Diagnostic").Click+=(s,e)=>CheckContinuation();
        Btn("CloseDiagnostic").Click+=(s,e)=>CloseDiagnostics();
        Element<Canvas>("Graph").SizeChanged+=(s,e)=>Chart(false);
        win.SizeChanged+=(s,e)=>Header();
        Table();Header();Chart(true);
    }
    public void Start(EventWaitHandle activation=null) {
        pulse.Start();
        var icon=System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        win.Icon=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开 CodexPilot",null,(s,e)=>Restore());
        pauseItem=new Forms.ToolStripMenuItem("暂停调度",null,(s,e)=>TogglePause());
        menu.Items.Add(pauseItem);menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出",null,(s,e)=>Exit());
        tray=new Forms.NotifyIcon {Icon=icon,Text="CodexPilot",ContextMenuStrip=menu,Visible=true};
        tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left) Restore();};
        win.Closing+=(s,e)=>{ if(!closing) {e.Cancel=true;win.Hide();} };
        timer.Tick+=(s,e)=>{ ApplyStopDeadlines();Header(); if(Json.Now>=next) Poll(); if(timeline && timelineMinute!=Json.Now/60) Chart(true); };
        win.Loaded+=(s,e)=>{Header();timer.Start(); Poll();};
        var listener=activation==null?null:Desktop.ListenForActivation(activation,win.Dispatcher,()=>{
            if(!closing) Restore();
        });
        try {Application.Current.Run(win);}
        finally {
            if(listener!=null) listener.Unregister(null);
            timer.Stop();pulse.Dispose();tray.Visible=false;tray.Dispose();menu.Dispose();icon.Dispose();connection.Close();
        }
    }
    void Restore() {win.Show();if(win.WindowState==WindowState.Minimized) win.WindowState=WindowState.Normal;win.Activate();}
    void Exit() {
        Restore();
        string note=stopHelloOwner!=null || state.Jobs.Any(j=>j.Running)?"有任务正在执行，退出可能中断任务。":"退出后将停止额度监控与自动任务。";
        if(MessageBox.Show(win,note+"\n确定退出 CodexPilot 吗？","退出",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        closing=true;CloseDiagnostics();
        if(stopHelloCancellation!=null) stopHelloCancellation.Cancel();
        timer.Stop();db.Save(state);Application.Current.Shutdown();
    }
    void ShowLogs() {
        var t=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,FontFamily=win.FontFamily,FontSize=14,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(18),BorderThickness=new Thickness(0),Text=db.Logs()};
        if(t.Text.Length==0)t.Text="暂无运行记录";
        new Window {Owner=win,Title="运行日志 · 最近 250 条",Width=655,Height=450,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=t}.ShowDialog();
    }
    static string Percent(int n) {return n<0?"—":n+"%";}
    void Header() {
        pulse.Tick(last,next,problem!="",state.Paused,checking);
        string p=state.Paused?"恢复调度":"暂停调度";
        Btn("Pause").Content=p;
        bool stopping=state.Paused && (stopHelloOwner!=null || state.Jobs.Any(j=>j.Running));
        Btn("Pause").IsEnabled=!stopping;
        Btn("Pause").ToolTip=state.Paused?"恢复调度等待中的任务":"暂停新调度并停止 CodexPilot 的后台任务";
        if(pauseItem!=null) {pauseItem.Text=p;pauseItem.Enabled=!stopping;}
        string title=state.Paused?"调度已暂停":problem!=""?"连接异常":quota==null?"正在连接":quota.Allowed?"已连接":quota.Reason;
        Txt("Connection").Text=title;
        Element<Ellipse>("Dot").Fill=Brush(problem!=""?"#BD4937":state.Paused || quota==null || !quota.Allowed?"#C58714":"#16846A");
        Btn("Refresh").IsEnabled=!checking;
        int five=quota==null?-1:quota.Five,week=quota==null?-1:quota.Week;
        Txt("Five").Text=Percent(five);Txt("Week").Text=Percent(week);
        Element<Border>("Bar5").Width=Element<Grid>("Track5").ActualWidth*Math.Max(0,five)/100;
        Element<Border>("BarW").Width=Element<Grid>("TrackW").ActualWidth*Math.Max(0,week)/100;
        long left=quota==null?0:quota.Reset-Json.Now;
        Txt("Remaining").Text=left>0?TimeSpan.FromSeconds(left).ToString(@"hh\:mm\:ss"):"—";
        Txt("Weekly").Text=quota!=null && quota.Weekly>0?"周额度 "+Json.Local(quota.Weekly).ToString("MM/dd HH:mm")+" 重置":"周重置时间待获取";
        string footer=problem!=""?problem+" · 将自动重试":last==0?"正在读取 Codex 额度…":"上次检测  "+Json.Local(last).ToString("HH:mm:ss")+
            (state.Paused?"    已暂停新任务":checking?"    检测中…":next>0?"    下次  "+Json.Local(next).ToString(next>Json.Now+86400?"MM/dd HH:mm:ss":"HH:mm:ss"):"");
        Txt("Footer").Text=footer;Txt("Footer").ToolTip=footer;
        if(tray!=null) tray.Text="CodexPilot · "+title+" · 5h "+Percent(five);
    }
    void Table() {
        var rows=Element<StackPanel>("Rows");rows.Children.Clear();
        Btn("Watch").Content=state.Monitor.Enabled?"全局监控 · 开":"全局监控 · 关";
        Btn("Watch").Foreground=Brush(state.Monitor.Enabled?"#107B62":"#506479");
        Btn("Watch").ToolTip=state.Monitor.Enabled && scanWarning!=""?scanWarning:"设置自动续跑、默认优先级和排除对话";
        Txt("JobCount").Text=state.Jobs.Count+" 项";
        foreach(var item in state.Jobs.OrderBy(j=>j.Rank)) {
            var j=item;
            var row=new Grid{Height=44};
            foreach(var col in Element<Grid>("TableHeader").ColumnDefinitions) row.ColumnDefinitions.Add(new ColumnDefinition{Width=col.Width});
            Cell(row,0,j.Name,"#1D2F42").FontWeight=FontWeights.Medium;
            Cell(row,1,j.Automatic?"全局 · "+(j.Kind=="goal"?"Goal":"普通对话"):j.Label,"#506479"); Cell(row,2,j.Hello?"最低":"P"+j.Priority,"#506479");
            var status=state.Paused && j.Enabled && !j.Running?"已暂停":j.Status;
            var color=j.Running?"#107B62":j.Enabled?"#446989":status.Contains("完成")?"#107B62":
                (status=="未启用" || status=="已停用")?"#778493":"#A65328";
            if(j.Hello && j.Enabled && !j.Running && !state.Paused) {
                if(state.Review!=null && state.Review.Id==j.Id) status="正在核验";
                else if(j.HelloResult!="" && (Json.Now-state.LastHello<300 || j.Status.Contains("已触发") || j.HelloResult.Contains("未确认"))) status=j.HelloResult;
            }
            var rule=j.StopRule;
            if(rule!=null && rule.Phase!=StopPhase.Scheduled && !j.Running) {
                status=rule.Detail;
                if(rule.Phase==StopPhase.Sent) color="#107B62";
            }
            var stateCell=Cell(row,3,status,status.Contains("未确认")?"#A65328":color);
            if(j.Hello && j.HelloResult!="") stateCell.ToolTip=j.Status+" · 上次核验 "+j.HelloResult;
            if(status=="后台执行中") stateCell.ToolTip="CodexPilot 正在后台占用此对话，可在此处停止。";
            if(rule!=null) stateCell.ToolTip=status+"\n定时停止  "+Json.Local(rule.At).ToString("yyyy-MM-dd HH:mm")+
                (rule.Detail=="" || status==rule.Detail?"":"\n"+rule.Detail);
            var actions=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            Grid.SetColumn(actions,4);row.Children.Add(actions);
            if(j.Automatic) ActionButton(actions,j.Running?"停止并排除":"排除对话",()=>Exclude(j),j.Status!="正在停止");
            else {
                bool canEnable=rule==null || (rule.Phase==StopPhase.Scheduled && rule.At>Json.Now);
                var toggle=ActionButton(actions,j.Running?"停止":j.Enabled?"停用":"启用",()=>Toggle(j),
                    j.Status!="正在停止" && (j.Running || j.Enabled || canEnable));
                if(!canEnable && !j.Enabled && !j.Running) {
                    toggle.ToolTip="移除定时规则后可以重新启用";
                    ToolTipService.SetShowOnDisabled(toggle,true);
                }
                ActionButton(actions,"编辑",()=>Edit(j),!j.Running && stopHelloOwner!=j);
                ActionButton(actions,"删除",()=>Remove(j),!j.Running && stopHelloOwner!=j).Foreground=Brush("#647587");
            }
            if(j.CanScheduleStop) {
                var stopButton=ActionButton(actions,rule!=null && rule.Phase==StopPhase.Scheduled?"已设定时":"定时停止",
                    ()=>EditStopRule(j),stopHelloOwner!=j);
                stopButton.ToolTip=rule==null?"设置停止时间，满额后发送一次 Hello":"查看或修改定时停止规则";
                System.Windows.Automation.AutomationProperties.SetName(stopButton,"定时停止");
            }
            rows.Children.Add(new Border{BorderThickness=new Thickness(0,0,0,1),BorderBrush=Brush("#EFF2F5"),Child=row});
        }
        if(state.Jobs.Count==0) rows.Children.Add(new TextBlock{Text="还没有任务，点击「添加任务」开始。",Foreground=Brush("#647587"),Margin=new Thickness(0,15,0,0)});
    }
    TextBlock Cell(Grid row,int col,string text,string color) {
        var el=new TextBlock{Text=text,ToolTip=text,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(0,0,7,0),Foreground=Brush(color)};
        Grid.SetColumn(el,col);row.Children.Add(el);return el;
    }
    Button ActionButton(Panel panel,string caption,Action action,bool enabled) {
        var b=new Button{Content=caption,Padding=new Thickness(8,5,8,5),IsEnabled=enabled};
        b.Click+=(s,e)=>action();panel.Children.Add(b);return b;
    }
    void Caption(Canvas c,string text,double x,double y,bool centered=false) {
        var t=new TextBlock{Text=text,FontSize=12,Foreground=Brush("#647587")};
        t.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        Canvas.SetLeft(t,Math.Max(0,Math.Min(c.ActualWidth-t.DesiredSize.Width,x-(centered?t.DesiredSize.Width/2:0))));
        Canvas.SetTop(t,y);c.Children.Add(t);
    }
    void Chart(bool reload) {
        var c=Element<Canvas>("Graph");c.Children.Clear();
        Txt("ChartTitle").Text=timeline?"今日额度窗口":"额度趋势";
        Element<StackPanel>("Legend").Visibility=timeline?Visibility.Collapsed:Visibility.Visible;
        Btn("Timeline").Foreground=Brush(timeline?"#175DC7":"#647587");
        Btn("Timeline").FontWeight=timeline?FontWeights.SemiBold:FontWeights.Normal;
        if(timeline) {
            foreach(string tab in new[]{"Today","Seven"}) {Btn(tab).Foreground=Brush("#647587");Btn(tab).FontWeight=FontWeights.Normal;}
            DrawWindows(c,reload);return;
        }
        var first=DateTime.Today.AddDays(seven?-6:0);
        long from=new DateTimeOffset(first).ToUnixTimeSeconds(), to=new DateTimeOffset(DateTime.Today.AddDays(1)).ToUnixTimeSeconds();
        if(reload) {
            data=db.Read(from);
            var span=TimeSpan.FromSeconds(PointData.FullTime(data));
            Txt("Stats").Text="观测到的满额时长  "+(int)span.TotalHours+" 小时 "+span.Minutes+" 分钟        自动执行  "+db.Count(from)+" 次";
            Btn("Seven").Foreground=Brush(seven?"#175DC7":"#647587"); Btn("Today").Foreground=Brush(seven?"#647587":"#175DC7");
            Btn("Seven").FontWeight=seven?FontWeights.SemiBold:FontWeights.Normal;Btn("Today").FontWeight=seven?FontWeights.Normal:FontWeights.SemiBold;
        }
        double w=c.ActualWidth-64,h=c.ActualHeight-34;
        if(w<=1 || h<=1) return;
        for(int i=0;i<3;i++) {
            double y=9+i*h/2;
            c.Children.Add(new Line{X1=43,X2=w+43,Y1=y,Y2=y,Stroke=Brush("#E4EAF0"),SnapsToDevicePixels=true});
            Caption(c,(100-50*i)+"%",0,y-9);
        }
        for(int i=0;i<(seven?7:5);i++)
            Caption(c,seven?first.AddDays(i).ToString("MM/dd"):(i*6).ToString("00")+":00",43+w*(seven?(i+0.5)/7:i/4.0),h+16,true);
        if(data.Count==0) {Caption(c,"连接后开始记录额度变化",w/2+43,h/2-2,true);return;}
        foreach(bool weekly in new[]{true,false}) {
            var color=Brush(weekly?"#198779":"#2469D5");
            var geo=new StreamGeometry();long prev=0;Point point=new Point();
            using(var path=geo.Open()) {
                foreach(var sample in data) {
                    var val=weekly?sample.Week:sample.Five;
                    if(val<0) {prev=0;continue;}
                    point=new Point(43+w*(sample.T-from)/(to-from),9+h*(100-val)/100);
                    if(!sample.Follows(prev)) {path.BeginFigure(point,false,false);path.LineTo(new Point(point.X+1,point.Y),true,false);}
                    else path.LineTo(point,true,false);
                    prev=sample.T;
                }
            }
            geo.Freeze();c.Children.Add(new System.Windows.Shapes.Path{Data=geo,Stroke=color,StrokeThickness=1.8});
            if(prev>0) {
                var dot=new Ellipse{Fill=color,Width=6,Height=6};Canvas.SetLeft(dot,point.X-3);Canvas.SetTop(dot,point.Y-3);c.Children.Add(dot);
            }
        }
    }
}
internal static class Program {
    [STAThread] public static void Main(string[] args) {
        if(args.Length>0 && args[0]=="--check") {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(true)){AutoFlush=true});
            CheckApp.RunDefault(false);return;
        }
        if(args.Length>0 && args[0]=="--shortcut-only") {Environment.ExitCode=Desktop.InstallShortcut()?0:1;return;}
        bool first;
        using(var activation=new EventWaitHandle(false,EventResetMode.AutoReset,Desktop.ActivationEvent))
        using(var mutex=new Mutex(true,@"Local\CodexPilot.Desktop.v1",out first)) {
            if(!first) {Desktop.RequestActivation(activation);return;}
            try {
                var app=new Application();
                var path=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexPilot");
                Directory.CreateDirectory(path);
                using(var store=new Store(System.IO.Path.Combine(path,"pilot.db"))) {
                    if(!Desktop.InstallShortcut()) store.Log("未创建桌面快捷方式，请检查桌面权限或同名文件。");
                    new MainView(store,path).Start(activation);
                }
                GC.KeepAlive(app);
            } catch(Exception e) {MessageBox.Show(e.GetBaseException().Message,"CodexPilot",MessageBoxButton.OK,MessageBoxImage.Error);}
        }
    }
}
}
