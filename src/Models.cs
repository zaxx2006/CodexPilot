using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal sealed class ModelInfo {
    public string Id="",Title="",Default="";
    public string[] Efforts=new string[0];
    public override string ToString() {return Title;}
    public static List<ModelInfo> List(Server server) {
        var rows=new List<ModelInfo>();
        var cursors=new HashSet<string>();string cursor="";
        do {
            var args=new Map{{"limit",100}};
            if(cursor!="") args["cursor"]=cursor;
            var page=server.Call("model/list",args);
            foreach(var m in page.Rows("data")) {
                var id=m.Str("model");if(id=="") id=m.Str("id");
                if(id=="" || rows.Any(x=>x.Id==id)) continue;
                var title=m.Str("displayName");
                rows.Add(new ModelInfo{Id=id,Title=title==""?id:title,Default=m.Str("defaultReasoningEffort"),
                    Efforts=m.Rows("supportedReasoningEfforts").Select(e=>e.Str("reasoningEffort")).Where(e=>e!="").Distinct().ToArray()});
            }
            cursor=page.Str("nextCursor");
        } while(cursor!="" && cursors.Add(cursor));
        return rows;
    }
    public static bool Supports(List<ModelInfo> list,string id,string effort) {
        return list!=null && list.Any(m=>m.Id==id && (effort=="" || m.Efforts.Contains(effort)));
    }
}
internal sealed class ModelChoice {
    public readonly Grid View=new Grid{Margin=new Thickness(0,9,0,0)};
    public readonly ComboBox Models=new ComboBox(),Efforts=new ComboBox();
    readonly TextBlock label=new TextBlock{Text="模型",FontSize=13,Foreground=MainView.Brush("#52667B")};
    readonly Button retry;
    readonly ReadConnection session;
    readonly string originalModel,originalEffort;
    bool updating,loading;
    public string Model {get {return Models.SelectedItem==null?originalModel:((ModelInfo)Models.SelectedItem).Id;}}
    public string Effort {get {return loading?originalEffort:Efforts.SelectedIndex>0?(string)Efforts.SelectedItem:"";}}
    public bool Valid {get {return !loading && Models.SelectedIndex>=0 && Efforts.SelectedIndex>=0;}}
    public ModelChoice(Window owner,ReadConnection connection,string model,string effort) {
        session=connection;originalModel=model;originalEffort=effort;
        View.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.55,GridUnitType.Star)});
        View.ColumnDefinitions.Add(new ColumnDefinition());
        var left=new StackPanel{Margin=new Thickness(0,0,10,0)};var right=new StackPanel();
        Grid.SetColumn(right,1);View.Children.Add(left);View.Children.Add(right);
        var top=new DockPanel();
        retry=new Button{Content="刷新模型",Style=(Style)owner.FindResource(typeof(Button)),FontSize=12,Padding=new Thickness(0)};
        DockPanel.SetDock(retry,Dock.Right);top.Children.Add(retry);top.Children.Add(label);
        left.Children.Add(top);
        right.Children.Add(new TextBlock{Text="推理强度",FontSize=13,Foreground=MainView.Brush("#52667B")});
        foreach(var input in new[]{Models,Efforts}) {
            input.Margin=new Thickness(0,5,0,0);input.Padding=new Thickness(5,5,4,5);
            input.MinHeight=31;input.MaxDropDownHeight=255;input.BorderBrush=MainView.Brush("#B6C3D0");
        }
        left.Children.Add(Models);right.Children.Add(Efforts);
        Models.SelectionChanged+=(s,e)=>{if(!updating) {label.Text="模型";FillEfforts(null);label.ToolTip=Model;}};
        retry.Click+=(s,e)=>Load(true);Load(false);
    }
    void FillEfforts(string wanted) {
        var item=Models.SelectedItem as ModelInfo;
        var current=item!=null && item.Id!="";
        var values=current?item.Efforts:new string[0];
        if(!current && originalModel=="" && originalEffort!="") values=new[]{originalEffort};
        Efforts.ItemsSource=new[]{current?"模型默认":"沿用设置"}.Concat(values).ToArray();
        Efforts.IsEnabled=values.Length>0;
        if(wanted==null && current) wanted=item.Default;
        Efforts.SelectedIndex=String.IsNullOrEmpty(wanted)?0:Array.IndexOf(values,wanted)+1;
        if(!String.IsNullOrEmpty(wanted) && !values.Contains(wanted) && item!=null) {
            Efforts.SelectedIndex=-1;
            Efforts.IsEnabled=true;label.Text="强度不可用";
        }
    }
    async void Load(bool force) {
        if(loading) return;
        string model=Model,effort=force?Effort:originalEffort;
        loading=true;label.Text="读取模型…";Models.IsEnabled=Efforts.IsEnabled=retry.IsEnabled=false;
        List<ModelInfo> rows=null;
        try {rows=await Task.Run(()=>session.Query(s=>session.Cache.Models(s,force)));}catch {}
        updating=true;
        var choices=new List<ModelInfo>{new ModelInfo{Title="沿用原设置"}};
        if(rows!=null) choices.AddRange(rows);
        Models.ItemsSource=choices;Models.SelectedIndex=choices.FindIndex(m=>m.Id==model);
        label.Text=choices.Count<=1?"暂未获取列表":Models.SelectedIndex<0?"原模型不可用":"模型";
        label.ToolTip=model;
        updating=false;loading=false;retry.IsEnabled=Models.IsEnabled=true;
        FillEfforts(effort);
    }
}
}
