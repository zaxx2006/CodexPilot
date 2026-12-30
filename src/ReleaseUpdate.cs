using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Authentication;
using System.Threading.Tasks;
using System.Windows;
using Forms=System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal sealed class ReleaseUpdate {
    const string Repository="zaxx2006/CodexPilot";
    static readonly HttpClient client=CreateClient();
    public readonly string Tag;
    public string Url {get{return "https://github.com/"+Repository+"/releases/tag/"+Uri.EscapeDataString(Tag);}}

    ReleaseUpdate(string tag) {Tag=tag;}

    static HttpClient CreateClient() {
        var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,SslProtocols=SslProtocols.Tls12}) {
            Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=1024*1024
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CodexPilot");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version","2026-03-10");
        return http;
    }

    static Version Normalized(Version version) {
        return new Version(version.Major,version.Minor,Math.Max(0,version.Build),Math.Max(0,version.Revision));
    }

    public static ReleaseUpdate FromRelease(string json,Version installed) {
        var release=Json.Codec().DeserializeObject(json) as Map;
        if(!Equals(release.Get("draft"),false) || !Equals(release.Get("prerelease"),false)) return null;
        string tag=release.Get("tag_name") as string;
        if(String.IsNullOrEmpty(tag)) return null;
        string number=tag.StartsWith("v",StringComparison.OrdinalIgnoreCase)?tag.Substring(1):tag;
        Version version;
        if(!number.All(c=>c=='.' || (c>='0' && c<='9')) || !Version.TryParse(number,out version) || version.Build<0) return null;
        return Normalized(version)>Normalized(installed)?new ReleaseUpdate(tag):null;
    }

    public static async Task<ReleaseUpdate> CheckAsync(Version installed) {
        using(var response=await client.GetAsync("https://api.github.com/repos/"+Repository+"/releases/latest").ConfigureAwait(false)) {
            if(response.StatusCode==HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            var json=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return FromRelease(json,installed);
        }
    }
}

internal partial class MainView {
    long nextUpdateCheck;
    ReleaseUpdate availableUpdate;

    async void CheckForUpdate() {
        if(closing || Json.Now<nextUpdateCheck) return;
        nextUpdateCheck=Json.Now+6*3600;
        try {
            var update=await ReleaseUpdate.CheckAsync(Assembly.GetExecutingAssembly().GetName().Version);
            if(!closing) ShowAvailableUpdate(update);
        } catch(HttpRequestException) {nextUpdateCheck=Json.Now+1800;}
        catch(TaskCanceledException) {nextUpdateCheck=Json.Now+1800;}
        catch(ArgumentException) {nextUpdateCheck=Json.Now+1800;}
        catch(InvalidOperationException) {nextUpdateCheck=Json.Now+1800;}
    }

    void ShowAvailableUpdate(ReleaseUpdate update) {
        availableUpdate=update;
        var notice=Btn("ReleaseUpdate");
        notice.Visibility=update==null?Visibility.Collapsed:Visibility.Visible;
        if(update==null) return;
        notice.Content="可更新至 "+update.Tag;
        if(tray==null || state.LastUpdateNotified==update.Tag) return;
        state.LastUpdateNotified=update.Tag;
        try {db.Save(state);}
        catch(IOException) { /* Keep the reminder deduplicated for this session. */ }
        tray.ShowBalloonTip(7000,"CodexPilot 有新版","可更新至 "+update.Tag+"。点击查看 GitHub 发布页。",Forms.ToolTipIcon.Info);
    }

    void OpenUpdateRelease() {
        var update=availableUpdate;
        if(update==null) return;
        try {Process.Start(new ProcessStartInfo(update.Url){UseShellExecute=true});}
        catch(Win32Exception) {
            MessageBox.Show(win,"无法打开浏览器，请访问 "+update.Url,"CodexPilot 更新",MessageBoxButton.OK,MessageBoxImage.Information);
        }
    }
}
}
