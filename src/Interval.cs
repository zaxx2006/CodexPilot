using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CodexPilot {
internal partial class MainView {
    internal static readonly int[] Presets={60,300,600,900,1800};
    bool bindingInterval;
    void InitInterval() {
        var box=Element<ComboBox>("Interval");
        FillInterval(box);
        box.SelectionChanged+=(s,e)=>{
            if(bindingInterval || box.SelectedIndex<0) return;
            if(box.SelectedIndex<Presets.Length) SetInterval(Presets[box.SelectedIndex]);
            else if(box.SelectedIndex==box.Items.Count-1) {
                box.IsDropDownOpen=false;
                FillInterval(box);
                win.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(CustomInterval));
            } else {
                int custom;
                if(Seconds(box.SelectedItem.ToString().Split(' ')[0],out custom)) SetInterval(custom);
            }
        };
    }
    void FillInterval(ComboBox box) {
        bindingInterval=true;
        box.Items.Clear();
        foreach(int seconds in Presets) box.Items.Add((seconds/60)+" 分钟");
        int index=Array.IndexOf(Presets,state.PollSeconds);
        if(index<0) index=box.Items.Add(state.PollSeconds+" 秒");
        box.Items.Add("自定义…");box.SelectedIndex=index;
        bindingInterval=false;
    }
    void SetInterval(int seconds) {
        if(seconds<1 || seconds==state.PollSeconds) return;
        state.PollSeconds=seconds;
        foreach(var j in state.Jobs) if(j.Kind=="relay" && !j.Running && j.RetryAt>0) j.RetryAt=Math.Min(j.RetryAt,Json.Now+seconds);
        db.Save(state);
        db.Log("自动检测间隔已调整为 "+seconds+" 秒");
        if(!checking && next>0) next=NextCheck(Json.Now,seconds,last);
        Header();
    }
    internal static bool Seconds(string raw,out int value) {
        return int.TryParse(raw.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out value) && value>0;
    }
    void CustomInterval() {
        if(closing) return;
        var panel=new StackPanel{Margin=new Thickness(22,16,22,18)};
        var dialog=new Window{Title="自定义检测间隔",Owner=win,Content=panel,Width=340,
            SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        MainView.ApplyTheme(dialog,win);dialog.Background=System.Windows.Media.Brushes.White;
        panel.Children.Add(new TextBlock{Text="每隔多少秒检测一次额度？"});
        var input=new TextBox{Text=state.PollSeconds.ToString(),Padding=new Thickness(6,5,6,5),Margin=new Thickness(0,10,0,5)};
        panel.Children.Add(input);
        var help=new TextBlock{Text="请输入大于 0 的整数，例如 90。",Foreground=Brush("#63748A"),FontSize=13};
        panel.Children.Add(help);
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        row.Children.Add(new Button{Content="取消",IsCancel=true,Style=(Style)win.FindResource(typeof(Button)),Margin=new Thickness(0,0,8,0)});
        var save=new Button{Content="确定",Style=(Style)win.FindResource("Primary"),IsDefault=true};
        row.Children.Add(save);panel.Children.Add(row);
        save.Click+=(s,e)=>{
            int value;
            if(!Seconds(input.Text,out value)) {
                help.Text="请输入 1 至 2147483647 之间的整数。";help.Foreground=Brush("#B43522");input.SelectAll();input.Focus();return;
            }
            SetInterval(value);dialog.DialogResult=true;
        };
        dialog.Loaded+=(s,e)=>{input.Focus();input.SelectAll();};
        dialog.ShowDialog();FillInterval(Element<ComboBox>("Interval"));
    }
    long NextCheck(long now,int seconds,long previous) {
        long planned=Math.Max(now,previous+seconds);
        if(state.Review!=null && state.Review.Due>0) planned=Math.Min(planned,Math.Max(now+1,state.Review.Due));
        if(quota!=null && quota.Reset>now) planned=Math.Min(planned,quota.Reset+1);
        if(quota!=null && quota.Weekly>now) planned=Math.Min(planned,quota.Weekly+1);
        if(!state.Paused) foreach(var j in state.Jobs) {
            if(quota!=null && quota.Five==100 && quota.Allowed && j.StopRule!=null &&
                j.StopRule.Phase==StopPhase.Waiting && j.StopRule.RetryAt>now)
                planned=Math.Min(planned,j.StopRule.RetryAt);
            if(!j.Enabled || j.Running) continue;
            if(j.RetryAt>now) planned=Math.Min(planned,j.RetryAt);
            if(j.Kind!="daily") continue;
            var date=Json.Local(now).Date.Add(TimeSpan.Parse(j.At));
            if(date<=Json.Local(now)) date=date.AddDays(1);
            long due=Math.Max(j.Earliest,new DateTimeOffset(date).ToUnixTimeSeconds());
            planned=Math.Min(planned,due);
        }
        return planned;
    }
}
}
