using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CodexPilot {
public sealed class HelloReview {
    public string Id;
    public long Reset,Sent,Due;
    public int Before,Attempts;
    public string Evaluate(Quota after,long now) {
        if(after!=null && now-Sent<=300) {
            // A later reset alone could be an already running window. Require
            // its inferred five-hour start to coincide with the actual send.
            if(Before==100 && after.Reset>now && Math.Abs(after.Reset-Sent-18000)<=180 &&
                (Reset<=Sent || after.Reset>Reset+180)) return "检测到新窗口";
        }
        if(Attempts<2 && now-Sent<300) return "";
        if(after!=null && now-Sent<=300 && after.Reset==Reset && Reset>Sent)
            return "原窗口内发送";
        return "新窗口未确认";
    }
    static string Clock(long t) {return t<=0?"未知":Json.Local(t).ToString("MM/dd HH:mm:ss");}
    public string Summary(Quota after,string outcome) {
        return "Hello 核验 · "+outcome+" · 剩余 "+Before+"% → "+(after==null?"未知":after.Five+"%")+
            " · 重置 "+Clock(Reset)+" → "+Clock(after==null?0:after.Reset);
    }
}
internal sealed class WindowSpan {
    public long Start,End;
    public string Kind;
    public static List<WindowSpan> Build(IEnumerable<PointData> data,long from,long to,long now,long reset) {
        var result=new List<WindowSpan>();
        bool known=reset>now && reset-now<=18180;
        long boundary=known?reset-18000:now;
        var history=data.Where(x=>x.Reset>0 && x.Reset<=now && x.Reset>from && x.Reset>=x.T && x.Reset-x.T<=18180)
            .Select(x=>x.Reset).Distinct().OrderByDescending(x=>x);
        foreach(long end in history) {
            if(end>boundary+90 || end<=from) continue;
            result.Add(new WindowSpan{Start=end-18000,End=Math.Min(boundary,end),Kind="已结束"});
            boundary=end-18000;
        }
        result.Reverse();
        if(known) {
            result.Add(new WindowSpan{Start=reset-18000,End=reset,Kind="当前"});
            for(long start=reset;start<to;start+=18000)
                result.Add(new WindowSpan{Start=start,End=start+18000,Kind="预计"});
        }
        return result;
    }
}
internal partial class MainView {
    long timelineMinute=-1;
    void CheckHello(Quota after) {
        var review=state.Review;
        long now=Json.Now;
        if(review==null || review.Due<=0 || review.Due>now) return;
        var job=state.Jobs.FirstOrDefault(j=>j.Id==review.Id && j.Hello);
        review.Attempts++;
        string result=review.Evaluate(after,now);
        if(result=="") {review.Due=now+20;db.Save(state);return;}
        state.Unconfirmed=result=="新窗口未确认";
        if(after!=null && result=="检测到新窗口") state.LastWindow=after.Reset;
        if(job!=null) job.HelloResult=result;
        state.Review=null;
        db.Log(review.Summary(after,result));db.Save(state);
        if(after==null) Table();
    }
    void DrawWindows(Canvas c,bool reload) {
        long now=Json.Now;timelineMinute=now/60;
        long from=new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds();
        long to=new DateTimeOffset(DateTime.Today.AddDays(1)).ToUnixTimeSeconds();
        if(reload) data=db.Read(from-18000);
        long reset=quota==null?0:quota.Reset;
        var spans=WindowSpan.Build(data,from,to,now,reset);
        var current=spans.FirstOrDefault(x=>x.Kind=="当前");
        Txt("Stats").Text=current==null?"暂无有效的重置时间，等待下次检测。":
            "当前窗口预计于 "+Json.Local(reset).ToString(reset>=to?"明日 HH:mm":"HH:mm")+" 结束     虚线按连续使用推算，实际以 Codex 为准。";
        double w=c.ActualWidth-44,h=c.ActualHeight;
        if(w<60 || h<48) return;
        Func<long,double> xPos=t=>22+w*(Math.Min(to,Math.Max(from,t))-from)/(to-from);
        double mid=h*.49;
        c.Children.Add(new Line{X1=22,X2=w+22,Y1=mid,Y2=mid,Stroke=Brush("#DBE4EB"),StrokeThickness=2});
        foreach(var part in spans) {
            double x=xPos(part.Start),end=xPos(part.End);
            if(end-x<3) continue;
            bool future=part.Kind=="预计",live=part.Kind=="当前";
            var color=Brush(live?"#2566CF":future?"#90A7C1":"#218476");
            var segment=new Line{X1=x+1,X2=end-1,Y1=mid,Y2=mid,StrokeThickness=future?3:5,Stroke=color,
                ToolTip=part.Kind+"  "+Json.Local(part.Start).ToString("MM/dd HH:mm")+" – "+Json.Local(part.End).ToString("MM/dd HH:mm")};
            if(future) segment.StrokeDashArray=new DoubleCollection{2.6,1.9};
            c.Children.Add(segment);
            if(end-x>62) Caption(c,part.Kind,(x+end)/2,mid-25,true);
            if(part.Start>=from && end-x>54) Caption(c,Json.Local(part.Start).ToString("HH:mm"),x,mid+7,true);
        }
        if(!spans.Any(x=>x.Start>=from && xPos(x.Start)<73)) Caption(c,"00:00",22,mid+7,true);
        if(!spans.Any(x=>x.Start<to && xPos(x.Start)>w-30 && xPos(x.End)-xPos(x.Start)>54)) Caption(c,"24:00",w+22,mid+7,true);
        var dot=new Ellipse{Fill=Brush("#174DB2"),Stroke=Brush("#FFFFFF"),StrokeThickness=2,Width=12,Height=12,
            ToolTip="现在  "+DateTime.Now.ToString("HH:mm")};
        Canvas.SetLeft(dot,xPos(now)-6);Canvas.SetTop(dot,mid-6);c.Children.Add(dot);
    }
}
}
