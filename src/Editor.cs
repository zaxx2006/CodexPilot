using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexPilot {
internal class Editor {
    readonly Window win;
    readonly StackPanel body=new StackPanel(), common=new StackPanel(), prompt=new StackPanel(), schedule=new StackPanel();
    readonly ComboBox kind=new ComboBox();
    readonly ModelChoice choice;
    readonly Picker picker;
    readonly Button ok;
    readonly ColumnDefinition side=new ColumnDefinition();
    readonly TextBox name=new TextBox(), priority=new TextBox(), text=new TextBox(), at=new TextBox();
    readonly TextBlock note=new TextBlock(), error=new TextBlock();
    readonly CheckBox enabled=new CheckBox {Content="保存后启用",Margin=new Thickness(0,13,0,5)};
    readonly string[] types={"goal","prompt","resume","full","daily"};
    readonly TextBlock promptLabel;
    string normalText="",resumeText=Continuation.DefaultText;
    int previous=-1;
    public Job Result;
    static void Field(Panel p,string label,Control input) {
        p.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,10,0,5),Foreground=MainView.Brush("#52667B"),FontSize=13});
        input.Padding=new Thickness(7,5,7,5); input.MinHeight=31;
        input.BorderBrush=MainView.Brush("#B6C3D0");
        p.Children.Add(input);
    }
    public Editor(Window owner,Job old,bool helloExists,ReadConnection connection) {
        win=new Window {Owner=owner,Title=old==null?"添加任务":"编辑任务",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            FontSize=14,FontFamily=owner.FontFamily,Foreground=owner.Foreground,ResizeMode=ResizeMode.CanResizeWithGrip};
        var job=old??new Job();
        picker=new Picker(owner,connection,job.Thread);
        var layout=new Grid{Background=Brushes.White};
        layout.ColumnDefinitions.Add(side);layout.ColumnDefinitions.Add(new ColumnDefinition());
        var pane=new Border{BorderBrush=MainView.Brush("#E1E7F0"),BorderThickness=new Thickness(0,0,1,0),Margin=new Thickness(22,8,0,18),Child=picker.View};
        layout.Children.Add(pane);
        var shell=new DockPanel {Margin=new Thickness(22,8,22,18)};
        Grid.SetColumn(shell,1);layout.Children.Add(shell);
        win.Content=layout;
        win.Closed+=(s,e)=>picker.Close();
        var bottom=new StackPanel();
        error.Foreground=MainView.Brush("#B23A24"); error.TextWrapping=TextWrapping.Wrap; bottom.Children.Add(error);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        var cancel=new Button {Content="取消",Style=(Style)owner.FindResource(typeof(Button)),IsCancel=true,Margin=new Thickness(0,0,12,0)};
        ok=new Button{Content="保存",Style=(Style)owner.FindResource("Primary")};
        actions.Children.Add(cancel); actions.Children.Add(ok); bottom.Children.Add(actions);
        DockPanel.SetDock(bottom,Dock.Bottom); shell.Children.Add(bottom);
        shell.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=body});
        kind.Items.Add("Goal 自动续跑");kind.Items.Add("向已有对话发送提示词");kind.Items.Add("普通对话自动续跑");
        if(!helloExists || job.Hello) {kind.Items.Add("Hello  ·  5 小时剩余 100%");kind.Items.Add("Hello  ·  每日定时");}
        Field(body,"任务类型",kind);
        note.Foreground=MainView.Brush("#506480");note.TextWrapping=TextWrapping.Wrap;note.Margin=new Thickness(0,9,0,0); note.LineHeight=21;
        body.Children.Add(note);
        Field(body,"任务名称",name); name.Text=job.Name; name.MaxLength=48;
        body.Children.Add(common);
        Field(common,"优先级　1–99，数字越小越优先，同级可并发",priority); priority.Text=job.Priority.ToString();
        common.Children.Add(prompt);
        Field(prompt,"提示词",text);promptLabel=(TextBlock)prompt.Children[0];
        if(job.Kind=="resume") resumeText=job.Text; else normalText=job.Text;
        text.Height=91; text.TextWrapping=TextWrapping.Wrap;text.AcceptsReturn=true;text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        body.Children.Add(schedule); Field(schedule,"每天的本地时间　HH:mm",at); at.Text=job.At;
        choice=new ModelChoice(owner,connection,job.Model,job.Effort);body.Children.Add(choice.View);
        enabled.IsChecked=old==null || job.Enabled;body.Children.Add(enabled);
        kind.SelectionChanged+=(s,e)=>Update();
        kind.SelectedIndex=Array.IndexOf(types,job.Kind);
        ok.Click+=(s,e)=>{
            string k=types[kind.SelectedIndex];
            bool hello=k=="full" || k=="daily";
            bool sends=k=="prompt" || k=="resume";
            int n=1;Guid id=Guid.Empty;DateTime tm;
            var picked=picker.Selected;
            if(!choice.Valid) {error.Text="请等待加载并选择可用的模型和推理强度。";return;}
            if(!hello && !Guid.TryParse(picker.Target,out id)) {error.Text="请在左侧选择目标对话。";return;}
            if(job.StopRule!=null && (job.Thread!=id.ToString() || job.Kind!=k)) {
                error.Text="请先移除定时停止规则，再更改任务类型或目标对话。";return;
            }
            if(!hello && (!int.TryParse(priority.Text,out n)||n<1||n>99)) {error.Text="优先级应为 1 到 99 的整数。";return;}
            if(sends && String.IsNullOrWhiteSpace(text.Text)) {error.Text="请填写提示词。";return;}
            if(k=="daily" && !DateTime.TryParseExact(at.Text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out tm)) {error.Text="请使用 24 小时制，例如 07:30。";return;}
            string title=name.Text.Trim();
            if(title=="" && !hello && picked!=null) title=Json.Short(picked.Title,48);
            if(title=="") title=hello?"自动 Hello":k=="goal"?"Goal 续跑":k=="resume"?"普通对话续跑":"发送提示词";
            Result=new Job {Id=job.Id,Name=title,Kind=k,Thread=hello?"":id.ToString(),Priority=n,
                At=k=="daily"?at.Text.Trim():"08:00",Text=sends?text.Text.Trim():"",
                Model=choice.Model,Effort=choice.Effort};
            if(Result.Thread==job.Thread && Result.Kind==job.Kind) Result.Evidence=job.Evidence;
            Result.Arm(DateTime.Now);
            if(enabled.IsChecked!=true) {Result.Enabled=false;Result.Status="未启用";}
            Result.StopRule=job.StopRule;
            if(Result.StopRule!=null && (Result.StopRule.Phase!=StopPhase.Scheduled || Result.StopRule.At<=Json.Now)) {
                Result.Enabled=false;Result.Status=job.Status;Result.ReviewRequired=job.ReviewRequired;
            }
            win.DialogResult=true;
        };
    }
    void Update() {
        var i=kind.SelectedIndex;
        if(previous==1) normalText=text.Text;
        if(previous==2) resumeText=text.Text;
        previous=i;
        text.Text=i==2?resumeText:normalText;
        promptLabel.Text=i==2?"续跑提示词　额度恢复后发送到原对话":"提示词";
        common.Visibility=i<3?Visibility.Visible:Visibility.Collapsed;
        prompt.Visibility=i==1 || i==2?Visibility.Visible:Visibility.Collapsed;
        schedule.Visibility=i==4?Visibility.Visible:Visibility.Collapsed;
        note.Text=i==0?"只续跑因额度用尽而停止的已保存目标。手动暂停的目标不会启动。":
                  i==1?"额度可用时发送一次，当前有额度就会开始。完成后如需再发，请重新启用。":
                  i==2?"监测正在执行或已因额度耗尽中断的普通对话。恢复后自动续跑，再次耗尽则继续等待。正常完成、手动停止或其他错误不会触发。":
                  i==3?"固定最低优先级。检测到剩余 100% 时新建对话发送 hello；当前已满也会触发。同一窗口只发一次。":
                  "固定最低优先级。每天到点新建对话发送 hello；额度不足时等到当天可用再发。";
        bool two=i<3;
        side.Width=two?new GridLength(1.12,GridUnitType.Star):new GridLength(0);
        ((UIElement)picker.View.Parent).Visibility=two?Visibility.Visible:Visibility.Collapsed;
        var area=SystemParameters.WorkArea;
        win.MinWidth=Math.Min(two?720:420,area.Width);
        win.MinHeight=Math.Min(two?490:345,area.Height);
        win.Width=Math.Min(two?930:478,area.Width);
        win.Height=Math.Min(two?680:i==4?517:450,area.Height);
        if(win.IsLoaded) {
            win.Left=Math.Max(area.Left,Math.Min(area.Right-win.Width,win.Owner.Left+(win.Owner.ActualWidth-win.Width)/2));
            win.Top=Math.Max(area.Top,Math.Min(area.Bottom-win.Height,win.Owner.Top+(win.Owner.ActualHeight-win.Height)/2));
        }
        if(two) picker.Start();
    }
    public Job Show() {win.ShowDialog();return Result;}
}
}
