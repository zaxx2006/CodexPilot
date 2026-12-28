using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace CodexPilot {
internal partial class MainView {
    Job stopHelloOwner;
    CancellationTokenSource stopHelloCancellation;

    void ApplyStopDeadlines() {
        var due=state.ExpireStops(Json.Now);
        if(due.Count==0) return;
        foreach(var job in due) {
            RequestStop(job);
            if(!job.Running) job.Status="已到停止时间";
            db.Log(job.Name+" · 到达停止时间，已停用续跑");
        }
        Change();
    }

    bool TryStartStopHello(Quota current,long now) {
        if(state.Paused || closing) return false;
        if(stopHelloOwner!=null) return true;
        if(current.Five!=100 || !current.Allowed || state.Review!=null) return false;
        var owner=state.Jobs.Where(j=>j.StopRule!=null && j.StopRule.Phase==StopPhase.Waiting && j.StopRule.RetryAt<=now &&
            !state.Jobs.Any(r=>r.Running && r.Thread==j.Thread)).OrderBy(j=>j.StopRule.At).FirstOrDefault();
        if(owner==null) return false;
        RunStopHello(owner);
        return true;
    }

    async void RunStopHello(Job owner) {
        var rule=owner.StopRule;
        var hello=new Job{Kind="full"};
        var stop=new CancellationTokenSource();
        stopHelloOwner=owner;stopHelloCancellation=stop;
        string uncertainTurn=owner.ReviewRequired?(owner.Evidence==null?"":owner.Evidence.Turn):null;
        var result=await Task.Run(()=>Worker.Run(hello,q=>win.Dispatcher.Invoke(new Func<bool>(()=>{
            if(closing || state.Paused || stop.IsCancellationRequested || q.Five!=100 || !q.Allowed ||
                rule.Phase!=StopPhase.Waiting || owner.StopRule!=rule || !state.Jobs.Contains(owner) || state.Review!=null) return false;
            rule.Phase=StopPhase.Claimed;rule.Detail="正在发送 Hello";
            state.Claim(hello,q,Json.Now);
            db.Save(state);Table();
            return true;
        })),id=>win.Dispatcher.Invoke(new Action(()=>{
            if(closing) return;
            rule.Phase=StopPhase.Sent;rule.Detail="Hello 已发送，规则已结束";
            db.Log(owner.Name+" · 定时停止后已发送 Hello · 新对话 "+id,true);
            db.Save(state);Table();
        })),stop.Token,stoppedThread:owner.Thread,uncertainTurn:uncertainTurn));
        stopHelloOwner=null;stopHelloCancellation=null;stop.Dispose();
        if(closing) return;
        if(rule.Phase==StopPhase.Sent) {
            if(state.Review!=null && state.Review.Id==hello.Id) state.Review.Due=Json.Now;
        } else if(rule.Phase==StopPhase.Claimed) {
            rule.Phase=StopPhase.Review;rule.Detail="Hello 发送结果待核对";
            if(state.Review!=null && state.Review.Id==hello.Id) {state.Review=null;state.Unconfirmed=true;}
            db.Log(owner.Name+" · "+rule.Detail+" · "+result.Message);
        } else {
            rule.RetryAt=Json.Now+(result.Wait?30:60);
            if(rule.Detail!=result.Message) {
                rule.Detail=result.Message;db.Log(owner.Name+" · 定时停止后等待 Hello · "+rule.Detail);
            }
        }
        Change();
    }

    internal static bool TryStopTime(DateTime date,string text,long now,out long at) {
        at=0;
        DateTime time;
        if(!DateTime.TryParseExact(text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out time)) return false;
        var local=DateTime.SpecifyKind(date.Date+time.TimeOfDay,DateTimeKind.Unspecified);
        var zone=TimeZoneInfo.Local;
        if(zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return false;
        try {at=new DateTimeOffset(local,zone.GetUtcOffset(local)).ToUnixTimeSeconds();}
        catch(ArgumentException) {return false;}
        return at>now;
    }

    void EditStopRule(Job job) {
        if(!job.CanScheduleStop || stopHelloOwner==job) return;
        var original=job.StopRule;
        bool canSet=original==null || original.Phase==StopPhase.Scheduled;
        var panel=new StackPanel{Margin=new Thickness(22,14,22,17)};
        var dialog=new Window{Owner=win,Title="定时停止",FontFamily=win.FontFamily,FontSize=14,Foreground=win.Foreground,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,Width=430,
            SizeToContent=SizeToContent.Height,Content=panel,Background=System.Windows.Media.Brushes.White};
        panel.Children.Add(new TextBlock{Text=job.Name,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text="到点停用这条续跑。原对话停止后，等 5 小时额度满额，发送一次 Hello。",
            Foreground=Brush("#52667B"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,12)});
        var initial=original==null?DateTime.Today.AddDays(1).AddHours(8):Json.Local(original.At);
        var date=new DatePicker{SelectedDate=initial.Date,DisplayDate=initial.Date,Width=153};
        var time=new TextBox{Text=initial.ToString("HH:mm"),Width=66,Margin=new Thickness(9,0,0,0),Padding=new Thickness(5,3,5,3)};
        if(canSet) {
            panel.Children.Add(new TextBlock{Text="停止时间（本地时间，24 小时制）",Margin=new Thickness(0,0,0,5)});
            var fields=new StackPanel{Orientation=Orientation.Horizontal};
            fields.Children.Add(date);fields.Children.Add(time);panel.Children.Add(fields);
        } else {
            panel.Children.Add(new TextBlock{Text=initial.ToString("yyyy-MM-dd HH:mm")+"  ·  "+original.Detail,
                TextWrapping=TextWrapping.Wrap});
        }
        var error=new TextBlock{Foreground=Brush("#A65328"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)};
        panel.Children.Add(error);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        panel.Children.Add(buttons);
        if(original!=null) ActionButton(buttons,"移除规则",()=>{
            if(stopHelloOwner==job || job.StopRule!=original) {error.Text="规则正在处理，请稍后再试。";return;}
            job.StopRule=null;db.Log(job.Name+" · 已移除定时停止规则");Change();dialog.DialogResult=true;
        },true).Style=(Style)win.FindResource(typeof(Button));
        var cancel=new Button{Content=canSet?"取消":"关闭",IsCancel=true,Style=(Style)win.FindResource(typeof(Button))};
        buttons.Children.Add(cancel);
        if(canSet) {
            var save=ActionButton(buttons,"保存",()=>{
                long at;
                if(!date.SelectedDate.HasValue || !TryStopTime(date.SelectedDate.Value,time.Text,Json.Now,out at)) {
                    error.Text="请选择未来的日期，时间用 HH:mm 格式。";return;
                }
                if(!state.Jobs.Contains(job) || stopHelloOwner==job || job.StopRule!=original ||
                    (original!=null && original.Phase!=StopPhase.Scheduled)) {error.Text="规则状态已变化，请关闭后重新设置。";return;}
                job.StopRule=new StopRule{At=at};
                db.Log(job.Name+" · 已设定定时停止 "+Json.Local(at).ToString("yyyy-MM-dd HH:mm"));
                Change();dialog.DialogResult=true;
            },true);
            save.IsDefault=true;save.Style=(Style)win.FindResource("Primary");
        }
        dialog.ShowDialog();
    }
}
}
