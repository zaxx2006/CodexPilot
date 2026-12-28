using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace CodexPilot {
internal partial class MainView {
    CancellationTokenSource diagnosticCancellation;
    bool verifying;
    async void CheckContinuation() {
        if(verifying || closing) return;
        var panel=Element<DockPanel>("DiagnosticPane");
        var output=Element<TextBox>("DiagnosticText");
        panel.Visibility=Visibility.Visible;
        Btn("CloseDiagnostic").Focus();
        output.Text="正在检查调度器、额度和目标对话，最多等待 45 秒。";
        Btn("Diagnostic").IsEnabled=false;
        verifying=true;
        Schedule();
        var snapshot=Json.Codec().Deserialize<State>(Json.Codec().Serialize(state));
        var heartbeat=Pulse.Read();
        string issue=state.Paused?"已暂停调度":
            heartbeat==null || !heartbeat.Alive?"调度器无有效心跳":
            problem!=""?"最近一次额度检测失败 · "+problem:
            last<=0 || Json.Now-last>state.PollSeconds+120L?"等待一次有效的额度检测":"";
        using(var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(45))) {
            diagnosticCancellation=cancel;
            try {
                string report=await Task.Run(()=>CheckApp.Report(snapshot,issue,cancel.Token));
                if(!closing && panel.Visibility==Visibility.Visible) {
                    output.Text=state.Paused==snapshot.Paused?report:"检查期间调度状态已变更，请重新检查。\n\n"+report;
                    output.ScrollToHome();
                }
            } finally {
                diagnosticCancellation=null;
                verifying=false;
                if(!closing) {Btn("Diagnostic").IsEnabled=true;Schedule();Header();}
            }
        }
    }
    void CloseDiagnostics() {
        Element<DockPanel>("DiagnosticPane").Visibility=Visibility.Collapsed;
        if(diagnosticCancellation!=null) diagnosticCancellation.Cancel();
    }
}
}
