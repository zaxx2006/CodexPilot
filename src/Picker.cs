using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CodexPilot {
internal sealed class Picker {
    public readonly DockPanel View=new DockPanel{Margin=new Thickness(0,10,22,2)};
    readonly TextBox search=new TextBox{Padding=new Thickness(9,6,9,6),MinHeight=32};
    readonly ListBox list=new ListBox{BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch,
        Background=Brushes.Transparent,Margin=new Thickness(0,6,0,0)};
    readonly TextBlock status=new TextBlock{FontSize=12,VerticalAlignment=VerticalAlignment.Center,Foreground=MainView.Brush("#6B7280")};
    readonly RotateTransform spin=new RotateTransform();
    readonly System.Windows.Shapes.Path spinner=new System.Windows.Shapes.Path{Width=14,Height=14,Margin=new Thickness(1,0,6,0),
        VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed,StrokeThickness=1.7,
        Stroke=MainView.Brush("#EA580C"),StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
        RenderTransformOrigin=new Point(.5,.5),Data=Geometry.Parse("M7,1 A6,6 0 1 1 1,7")};
    bool fetchingDetail;
    void Animate() {
        bool show=!closed && (busy || fetchingDetail);
        if(show==(spinner.Visibility==Visibility.Visible)) return;
        spinner.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        spin.BeginAnimation(RotateTransform.AngleProperty,show && SystemParameters.ClientAreaAnimation?
            new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(820)){RepeatBehavior=RepeatBehavior.Forever}:null);
    }
    readonly TextBlock detail=new TextBlock{FontSize=13,Foreground=MainView.Brush("#40566D"),TextWrapping=TextWrapping.Wrap,LineHeight=20};
    readonly TextBlock heading=new TextBlock{FontSize=13,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,5),TextTrimming=TextTrimming.CharacterEllipsis};
    readonly Button more,refresh;
    readonly ComboBox sort=new ComboBox{ItemsSource=new[]{"跟随 Codex","最近更新","最近创建"},SelectedIndex=0,FontSize=12.5,
        MinWidth=112,MinHeight=28,Padding=new Thickness(8,3,8,3),Margin=new Thickness(0,0,6,0)};
    readonly HashSet<string> collapsed=new HashSet<string>();
    readonly Style link;
    long loadedAt;
    readonly List<Conversation> entries=new List<Conversation>();
    readonly ReadConnection connection;
    string pendingId;
    bool active,busy,filtering,closed,failed,projectsCollapsed,recentCollapsed;
    int serial;
    public Conversation Selected {get;private set;}
    public string Target {
        get {
            Guid id;
            if(Selected!=null) return Selected.Id;
            if(Guid.TryParse(search.Text.Trim(),out id)) return id.ToString();
            return pendingId;
        }
    }
    static void Place(DockPanel panel,UIElement element,Dock side) {
        DockPanel.SetDock(element,side); panel.Children.Add(element);
    }
    public Picker(Window owner,ReadConnection session,string previous) {
        connection=session;pendingId=previous;
        var bar=new DockPanel();
        var style=link=(Style)owner.FindResource(typeof(Button));
        refresh=new Button{Content="刷新",Style=style,FontSize=13,Padding=new Thickness(7,2,0,3)};
        Place(bar,refresh,Dock.Right);
        Place(bar,sort,Dock.Right);
        sort.SelectionChanged+=(s,e)=>{if(active) Filter();};
        bar.Children.Add(new TextBlock{Text="选择对话",FontSize=16,FontWeight=FontWeights.SemiBold});
        Place(View,bar,Dock.Top);
        Place(View,new TextBlock{Text="搜索标题、对话摘要或项目名，也可粘贴对话 ID",FontSize=13,
            Foreground=MainView.Brush("#52667B"),Margin=new Thickness(0,9,0,5)},Dock.Top);
        Place(View,search,Dock.Top);
        var bottom=new StackPanel{Margin=new Thickness(0,5,0,0)};
        var foot=new DockPanel{Height=30};
        more=new Button{Style=style,Content="加载更多",FontSize=13,Padding=new Thickness(5,3,0,3),Visibility=Visibility.Collapsed};
        spinner.RenderTransform=spin;
        Place(foot,more,Dock.Right);Place(foot,spinner,Dock.Left);foot.Children.Add(status);bottom.Children.Add(foot);
        bottom.Children.Add(new Border{Height=1,Background=MainView.Brush("#DDE5EC")});
        bottom.Children.Add(heading);
        bottom.Children.Add(new ScrollViewer{Content=detail,Height=100,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Place(View,bottom,Dock.Bottom);
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        View.Children.Add(list);
        search.TextChanged+=(s,e)=>{pendingId="";Filter();};
        list.SelectionChanged+=(s,e)=>{if(!filtering) SelectRow();};
        more.Click+=(s,e)=>Load(false,true);
        refresh.Click+=(s,e)=>Load(true);
        ShowPending();
    }
    public void Start() {if(!active){active=true;Load(false);}}
    public void Close() {closed=true;serial++;Animate();}
    void ShowPending() {
        heading.Text=pendingId==""?"最近问答":"已保存的目标对话";
        detail.Text=pendingId==""?"选中上方对话后，可在这里核对最近的提问和回复。":pendingId+"\n保留原目标，或从列表中选择其他对话。";
    }
    async void Load(bool force,bool append=false) {
        if(busy || closed) return;
        busy=true;failed=false;more.IsEnabled=refresh.IsEnabled=false;
        Animate();status.Text="正在读取对话…";
        try {
            var current=Target;
            var page=await Task.Run(()=>connection.Query(s=>connection.Cache.Load(s,current,force,append)));
            if(closed) return;
            entries.Clear();entries.AddRange(page.Rows);loadedAt=page.At;
            more.Visibility=page.Next==""?Visibility.Collapsed:Visibility.Visible;
            if(page.Expired() && !append && !force) {
                Filter();status.Text="正在后台更新…";
                var updated=await Task.Run(()=>connection.Query(s=>connection.Cache.Load(s,current,true,false)));
                if(closed) return;
                entries.Clear();entries.AddRange(updated.Rows);loadedAt=updated.At;
                more.Visibility=updated.Next==""?Visibility.Collapsed:Visibility.Visible;
            }
        } catch(Exception) { failed=true; }
        finally {
            busy=false; Animate();
            if(!closed) {
                more.IsEnabled=refresh.IsEnabled=true;
                Filter();
            }
        }
    }
    static TextBlock Label(string value,int size,string color) {
        return new TextBlock{Text=value,FontSize=size,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=MainView.Brush(color)};
    }
    ListBoxItem Row(Conversation c) {
        var stack=new StackPanel{Margin=new Thickness(5,6,5,6)};
        var line=new DockPanel();
        string stamp=sort.SelectedIndex==2 && c.Created>0 && c.Created<253402300800L?Json.Local(c.Created).ToString("MM/dd HH:mm"):c.When;
        var time=Label(stamp,12,"#62768A");time.Margin=new Thickness(9,2,0,0);
        Place(line,time,Dock.Right);
        var title=Label(c.Title,14,"#182D42");title.FontWeight=FontWeights.Medium;line.Children.Add(title);stack.Children.Add(line);
        string desc=c.Preview==c.Title?"":c.Preview;
        if(c.Project!="" && (sort.SelectedIndex!=0 || c.Group.StartsWith("@"))) desc=c.Project+(desc==""?"":"  ·  "+desc);
        var snippet=Label(desc==""?"点击查看最近问答":desc,12,"#54687B");
        snippet.Margin=new Thickness(0,3,0,0);stack.Children.Add(snippet);
        return new ListBoxItem{Tag=c,Content=stack,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            ToolTip=new TextBlock{Text=c.Title+"\n"+c.Preview+"\n"+c.Id,TextWrapping=TextWrapping.Wrap,MaxWidth=420}};
    }
    void Section(string title) {
        var label=Label(title,13,"#52677E");label.FontWeight=FontWeights.SemiBold;
        list.Items.Add(new ListBoxItem{Content=label,Focusable=false,IsHitTestVisible=false,
            Padding=new Thickness(5,6,0,3),BorderThickness=new Thickness(0,1,0,0),BorderBrush=MainView.Brush("#E9EDF2")});
    }
    void FoldSection(string title,string group,bool collapsed,bool searching,Action toggle) {
        bool folded=collapsed && !searching;
        var label=Label(title,13,"#52677E");
        label.FontWeight=FontWeights.SemiBold;
        var arrow=new System.Windows.Shapes.Path {
            Data=Geometry.Parse(folded?"M2,1 L6,5 2,9":"M0,3 L4,7 8,3"),Stroke=MainView.Brush("#52677E"),
            StrokeThickness=1.3,Margin=new Thickness(0,0,6,0),Width=9,VerticalAlignment=VerticalAlignment.Center
        };
        var content=new StackPanel{Orientation=Orientation.Horizontal};
        content.Children.Add(arrow);content.Children.Add(label);
        string action=(folded?"展开":"收起")+group;
        var button=new Button{Content=content,Style=link,Padding=new Thickness(3,4,7,4),
            HorizontalAlignment=HorizontalAlignment.Left,IsEnabled=!searching,ToolTip=action};
        System.Windows.Automation.AutomationProperties.SetName(button,action);
        button.Click+=(s,e)=>{if(!searching) {toggle();Filter();}};
        list.Items.Add(new ListBoxItem{Content=button,Focusable=false,Padding=new Thickness(0,3,0,0),
            BorderThickness=new Thickness(0,1,0,0),BorderBrush=MainView.Brush("#E9EDF2")});
    }
    void GroupHeader(Conversation first,int count,bool folded,bool searching) {
        var group=first.Group;
        var caption=Label((folded?"▸  ":"▾  ")+first.GroupLabel+"   "+count,13,"#435E7E");
        caption.FontWeight=FontWeights.SemiBold;
        var toggle=new Button{Content=caption,Style=link,Padding=new Thickness(3,4,3,4),ToolTip=searching?"搜索时显示所有匹配对话":folded?"展开项目":"折叠项目",
            HorizontalAlignment=HorizontalAlignment.Left};
        toggle.Click+=(s,e)=>{
            if(searching) return;
            if(!collapsed.Remove(group)) collapsed.Add(group);
            Filter();
        };
        list.Items.Add(new ListBoxItem{Content=toggle,Focusable=false,Padding=new Thickness(0),Margin=new Thickness(0,3,0,0)});
    }
    void Filter() {
        var previous=Selected;
        string keep=Selected==null?pendingId:Selected.Id;
        string key=search.Text.Trim();
        bool searching=key!="";
        filtering=true;list.Items.Clear();
        int mode=sort.SelectedIndex;
        var matches=Sidebar.Sorted(entries.Where(x=>x.Matches(key)),mode).ToList();
        bool projects=false;
        foreach(var group in matches.GroupBy(x=>mode==0?x.Group:"")) {
            bool folded=mode==0 && !searching && collapsed.Contains(group.Key);
            if(mode==0) {
                if(group.Key=="@other") {
                    FoldSection("最近","最近对话",recentCollapsed,searching,()=>recentCollapsed=!recentCollapsed);
                    if(recentCollapsed && !searching) continue;
                }
                else if(group.Key=="@pins") Section("置顶");
                else {
                    if(!projects) {
                        FoldSection("项目","所有项目",projectsCollapsed,searching,()=>projectsCollapsed=!projectsCollapsed);
                        projects=true;
                    }
                    if(projectsCollapsed && !searching) continue;
                    GroupHeader(group.First(),group.Count(),folded,searching);
                }
            }
            if(folded) continue;
            foreach(var c in group) {
                var row=Row(c);list.Items.Add(row);
                if(String.Equals(c.Id,keep,StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(c.Id,key,StringComparison.OrdinalIgnoreCase)) list.SelectedItem=row;
            }
        }
        filtering=false;
        if(list.SelectedItem!=null) list.ScrollIntoView(list.SelectedItem);
        bool hidden=previous!=null && mode==0 && !searching && previous.Group!="@pins" &&
            (previous.Group=="@other"?recentCollapsed:projectsCollapsed || collapsed.Contains(previous.Group)) && matches.Contains(previous);
        SelectRow(hidden?previous:null);
        Guid id;
        if(busy) return;
        status.Text=failed?"读取失败，请刷新或粘贴对话 ID。":
            Guid.TryParse(key,out id) && Selected==null?"将使用输入的对话 ID":
            list.Items.Count==0?(more.Visibility!=Visibility.Visible?"没有匹配的对话":"未匹配，可加载更早的对话"):
            key==""?"共 "+entries.Count+" 条  ·  "+Json.Local(loadedAt).ToString("HH:mm")+" 更新":"匹配 "+matches.Count+" 条对话";
    }
    async void SelectRow(Conversation hidden=null) {
        int ticket=++serial;
        fetchingDetail=false;Animate();
        var row=list.SelectedItem as ListBoxItem;
        Selected=row==null?hidden:row.Tag as Conversation;
        var c=Selected;
        if(c==null) {ShowPending();return;}
        pendingId="";
        heading.Text="最近问答  ·  "+c.Title;heading.ToolTip=c.Id;
        if(c.Detail!=null) {detail.Text=c.Detail;return;}
        fetchingDetail=true;Animate();detail.Text="正在读取最近问答…";
        await Task.Delay(180);
        if(ticket!=serial || closed) return;
        try {
            await Task.Run(()=>connection.Query(s=>connection.Cache.Detail(s,c)));
            if(ticket==serial && !closed) detail.Text=c.Detail;
        } catch {
            if(ticket==serial && !closed) detail.Text=c.Preview==""?"暂时无法读取最近问答。":"对话预览　"+c.Preview;
        } finally {if(ticket==serial) {fetchingDetail=false;Animate();}}
    }
}
}
