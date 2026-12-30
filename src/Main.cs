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
[assembly: AssemblyVersion("1.4.17.0")]
namespace CodexPilot {
internal partial class MainView {
    readonly Store db;
    readonly State state;
    readonly Window win;
    readonly Pulse pulse=new Pulse();
    readonly WakeLock wakeLock;
    readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
    Forms.NotifyIcon tray;
    Forms.ToolStripMenuItem pauseItem,keepAwakeItem;
    bool seven,timeline,bindingKeepAwake,wakeLockWarned;
    List<PointData> data=new List<PointData>();
    long trendFrom,trendTo;
    readonly Line trendCursor=new Line{Stroke=Brush("#94A3B8"),StrokeThickness=1,IsHitTestVisible=false};
    readonly Border trendCallout=new Border{Background=Brushes.White,BorderBrush=Brush("#CBD5E1"),BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(6),Padding=new Thickness(9,6,9,6),IsHitTestVisible=false,
        Child=new TextBlock{FontSize=12,Foreground=Brush("#1F2937"),LineHeight=17}};
    T Element<T>(string name) where T:FrameworkElement {return (T)win.FindName(name);}
    Button Btn(string name) {return Element<Button>(name);}
    TextBlock Txt(string name) {return Element<TextBlock>(name);}
    public static SolidColorBrush Brush(string color) {
        var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));b.Freeze();return b;
    }
    public static void ApplyTheme(Window dialog,Window owner) {
        if(owner!=null && owner.Resources!=null) dialog.Resources.MergedDictionaries.Add(owner.Resources);
        dialog.FontFamily=owner.FontFamily;
        dialog.FontSize=owner.FontSize;
        dialog.Foreground=owner.Foreground;
        dialog.Background=Brush("#F5F6F8");
        dialog.UseLayoutRounding=true;
        TextOptions.SetTextFormattingMode(dialog,TextFormattingMode.Display);
    }
    public MainView(Store store,string cacheDir=null,WakeLock wake=null) {
        wakeLock=wake??new WakeLock();
        connection=new ReadConnection(cacheDir);
        db=store;state=db.Load();state.Recover();
        state.RelayUnlocked=RelayUnlock.IsUnlocked(state.RelayUnlockToken);
        db.Save(state);
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            win=(Window)XamlReader.Load(stream);
        win.MinHeight=Math.Min(win.MinHeight,SystemParameters.WorkArea.Height);
        win.Height=Math.Min(win.Height,SystemParameters.WorkArea.Height);
        win.MinWidth=Math.Min(win.MinWidth,SystemParameters.WorkArea.Width);
        win.Width=Math.Min(win.Width,SystemParameters.WorkArea.Width);
        var scroll=Element<ScrollViewer>("TaskScroll");
        scroll.ScrollChanged+=(s,e)=>Element<Grid>("TableHeader").Margin=
            new Thickness(16,0,16+(scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible?10:0),6);
        InitInterval();
        var keepAwakeBox=Element<CheckBox>("KeepAwake");
        keepAwakeBox.Click+=(s,e)=>{if(!bindingKeepAwake) ToggleKeepAwake(keepAwakeBox.IsChecked==true);};
        Btn("Pause").Click+=(s,e)=>TogglePause();
        Btn("Add").Click+=(s,e)=>Edit(null);
        Btn("Watch").Click+=(s,e)=>MonitorDialog();
        Btn("ReleaseUpdate").Click+=(s,e)=>OpenUpdateRelease();
        Btn("Refresh").Click+=(s,e)=>{
            foreach(var job in state.Jobs.Where(j=>j.Kind=="relay" && !j.Running)) job.RetryAt=0;
            PollRelay();Schedule();Poll(refreshLogin:true);
        };
        Btn("Today").Click+=(s,e)=>{timeline=false;seven=false;Chart(true);};
        Btn("Seven").Click+=(s,e)=>{timeline=false;seven=true;Chart(true);};
        Btn("Timeline").Click+=(s,e)=>{timeline=true;seven=false;Chart(true);};
        Btn("Logs").Click+=(s,e)=>ShowLogs();
        Btn("Diagnostic").Click+=(s,e)=>CheckContinuation();
        Btn("CloseDiagnostic").Click+=(s,e)=>CloseDiagnostics();
        var graph=Element<Canvas>("Graph");
        graph.SizeChanged+=(s,e)=>Chart(false);
        graph.MouseMove+=(s,e)=>ShowTrendDetails(graph,e.GetPosition(graph));
        graph.MouseLeave+=(s,e)=>HideTrendDetails();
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
        keepAwakeItem=new Forms.ToolStripMenuItem("防自动休眠",null,(s,e)=>ToggleKeepAwake(!state.KeepAwake));
        menu.Items.Add(pauseItem);menu.Items.Add(keepAwakeItem);menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出",null,(s,e)=>Exit());
        tray=new Forms.NotifyIcon {Icon=icon,Text="CodexPilot",ContextMenuStrip=menu,Visible=true};
        tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left) Restore();};
        tray.BalloonTipClicked+=(s,e)=>OpenUpdateRelease();
        win.Closing+=(s,e)=>{ if(!closing) {e.Cancel=true;win.Hide();} };
        timer.Tick+=(s,e)=>{ ApplyStopDeadlines();PollRelay();PollIfDue();Header();CheckForUpdate(); if(timeline && timelineMinute!=Json.Now/60) Chart(true); };
        win.Loaded+=(s,e)=>{Header();timer.Start();Poll();CheckForUpdate();};
        var listener=activation==null?null:Desktop.ListenForActivation(activation,win.Dispatcher,()=>{
            if(!closing) Restore();
        });
        try {Application.Current.Run(win);}
        finally {
            if(listener!=null) listener.Unregister(null);
            timer.Stop();wakeLock.Dispose();pulse.Dispose();tray.Visible=false;tray.Dispose();menu.Dispose();icon.Dispose();connection.Close();
        }
    }
    bool NeedsWakeLock() {
        return !closing && state.KeepAwake && (stopHelloOwner!=null || state.HasActiveWork);
    }
    void SyncWakeLock() {
        bool needed=NeedsWakeLock();
        wakeLock.Update(needed);
        if(needed && wakeLock.Failed && !wakeLockWarned) {
            wakeLockWarned=true;
            db.Log("防自动休眠 · 系统未能阻止休眠，请检查电源设置");
        } else if(!needed || wakeLock.Active) {
            wakeLockWarned=false;
        }
        bindingKeepAwake=true;
        Element<CheckBox>("KeepAwake").IsChecked=state.KeepAwake;
        bindingKeepAwake=false;
        if(keepAwakeItem!=null) keepAwakeItem.Checked=state.KeepAwake;
        var bar=Element<Border>("NoticeBar");
        var icon=Element<System.Windows.Shapes.Path>("NoticeIcon");
        var text=Element<TextBlock>("NoticeText");
        var lead=(System.Windows.Documents.Run)win.FindName("NoticeLead");
        var body=(System.Windows.Documents.Run)win.FindName("NoticeBody");
        if(wakeLock.Active) {
            bar.Background=Brush("#ECFDF5");bar.BorderBrush=Brush("#D1FAE5");icon.Stroke=Brush("#059669");text.Foreground=Brush("#065F46");
            lead.Text="防自动休眠已生效。";
            body.Text="允许息屏；请勿关机、手动睡眠或合盖，关闭窗口后程序在系统托盘继续运行。";
        } else if(state.KeepAwake && !wakeLock.Failed) {
            bar.Background=Brush("#F8FAFC");bar.BorderBrush=Brush("#E2E8F0");icon.Stroke=Brush("#64748B");text.Foreground=Brush("#475569");
            lead.Text="防自动休眠待命。";
            body.Text="有活跃任务时自动生效；保持联网，关闭窗口后程序在系统托盘继续运行。";
        } else {
            bar.Background=Brush("#FFFBEB");bar.BorderBrush=Brush("#F3E8C8");icon.Stroke=Brush("#B45309");text.Foreground=Brush("#92400E");
            lead.Text=wakeLock.Failed?"防自动休眠未能生效。":"请勿关机或让电脑休眠。";
            body.Text="保持联网，关闭窗口后程序会在系统托盘继续运行。";
        }
    }
    void ToggleKeepAwake(bool enabled) {
        if(state.KeepAwake==enabled) return;
        state.KeepAwake=enabled;
        db.Log(enabled?"已开启防自动休眠":"已关闭防自动休眠");
        db.Save(state);
        Header();
    }
    void Restore() {win.Show();if(win.WindowState==WindowState.Minimized) win.WindowState=WindowState.Normal;win.Activate();}
    void Exit() {
        Restore();
        string note=stopHelloOwner!=null || state.Jobs.Any(j=>j.Running)?"有任务正在执行，退出可能中断任务。":"退出后将停止额度监控与自动任务。";
        if(MessageBox.Show(win,note+"\n确定退出 CodexPilot 吗？","退出",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        closing=true;CloseDiagnostics();
        wakeLock.Dispose();
        if(stopHelloCancellation!=null) stopHelloCancellation.Cancel();
        timer.Stop();db.Save(state);Application.Current.Shutdown();
    }
    void ShowLogs() {
        var t=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,FontFamily=win.FontFamily,FontSize=13,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(14),BorderThickness=new Thickness(0),Text=db.Logs()};
        if(t.Text.Length==0)t.Text="暂无运行记录";
        var dlg=new Window {Owner=win,Title="运行日志 · 最近 250 条",Width=660,Height=450,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new Border{Margin=new Thickness(14),Background=Brushes.White,
            BorderBrush=Brush("#E5E7EB"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Child=t}};
        ApplyTheme(dlg,win);dlg.ShowDialog();
    }
    static string Percent(int n) {return n<0?"—":n+"%";}
    void Header() {
        SyncWakeLock();
        pulse.Tick(last,next,problem!="",state.Paused,checking);
        string p=state.Paused?"恢复调度":"暂停调度";
        Btn("Pause").Content=p;
        bool stopping=state.Paused && (stopHelloOwner!=null || state.Jobs.Any(j=>j.Running));
        Btn("Pause").IsEnabled=!stopping;
        Btn("Pause").ToolTip=state.Paused?"恢复调度等待中的任务":"暂停新调度并停止 CodexPilot 的后台任务";
        if(pauseItem!=null) {pauseItem.Text=p;pauseItem.Enabled=!stopping;}
        string title=state.Paused?"调度已暂停":problem!=""?"连接异常":quota==null?"正在连接":quota.Allowed?"已连接":quota.Reason;
        Txt("Connection").Text=title;
        bool err=problem!="",warn=state.Paused || quota==null || !quota.Allowed;
        Element<Ellipse>("Dot").Fill=Brush(err?"#DC2626":warn?"#D97706":"#059669");
        Element<Border>("StatusBadge").Background=Brush(err?"#FEF2F2":warn?"#FFFBEB":"#ECFDF5");
        Txt("Connection").Foreground=Brush(err?"#B91C1C":warn?"#B45309":"#065F46");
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
        Btn("Watch").Foreground=Brush(state.Monitor.Enabled?"#065F46":"#374151");
        Btn("Watch").Background=Brush(state.Monitor.Enabled?"#ECFDF5":"#FFFFFF");
        Btn("Watch").BorderBrush=Brush(state.Monitor.Enabled?"#A7F3D0":"#D1D5DB");
        Btn("Watch").ToolTip="开启后，定期检查当前账号在本机未归档的对话。\n"+
            "确认因额度耗尽而中断后，等待额度恢复再续跑。\n"+
            "手动任务按自身设置运行，可以排除指定对话。"+
            (state.Monitor.Enabled && scanWarning!=""?"\n当前提示 · "+scanWarning:"");
        Txt("JobCount").Text=state.Jobs.Count+" 项";
        foreach(var item in state.Jobs.OrderBy(j=>j.Rank)) {
            var j=item;
            var row=new Grid{Height=42};
            foreach(var col in Element<Grid>("TableHeader").ColumnDefinitions) row.ColumnDefinitions.Add(new ColumnDefinition{Width=col.Width});
            Cell(row,0,j.Name,"#111827").FontWeight=FontWeights.Medium;
            var kindPill=Pill(j.Automatic?"全局 · "+(j.Kind=="goal"?"Goal":"普通对话"):j.Label,"#F3F4F6","#374151");
            Grid.SetColumn(kindPill,1);row.Children.Add(kindPill);
            var prioPill=Pill(j.Hello?"最低":"P"+j.Priority,j.Hello?"#F3F4F6":"#FFF7ED",j.Hello?"#6B7280":"#C2410C");
            Grid.SetColumn(prioPill,2);row.Children.Add(prioPill);
            bool relayLocked=j.Kind=="relay" && !state.RelayUnlocked;
            var status=relayLocked?"未解锁":state.Paused && j.Enabled && !j.Running?"已暂停":j.Status;
            bool ok=j.Running || status.Contains("完成") || status.Contains("已生效");
            bool muted=status=="未启用" || status=="已停用" || status=="已暂停";
            bool wait=j.Enabled && !ok && !muted && !status.Contains("未确认") && !status.Contains("失败") && !status.Contains("错误") && !status.Contains("中断");
            if(j.Hello && j.Enabled && !j.Running && !state.Paused) {
                if(state.Review!=null && state.Review.Id==j.Id) status="正在核验";
                else if(j.HelloResult!="" && (Json.Now-state.LastHello<300 || j.Status.Contains("已触发") || j.HelloResult.Contains("未确认"))) status=j.HelloResult;
            }
            var rule=j.StopRule;
            if(rule!=null && rule.Phase!=StopPhase.Scheduled && !j.Running) {
                status=rule.Detail;
                if(rule.Phase==StopPhase.Sent) ok=true;
            }
            string sBg=status.Contains("未确认")?"#FEF2F2":ok?"#ECFDF5":muted?"#F3F4F6":wait?"#FFFBEB":"#FEF2F2";
            string sFg=status.Contains("未确认")?"#B91C1C":ok?"#065F46":muted?"#6B7280":wait?"#B45309":"#B91C1C";
            var stateCell=Pill(status,sBg,sFg);
            Grid.SetColumn(stateCell,3);row.Children.Add(stateCell);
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
                if(j.Enabled || j.Running) toggle.Foreground=Brush("#EA580C");
                if(!canEnable && !j.Enabled && !j.Running) {
                    toggle.ToolTip="移除定时规则后可以重新启用";
                    ToolTipService.SetShowOnDisabled(toggle,true);
                }
                if(relayLocked) ActionButton(actions,"解锁",()=>EnsureRelayAccess(win),true);
                else ActionButton(actions,"编辑",()=>Edit(j),!j.Running && stopHelloOwner!=j);
                ActionButton(actions,"删除",()=>Remove(j),!j.Running && stopHelloOwner!=j).Foreground=Brush("#9CA3AF");
            }
            if(j.CanScheduleStop) {
                var stopButton=ActionButton(actions,rule!=null && rule.Phase==StopPhase.Scheduled?"已设定时":"定时停止",
                    ()=>EditStopRule(j),stopHelloOwner!=j);
                stopButton.ToolTip=rule==null?"设置停止时间，满额后发送一次 Hello":"查看或修改定时停止规则";
                System.Windows.Automation.AutomationProperties.SetName(stopButton,"定时停止");
            }
            rows.Children.Add(new Border{BorderThickness=new Thickness(0,0,0,1),BorderBrush=Brush("#F3F4F6"),Child=row});
        }
        if(state.Jobs.Count==0) rows.Children.Add(new TextBlock{Text="还没有任务，点击右上角「＋ 新建任务」开始。",Foreground=Brush("#6B7280"),Margin=new Thickness(0,18,0,0)});
    }
    Border Pill(string text,string bg,string fg) {
        return new Border{Background=Brush(bg),CornerRadius=new CornerRadius(6),Padding=new Thickness(8,3,8,3),
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0),ToolTip=text,
            Child=new TextBlock{Text=text,FontSize=12,Foreground=Brush(fg),TextTrimming=TextTrimming.CharacterEllipsis}};
    }
    TextBlock Cell(Grid row,int col,string text,string color) {
        var el=new TextBlock{Text=text,ToolTip=text,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(0,0,7,0),Foreground=Brush(color)};
        Grid.SetColumn(el,col);row.Children.Add(el);return el;
    }
    bool EnsureRelayAccess(Window owner) {
        if(state.RelayUnlocked) return true;
        var token=RelayUnlock.Show(owner);
        if(token==null) return false;
        var previous=state.RelayUnlockToken;
        state.RelayUnlockToken=token;
        try {db.Save(state);}
        catch(IOException) {
            state.RelayUnlockToken=previous;
            MessageBox.Show(owner,"无法保存解锁状态，请重试。","双账号接力",MessageBoxButton.OK,MessageBoxImage.Error);
            return false;
        }
        state.RelayUnlocked=true;
        Change();
        return true;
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
    void StyleSeg(string name,bool active) {
        var b=Btn(name);
        b.Background=Brush(active?"#FFFFFF":"Transparent");
        b.BorderBrush=Brush(active?"#E5E7EB":"Transparent");
        b.Foreground=Brush(active?"#EA580C":"#6B7280");
        b.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
    }
    void Chart(bool reload) {
        var c=Element<Canvas>("Graph");c.Children.Clear();
        HideTrendDetails();
        Txt("ChartTitle").Text=timeline?"今日额度窗口":"额度趋势";
        Element<StackPanel>("Legend").Visibility=timeline?Visibility.Collapsed:Visibility.Visible;
        StyleSeg("Today",!timeline && !seven);
        StyleSeg("Seven",!timeline && seven);
        StyleSeg("Timeline",timeline);
        if(timeline) {DrawWindows(c,reload);return;}
        var first=DateTime.Today.AddDays(seven?-6:0);
        long from=new DateTimeOffset(first).ToUnixTimeSeconds(), to=new DateTimeOffset(DateTime.Today.AddDays(1)).ToUnixTimeSeconds();
        trendFrom=from;trendTo=to;
        if(reload) {
            data=db.Read(from);
            var span=TimeSpan.FromSeconds(PointData.FullTime(data));
            Txt("Stats").Text="观测到的满额时长  "+(int)span.TotalHours+" 小时 "+span.Minutes+" 分钟        自动执行  "+db.Count(from)+" 次";
        }
        var plot=TrendPlot(c);
        double w=plot.Width,h=plot.Height;
        if(w<=1 || h<=1) return;
        for(int i=0;i<3;i++) {
            double y=plot.Top+i*h/2;
            c.Children.Add(new Line{X1=plot.Left,X2=plot.Right,Y1=y,Y2=y,Stroke=Brush("#F1F5F9"),SnapsToDevicePixels=true});
            Caption(c,(100-50*i)+"%",0,y-9);
        }
        for(int i=0;i<(seven?7:5);i++)
            Caption(c,seven?first.AddDays(i).ToString("MM/dd"):(i*6).ToString("00")+":00",plot.Left+w*(seven?(i+0.5)/7:i/4.0),plot.Bottom+7,true);
        if(data.Count==0) {Caption(c,"连接后开始记录额度变化",w/2+plot.Left,h/2-2,true);return;}
        foreach(bool weekly in new[]{true,false}) {
            var color=Brush(weekly?"#0D9488":"#EA580C");
            var geo=new StreamGeometry();long prev=0;Point point=new Point();
            using(var path=geo.Open()) {
                foreach(var sample in data) {
                    var val=weekly?sample.Week:sample.Five;
                    if(val<0) {prev=0;continue;}
                    point=new Point(plot.Left+w*(sample.T-from)/(to-from),plot.Top+h*(100-val)/100);
                    if(!sample.Follows(prev)) {path.BeginFigure(point,false,false);path.LineTo(new Point(point.X+1,point.Y),true,false);}
                    else path.LineTo(point,true,false);
                    prev=sample.T;
                }
            }
            geo.Freeze();c.Children.Add(new System.Windows.Shapes.Path{Data=geo,Stroke=color,StrokeThickness=2});
            if(prev>0) {
                var dot=new Ellipse{Fill=color,Width=6,Height=6};Canvas.SetLeft(dot,point.X-3);Canvas.SetTop(dot,point.Y-3);c.Children.Add(dot);
            }
        }
        c.Children.Add(trendCursor);c.Children.Add(trendCallout);
        if(c.IsMouseOver) ShowTrendDetails(c,System.Windows.Input.Mouse.GetPosition(c));
    }
    static Rect TrendPlot(Canvas c) {
        return new Rect(43,9,Math.Max(0,c.ActualWidth-64),Math.Max(0,c.ActualHeight-34));
    }
    void HideTrendDetails() {
        trendCursor.Visibility=trendCallout.Visibility=Visibility.Collapsed;
    }
    void ShowTrendDetails(Canvas c,Point pointer) {
        var plot=TrendPlot(c);
        if(timeline || trendTo<=trendFrom || plot.Width<=1 || plot.Height<=1 || !plot.Contains(pointer)) {HideTrendDetails();return;}
        double secondsPerPixel=(trendTo-trendFrom)/plot.Width;
        var sample=PointData.Nearest(data,trendFrom+(pointer.X-plot.Left)*secondsPerPixel,6*secondsPerPixel);
        if(sample==null || sample.T<trendFrom || sample.T>=trendTo) {HideTrendDetails();return;}

        double x=plot.Left+(sample.T-trendFrom)/secondsPerPixel;
        trendCursor.X1=trendCursor.X2=x;trendCursor.Y1=plot.Top;trendCursor.Y2=plot.Bottom;
        ((TextBlock)trendCallout.Child).Text=Json.Local(sample.T).ToString("yyyy-MM-dd HH:mm:ss")+
            "\n5 小时剩余  "+Percent(sample.Five)+"\n周剩余  "+Percent(sample.Week);
        trendCursor.Visibility=trendCallout.Visibility=Visibility.Visible;
        trendCallout.Measure(new Size(c.ActualWidth,c.ActualHeight));
        var size=trendCallout.DesiredSize;
        double left=x+12+size.Width<=c.ActualWidth?x+12:x-12-size.Width;
        Canvas.SetLeft(trendCallout,Math.Max(0,left));
        Canvas.SetTop(trendCallout,Math.Max(0,Math.Min(pointer.Y+10,c.ActualHeight-size.Height)));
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
