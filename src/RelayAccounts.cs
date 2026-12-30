using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace CodexPilot {
internal sealed class RelayAccounts {
    readonly ComboBox first=new ComboBox(),second=new ComboBox();
    readonly TextBlock hint=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(0,6,0,0)};
    readonly StackPanel rows=new StackPanel();
    readonly Button cancel;
    readonly RelayPlan original;
    readonly List<LoginAccount> accounts=new List<LoginAccount>();
    CancellationTokenSource pending;
    bool started,closed;
    public RelayAccounts(Window owner,Panel panel,RelayPlan plan) {
        original=plan;
        var style=(Style)owner.FindResource(typeof(Button));
        var secondary=(Style)owner.FindResource("Secondary");
        panel.Children.Add(rows);
        Row(first,"账号 1　优先续跑",style,secondary);
        Row(second,"账号 2　接力续跑",style,secondary);
        var status=new DockPanel();
        cancel=new Button{Style=style,Content="取消登录",Visibility=Visibility.Collapsed};
        cancel.Click+=(s,e)=>Cancel();
        DockPanel.SetDock(cancel,Dock.Right);status.Children.Add(cancel);
        status.Children.Add(hint);panel.Children.Add(status);
    }
    void Row(ComboBox box,string label,Style style,Style secondary) {
        rows.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,10,0,5),FontSize=13,Foreground=MainView.Brush("#52667B")});
        var row=new DockPanel();
        var login=new Button{Style=secondary,Content="登录新账号",Margin=new Thickness(6,0,0,0),Padding=new Thickness(10,4,10,4)};
        var browse=new Button{Style=style,Content="已有目录",ToolTip="选择已登录的 CODEX_HOME 目录",Padding=new Thickness(8,4,8,4)};
        login.Click+=(s,e)=>Choose(box,null);
        browse.Click+=(s,e)=>{
            using(var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="选择已登录的 Codex 目录",ShowNewFolderButton=false}) {
                if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK) Choose(box,dialog.SelectedPath);
            }
        };
        DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);
        DockPanel.SetDock(login,Dock.Right);row.Children.Add(login);
        box.MinHeight=32;box.Padding=new Thickness(6,5,4,5);box.BorderBrush=MainView.Brush("#B6C3D0");
        box.SelectionChanged+=(s,e)=>{box.ToolTip=box.SelectedItem;if(pending==null) Explain();};
        row.Children.Add(box);rows.Children.Add(row);
    }
    void Message(string text,bool warning=false) {
        hint.Text=text;hint.Foreground=MainView.Brush(warning?"#B23A24":"#52667B");
    }
    void Explain() {
        var a=first.SelectedItem as LoginAccount;
        var b=second.SelectedItem as LoginAccount;
        if(a==null || b==null) Message("选择已记住的账号，或点击「登录新账号」在浏览器授权。");
        else if(a.Key==b.Key) Message("两个位置是同一个账号，请换一个账号。",true);
        else Message("两个账号均无额度时，等任一账号恢复后继续。");
    }
    CancellationToken Begin(bool login) {
        rows.IsEnabled=false;
        cancel.Visibility=login?Visibility.Visible:Visibility.Collapsed;
        pending=new CancellationTokenSource();
        return pending.Token;
    }
    void End() {
        pending.Dispose();pending=null;
        rows.IsEnabled=true;cancel.Visibility=Visibility.Collapsed;
    }
    public void Cancel() {if(pending!=null) pending.Cancel();}
    public void Close() {closed=true;Cancel();}
    LoginAccount Include(LoginAccount item) {
        var existing=accounts.FirstOrDefault(a=>RelayPlan.SamePath(a.Home,item.Home));
        if(existing!=null) {
            if(existing.Key==item.Key) return existing;
            accounts.Remove(existing);first.Items.Remove(existing);second.Items.Remove(existing);
        }
        accounts.Add(item);first.Items.Add(item);second.Items.Add(item);
        return item;
    }
    static LoginAccount Probe(string path,CancellationToken token) {
        try {
            if(path!=null && !Directory.Exists(path)) return null;
            var item=LoginAccount.Load(path,token);
            if(item.Key=="" || !Directory.Exists(item.Home)) return null;
            if(path==null) item.Label+="  ·  当前 Codex";
            return item;
        } catch(OperationCanceledException) {throw;}
        catch(Exception) {return null;}
    }
    LoginAccount Match(string home,string key) {
        var saved=accounts.FirstOrDefault(a=>RelayPlan.SamePath(a.Home,home));
        if(key=="" || (saved!=null && saved.Key==key)) return saved;
        return accounts.FirstOrDefault(a=>a.Key==key);
    }
    public async void Start(string root=null) {
        if(started || closed) return;
        started=true;
        var token=Begin(false);
        Message("正在读取当前 Codex 和已记住的账号…");
        try {
            var paths=new List<string>{null};
            if(original!=null) {paths.Add(original.FirstHome);paths.Add(original.SecondHome);}
            paths.AddRange(LoginAccount.SavedHomes(root));
            var found=await Task.WhenAll(paths.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path=>Task.Run(()=>Probe(path,token),token)));
            if(closed) return;
            foreach(var item in found) if(item!=null) Include(item);
            if(original==null) {
                var a=accounts.FirstOrDefault();
                first.SelectedItem=a;
                if(a!=null) second.SelectedItem=accounts.FirstOrDefault(b=>b.Key!=a.Key);
            } else {
                first.SelectedItem=Match(original.FirstHome,original.FirstKey);
                second.SelectedItem=Match(original.SecondHome,original.SecondKey);
            }
            if(original!=null && (first.SelectedItem==null || second.SelectedItem==null))
                Message("原账号登录已失效或无法读取，请重新选择。",true);
            else Explain();
        } catch(OperationCanceledException) {}
        catch(Exception) {Message("读取账号失败，请检查 Codex 安装和登录目录。",true);}
        finally {End();}
    }
    async void Choose(ComboBox target,string home) {
        if(pending!=null || closed) return;
        bool login=home==null;
        var token=Begin(login);
        Message(login?"请在浏览器确认登录账号。授权完成后，这里会自动显示账号。":"正在核对目录中的账号…");
        try {
            var item=await Task.Run(()=>login?LoginAccount.Add(token,url=>{
                token.ThrowIfCancellationRequested();
                Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
            }):LoginAccount.Load(home,token),token);
            if(closed || token.IsCancellationRequested) return;
            if(item.Key=="") {Message("此目录没有可用的 ChatGPT 登录，请选择其他目录。",true);return;}
            target.SelectedItem=Include(item);
            Explain();
        } catch(OperationCanceledException) {Message("已取消登录，原选择保留。");}
        catch(TimeoutException) {Message("登录超时，请重试。",true);}
        catch(Exception) {Message("未能确认登录，请检查 Codex、网络和浏览器授权后重试。",true);}
        finally {End();}
    }
    public string Apply(RelayPlan plan) {
        if(pending!=null) return "请等待账号核对完成。";
        var a=first.SelectedItem as LoginAccount;
        var b=second.SelectedItem as LoginAccount;
        if(a==null || b==null) return "请选择两个已登录的账号。";
        if(a.Key==b.Key || RelayPlan.SamePath(a.Home,b.Home)) return "两个账号相同，请换一个账号。";
        plan.FirstHome=a.Home;plan.SecondHome=b.Home;
        plan.FirstKey=a.Key;plan.SecondKey=b.Key;
        return "";
    }
}
}
