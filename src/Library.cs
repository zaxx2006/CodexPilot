using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
// The cache is private to the read connection and is only accessed under its lock.
// Only display summaries are cached. Turn eligibility is always read live.
internal sealed class Library {
    public sealed class Snapshot {
        public List<Conversation> Rows=new List<Conversation>();
        public bool AllLocalAccounts;
        public long At;
        public string Next="";
        public bool Expired() {return Json.Now-At>=300;}
    }
    readonly string directory;
    string account=null,file=null;
    Snapshot snapshot;
    List<ModelInfo> models;
    long modelTime;
    public Library(string path) {directory=path;}
    static string Identity(Server server) {
        try {
            var info=server.Call("account/read",new{refreshToken=false});
            var acc=info.Obj("account");
            string who=info.Str("userId");
            if(who=="") who=acc.Str("email");
            if(who=="") return "";
            string key=who+"\n"+acc.Str("workspaceName")+"\n"+Environment.GetEnvironmentVariable("CODEX_HOME");
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","");
        } catch(RpcError) {return "";}
    }
    void Identify(Server server) {
        string current=Identity(server);
        if(account==current) return;
        account=current;models=null;snapshot=null;file=null;
        if(current=="" || directory==null) return;
        file=Path.Combine(directory,"threads-"+current+".cache");
        try {
            if(!File.Exists(file) || new FileInfo(file).Length>16777216) return;
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file),Encoding.UTF8.GetBytes(account),DataProtectionScope.CurrentUser);
            var stored=Json.Codec().Deserialize<Snapshot>(Encoding.UTF8.GetString(bytes));
            if(stored!=null && stored.AllLocalAccounts && stored.Rows!=null && stored.At<=Json.Now && Json.Now-stored.At<86400) snapshot=stored;
        } catch {snapshot=null;}
    }
    void Store() {
        if(file==null || snapshot==null) return;
        try {
            Directory.CreateDirectory(directory);
            var data=Encoding.UTF8.GetBytes(Json.Codec().Serialize(snapshot));
            if(data.Length>16000000) return;
            var encrypted=ProtectedData.Protect(data,Encoding.UTF8.GetBytes(account),DataProtectionScope.CurrentUser);
            File.WriteAllBytes(file+".tmp",encrypted);
            if(File.Exists(file)) File.Replace(file+".tmp",file,null);
            else File.Move(file+".tmp",file);
        } catch {} // The in-memory copy remains available.
    }
    public List<ModelInfo> Models(Server server,bool force=false) {
        Identify(server);
        if(force || models==null || Json.Now-modelTime>300) {
            models=ModelInfo.List(server);modelTime=Json.Now;
        }
        return models;
    }
    public Snapshot Load(Server server,string selected,bool force,bool more) {
        Identify(server);
        var old=snapshot;
        bool append=more && old!=null && old.Next!="";
        if(!force && !append && old!=null) {
            Guid id;
            if(!Guid.TryParse(selected,out id) || old.Rows.Any(c=>c.Id==selected)) return old;
        }
        var layout=Sidebar.Read();
        string token=append?old.Next:"";
        var page=layout.Fetch(server,token,0,selected);
        // Warm both sort orders once for large histories. Re-sorting never
        // sends another thread/list, even with a cold "created" selector.
        if(!append && page.Next!="") {
            try {
                var newest=Conversation.ReadPage(server,"",true);
                foreach(var row in newest.Rows) {layout.Resolve(row);page.Rows.Add(row);}
            } catch(RpcError) {}
        }
        var byId=old==null?new Dictionary<string,Conversation>():old.Rows.ToDictionary(c=>c.Id);
        var next=new Snapshot{AllLocalAccounts=true,Next=page.Next==token?"":page.Next,At=append?old.At:Json.Now};
        if(append) next.Rows.AddRange(old.Rows);
        var seen=new HashSet<string>(next.Rows.Select(c=>c.Id));
        foreach(var row in page.Rows) {
            if(!seen.Add(row.Id)) continue;
            Conversation prior;
            if(byId.TryGetValue(row.Id,out prior) && prior.Updated>0 && prior.Updated==row.Updated && prior.Preview==row.Preview && !(force && row.Id==selected))
                row.Detail=prior.Detail;
            next.Rows.Add(row);
        }
        snapshot=next;Store();return snapshot;
    }
    public string Detail(Server server,Conversation c) {
        if(c.Detail!=null) return c.Detail;
        string recent=c.ReadDetail(server);
        c.Detail=recent==""?(c.Preview==""?"暂无可用摘要。":"对话预览　"+c.Preview):recent;
        if(snapshot!=null && snapshot.Rows.Contains(c)) Store();
        return c.Detail;
    }
}
}
