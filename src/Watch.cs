using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
public sealed class WatchOptions {
    public bool Enabled;
    public bool Goals=true,Chats=true;
    public bool AstraMax;
    public string Model="",Effort="";
    public void Apply(Job job) {
        job.Text=Prompt;job.Model=AstraMax?Server.Astra:Model;job.Effort=AstraMax?"max":Effort;
    }
    public int Priority=2;
    public long Since;
    public string Prompt=Continuation.DefaultText;
    public Dictionary<string,string> Excluded=new Dictionary<string,string>();
    public bool Includes(Job j) {
        return Enabled && !Excluded.ContainsKey(j.Thread) && (j.Kind=="goal"?Goals:Chats);
    }
}
internal sealed class Discovery {
    public readonly List<Job> Jobs=new List<Job>();
    public readonly HashSet<string> Seen=new HashSet<string>();
    public bool Complete=true;
    public int Skipped;
    public static string HelloFolder {
        get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexPilot","Hello");}
    }
    // Only enroll a live turn, or an explicit quota failure that happened after
    // opt-in. A historical failed turn must not be replayed on first launch.
    public static Job Candidate(WatchOptions options,Map thread,Map turn,Map goal) {
        var id=thread.Str("id");
        if(!options.Enabled || id=="" || options.Excluded.ContainsKey(id) ||
            String.Equals(thread.Str("cwd").TrimEnd('\\','/'),HelloFolder,StringComparison.OrdinalIgnoreCase)) return null;
        string status=goal.Str("status");
        bool live=turn.Str("status")=="inProgress";
        bool recent=options.Since>0 && turn.Long("completedAt")>options.Since;
        var j=new Job {Automatic=true,Thread=id,Priority=options.Priority,Name=Json.Short(Conversation.From(thread).Title,42)};
        if(status!="" && status!="complete") {
            if(!options.Goals || goal.Str("createdAt")=="") return null;
            if(status!="active" && !(status=="usageLimited" && options.Since>0 && goal.Long("updatedAt")>options.Since)) return null;
            j.Kind="goal";j.GoalId=goal.Str("createdAt");
        } else {
            if(!options.Chats || turn.Str("id")=="" || !(live || (recent && Continuation.Limited(turn)))) return null;
            j.Kind="resume";j.WatchTurn=turn.Str("id");options.Apply(j);
        }
        return j;
    }
    public void Scan(Server s,WatchOptions options,HashSet<string> covered,long previous) {
        string cursor="";
        var visited=new HashSet<string>();
        do {
            var args=new Map{{"limit",100},{"currentAccountOnly",true},{"archived",false},
                {"sortKey","updated_at"},{"sortDirection","desc"},{"sourceKinds",new[]{"cli","vscode","appServer"}}};
            if(cursor!="") args["cursor"]=cursor;
            var response=s.Call("thread/list",args);
            foreach(var t in response.Rows("data")) {
                string id=t.Str("id");
                if(id=="" || !Seen.Add(id) || covered.Contains(id) || options.Excluded.ContainsKey(id)) continue;
                if(t.Long("updatedAt")>0 && t.Long("updatedAt")<previous-2 && t.Obj("status").Str("type")!="active") continue;
                try {
                    var turn=s.Call("thread/turns/list",new{threadId=id,limit=1,sortDirection="desc",itemsView="notLoaded"}).Rows("data").FirstOrDefault();
                    if(turn.Str("status")!="inProgress" && t.Long("updatedAt")<options.Since &&
                       turn.Long("completedAt")<=options.Since && t.Obj("status").Str("type")!="active") continue;
                    var goal=s.Goal(id);
                    var job=Candidate(options,t,turn,goal);
                    if(job!=null) Jobs.Add(job);
                } catch(RpcError) {Skipped++;}
            }
            cursor=response.Str("nextCursor");
        } while(cursor!="" && visited.Add(cursor));
    }
}
internal partial class MainView {
    long scanned;
    string scanWarning="";
    bool Covered(string id) {
        return state.Jobs.Any(j=>j.Thread==id && (j.Running || j.Kind=="resume" || j.Kind=="goal" || j.Enabled));
    }
    void TrimAutomatic() {
        state.Jobs.RemoveAll(j=>j.Automatic && !j.Running && j.StopRule==null &&
            ((j.ReviewRequired?state.Monitor.Excluded.ContainsKey(j.Thread):!j.Enabled || !state.Monitor.Includes(j)) ||
            state.Jobs.Any(m=>!m.Automatic && m.Thread==j.Thread && (m.Enabled || m.Kind=="resume" || m.Kind=="goal"))));
    }
    void Exclude(Job j) {
        if(j.Running) RequestStop(j);
        state.Monitor.Excluded[j.Thread]=j.Name;
        db.Log("全局监控 · 已排除 "+j.Name);
        TrimAutomatic();Change();
    }
    void MonitorDialog() {
        var opt=Json.Codec().Deserialize<WatchOptions>(Json.Codec().Serialize(state.Monitor));
        var dialog=new Window{Owner=win,Title="全局监控",FontFamily=win.FontFamily,FontSize=14,Foreground=win.Foreground,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=Math.Min(900,SystemParameters.WorkArea.Width),
            Height=Math.Min(670,SystemParameters.WorkArea.Height),MinWidth=690,MinHeight=460};
        var layout=new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition());layout.ColumnDefinitions.Add(new ColumnDefinition());
        var picker=new Picker(win,connection,"");
        layout.Children.Add(picker.View);dialog.Closed+=(s,e)=>picker.Close();
        var right=new DockPanel{Margin=new Thickness(22,8,0,0)};
        layout.Children.Add(new Border{Child=right,BorderThickness=new Thickness(1,0,0,0),BorderBrush=Brush("#DDE6EF")});
        Grid.SetColumn(layout.Children[1],1);
        var bottom=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(bottom,Dock.Bottom);right.Children.Add(bottom);
        var form=new StackPanel{Margin=new Thickness(0,0,5,0)};
        right.Children.Add(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var all=new CheckBox{Content="自动监控进行中的对话",IsChecked=opt.Enabled,FontSize=16,FontWeight=FontWeights.SemiBold};
        var goal=new CheckBox{Content="优先续跑原生 Goal",IsChecked=opt.Goals,Margin=new Thickness(0,10,0,0)};
        var chat=new CheckBox{Content="普通对话使用续跑提示词",IsChecked=opt.Chats,Margin=new Thickness(0,9,0,0)};
        form.Children.Add(all);
        form.Children.Add(new TextBlock{Text="只处理启用后发现的活动或新发生的额度中断。手动任务优先，正常结束、主动停止和其他错误不会触发。",TextWrapping=TextWrapping.Wrap,Foreground=Brush("#607184"),FontSize=13,LineHeight=20,Margin=new Thickness(0,9,0,0)});
        form.Children.Add(goal);form.Children.Add(chat);
        var prompt=new TextBox{Text=opt.Prompt,Height=85,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,Padding=new Thickness(6),Margin=new Thickness(0,7,0,0),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        form.Children.Add(prompt);
        prompt.IsEnabled=opt.Chats;
        var choice=new ModelChoice(win,connection,opt.AstraMax?Server.Astra:opt.Model,opt.AstraMax?"max":opt.Effort);
        form.Children.Add(choice.View);choice.View.IsEnabled=opt.Chats;
        chat.Click+=(s,e)=>choice.View.IsEnabled=prompt.IsEnabled=chat.IsChecked==true;
        var line=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,10,0,10)};
        var priority=new TextBox{Width=55,Text=opt.Priority.ToString(),Padding=new Thickness(6,3,6,3)};
        line.Children.Add(new TextBlock{Text="默认优先级   P ",VerticalAlignment=VerticalAlignment.Center});line.Children.Add(priority);
        line.Children.Add(new TextBlock{Text="   1–99",VerticalAlignment=VerticalAlignment.Center,Foreground=Brush("#607184")});form.Children.Add(line);
        var toolbar=new StackPanel{Orientation=Orientation.Horizontal};form.Children.Add(toolbar);
        var excluded=new ListBox{Height=85,BorderBrush=Brush("#DDE6EF"),DisplayMemberPath="Value",SelectedValuePath="Key"};
        var info=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Brush("#607184"),FontSize=13,Margin=new Thickness(0,6,0,0)};
        Action reload=()=>{excluded.ItemsSource=opt.Excluded.ToArray();info.Text="已排除 "+opt.Excluded.Count+" 条对话，手动任务不受影响。";};
        Func<string,Action,Button> click=(caption,action)=>{
            var button=new Button{Content=caption,Style=(Style)win.FindResource(typeof(Button))};
            button.Click+=(s,e)=>action();return button;
        };
        toolbar.Children.Add(click("排除左侧对话",()=>{
            Guid id;
            if(!Guid.TryParse(picker.Target,out id)) {info.Text="请先在左侧选择对话。";return;}
            opt.Excluded[id.ToString()]=picker.Selected==null?id.ToString():picker.Selected.Title;reload();
        }));
        toolbar.Children.Add(click("移出排除列表",()=>{if(excluded.SelectedValue!=null){opt.Excluded.Remove((string)excluded.SelectedValue);reload();}}));
        form.Children.Add(excluded);form.Children.Add(info);reload();
        bottom.Children.Add(new Button{Content="取消",IsCancel=true,Style=(Style)win.FindResource(typeof(Button)),Margin=new Thickness(0,0,9,0)});
        var save=click("保存",()=>{
            int p;
            if(!int.TryParse(priority.Text,out p) || p<1 || p>99) {info.Text="请输入 1 至 99 的优先级。";return;}
            opt.Enabled=all.IsChecked==true;opt.Goals=goal.IsChecked==true;opt.Chats=chat.IsChecked==true;
            if(opt.Enabled && !opt.Goals && !opt.Chats) {info.Text="请至少选择一种续跑方式。";return;}
            if(opt.Chats && String.IsNullOrWhiteSpace(prompt.Text)) {info.Text="请填写普通对话的续跑提示词。";return;}
            if(opt.Enabled && !state.Monitor.Enabled) opt.Since=Json.Now;
            if(!opt.Enabled) opt.Since=0;
            if(opt.Enabled && opt.Chats && !choice.Valid) {info.Text="请选择可用的模型和推理强度。";return;}
            if(choice.Valid) {opt.AstraMax=false;opt.Model=choice.Model;opt.Effort=choice.Effort;}
            opt.Priority=p;opt.Prompt=prompt.Text.Trim();state.Monitor=opt;scanned=0;
            foreach(var j in state.Jobs.Where(j=>j.Automatic && !j.Running)) {
                j.Priority=p;if(j.Kind=="resume") opt.Apply(j);
            }
            TrimAutomatic();db.Log(opt.Enabled?"全局监控 · 已启用并保存设置":"全局监控 · 已关闭");
            Change();dialog.DialogResult=true;
        });
        save.Style=(Style)win.FindResource("Primary");bottom.Children.Add(save);
        dialog.Content=new Border{Background=System.Windows.Media.Brushes.White,Padding=new Thickness(22,9,22,16),Child=layout};
        dialog.Loaded+=(s,e)=>picker.Start();dialog.ShowDialog();
    }
}
}
