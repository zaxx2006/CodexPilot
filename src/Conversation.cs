using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
internal sealed class Page {
    public List<Conversation> Rows=new List<Conversation>();
    public string Next="";
}
internal class Conversation {
    public string Id,Title,Preview,Project,When,Detail;
    public string Directory="",ProjectId="",Group="",GroupLabel="";
    public long Updated,Created;
    public int GroupOrder,Pin=-1;
    static string Compact(string raw,int max) {
        if(String.IsNullOrWhiteSpace(raw)) return "";
        // Only display excerpts of user/assistant messages. Never include tool events.
        raw=Regex.Replace(raw,@"<(environment_context|ide_opened_file|ide_selection)>[\s\S]*?</\1>"," ",RegexOptions.IgnoreCase);
        int marker=raw.IndexOf("## My request",StringComparison.OrdinalIgnoreCase);
        if(marker>=0) raw=raw.Substring(marker+13).TrimStart(':','：','\r','\n',' ');
        raw=Regex.Replace(raw,@"\s+"," ").Trim();
        return Json.Short(raw,max);
    }
    public bool Matches(string key) {
        return new[]{Title,Preview,Project,Id,Detail}.Any(x=>x!=null && x.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0);
    }
    public static Conversation From(Map t) {
        string preview=Compact(t.Str("preview"),340), title=Compact(t.Str("name"),96);
        string project=t.Str("cwd").TrimEnd('\\','/');
        int slash=project.LastIndexOfAny(new[]{'/','\\'});
        if(slash>=0) project=project.Substring(slash+1);
        long ts=t.Long("updatedAt");
        if(title=="") title=preview==""?"未命名对话":Json.Short(preview,40);
        return new Conversation{Id=t.Str("id"),Title=title,Preview=preview,Project=project,
            Directory=t.Str("cwd"),ProjectId=t.Str("projectId"),Updated=ts,Created=t.Long("createdAt"),
            When=ts>0 && ts<253402300800L?Json.Local(ts).ToString("MM/dd HH:mm"):""};
    }
    public static Page ReadPage(Server s,string cursor,bool created=false,string[] ids=null) {
        // The manual picker follows the local history across logins. Discovery.Scan
        // has its own account-scoped request for unattended monitoring.
        var args=new Map{{"limit",ids==null?60:100},{"currentAccountOnly",false},{"archived",false},{"sortKey",created?"created_at":"updated_at"},{"sortDirection","desc"},
            {"sourceKinds",new[]{"cli","vscode","appServer"}}};
        if(ids!=null) args["includedThreadIds"]=ids;
        if(!String.IsNullOrEmpty(cursor)) args["cursor"]=cursor;
        var result=s.Call("thread/list",args);
        var page=new Page {Next=result.Str("nextCursor")};
        foreach(var t in result.Rows("data")) {
            Guid id;
            if(Guid.TryParse(t.Str("id"),out id)) page.Rows.Add(From(t));
        }
        return page;
    }
    public static string Excerpt(Map history) {
        foreach(var turn in history.Rows("data")) {
            string question="",answer="";
            foreach(var item in turn.Rows("items")) {
                if(item.Str("type")=="userMessage") {
                    var raw=String.Join(" ",item.Rows("content").Where(c=>c.Str("type")=="text").Select(c=>c.Str("text")));
                    string q=Compact(raw,145);
                    if(q!="") {question=q;answer="";}
                }
                if(item.Str("type")=="agentMessage") {
                    string a=Compact(item.Str("text"),220);
                    if(a!="") answer=a;
                }
            }
            if(question!="" || answer!="") return String.Join("\n",new[]{
                question==""?"":"提问　"+question,answer==""?"":"回复　"+answer}.Where(x=>x!=""));
        }
        return "";
    }
    public string ReadDetail(Server s) {
        return Excerpt(s.Call("thread/turns/list",new{threadId=Id,limit=2,sortDirection="desc",itemsView="summary"}));
    }
}
}
