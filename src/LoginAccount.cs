using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CodexPilot {
internal sealed class LoginAccount {
    public string Home,Key="",Label="";
    public override string ToString() {return Label;}

    public static LoginAccount Read(Server server) {
        var result=new LoginAccount{Home=server.Home};
        var response=server.Call("account/read",new{refreshToken=false});
        var account=response.Obj("account");
        if(account.Str("type")!="chatgpt") return result;
        string email=account.Str("email").Trim(),plan=account.Str("planType");
        string identity=response.Str("userId");
        if(identity=="") identity=email.ToLowerInvariant();
        if(identity=="") return result;
        using(var hash=SHA256.Create()) result.Key=Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(identity)));
        result.Label=(email==""?"ChatGPT · "+result.Key.Substring(0,6):email)+(plan==""?"":"  ·  "+plan);
        return result;
    }
    public static LoginAccount Load(string home,CancellationToken token) {
        using(var server=new Server(token,home)) return Read(server);
    }

    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodexPilot","Accounts");
    public static IEnumerable<string> SavedHomes(string root=null) {
        root=root??Root;
        if(!Directory.Exists(root)) return Enumerable.Empty<string>();
        return Directory.GetDirectories(root).Where(path=>File.Exists(Path.Combine(path,".pilot-login")))
            .OrderBy(path=>Directory.GetCreationTimeUtc(path));
    }
    public static bool Trusted(string url) {
        Uri uri;
        return Uri.TryCreate(url,UriKind.Absolute,out uri) && uri.Scheme==Uri.UriSchemeHttps &&
            uri.IsDefaultPort && uri.UserInfo=="" &&
            (uri.Host=="auth.openai.com" || uri.Host=="chatgpt.com" || uri.Host=="auth.chatgpt.com");
    }
    public static LoginAccount Login(string home,CancellationToken token,Action<string> open) {
        using(var server=new Server(token,home)) {
            var start=server.Call("account/login/start",new{type="chatgpt"});
            string id=start.Str("loginId"),url=start.Str("authUrl");
            if(start.Str("type")!="chatgpt" || id=="" || !Trusted(url))
                throw new InvalidOperationException("未取得官方登录地址，请更新 Codex 后重试。");
            bool completed=false;
            try {
                token.ThrowIfCancellationRequested();
                open(url);
                var timer=Stopwatch.StartNew();
                while(timer.Elapsed.TotalMinutes<5) {
                    var msg=server.Event(1000);
                    var data=msg.Obj("params");
                    if(msg.Str("method")!="account/login/completed" || data.Str("loginId")!=id) continue;
                    completed=true;
                    if(!Equals(data.Get("success"),true)) throw new InvalidOperationException("授权未完成，请重新登录。");
                    break;
                }
                if(!completed) throw new TimeoutException();
            } finally {
                if(!completed) {
                    try {server.Call("account/login/cancel",new{loginId=id},2000,true);} catch {}
                }
            }
        }
        // Reopen the same home so an in-memory-only login cannot be mistaken for a saved session.
        var account=Load(home,token);
        if(account.Key=="") throw new InvalidOperationException("未能记住登录，请检查 Codex 凭据存储设置。");
        return account;
    }
    public static LoginAccount Add(CancellationToken token,Action<string> open,string root=null) {
        string home=Directory.CreateDirectory(Path.Combine(root??Root,Guid.NewGuid().ToString("N"))).FullName;
        var account=Login(home,token,open);
        File.WriteAllText(Path.Combine(home,".pilot-login"),"");
        return account;
    }
}
}
