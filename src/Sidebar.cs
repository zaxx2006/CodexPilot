using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexPilot {
// Project metadata belongs to Codex Desktop. Only resolve threads returned for
// the current account, and never copy the global state file into our database.
internal sealed class Sidebar {
    readonly Dictionary<string,string> names=new Dictionary<string,string>();
    readonly Dictionary<string,string> aliases=new Dictionary<string,string>();
    readonly Dictionary<string,string> roots=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> assignments=new Dictionary<string,string>();
    readonly List<string> projects=new List<string>(), pins=new List<string>();
    readonly HashSet<string> unassigned=new HashSet<string>();
    public bool Available {get;private set;}
    static IEnumerable<string> Strings(Map root,string key) {
        return (root.Get(key) as object[] ?? new object[0]).OfType<string>().Where(x=>x!="");
    }
    static string Normalize(string raw) {
        return (raw??"").Replace('/','\\').TrimEnd('\\');
    }
    public static Sidebar Read() {
        try {
            var home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(home)) home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            using(var file=new FileStream(Path.Combine(home,".codex-global-state.json"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var text=new StreamReader(file)) return Parse(Json.Codec().DeserializeObject(text.ReadToEnd()) as Map);
        } catch {return new Sidebar();}
    }
    public static Sidebar Parse(Map d) {
        var b=new Sidebar();
        foreach(var pair in d.Obj("local-projects")??new Map()) {
            var value=pair.Value as Map;
            if(value==null || value.Str("name")=="") continue;
            b.names[pair.Key]=value.Str("name");
            foreach(string path in Strings(value,"rootPaths")) b.roots[Normalize(path)]=pair.Key;
        }
        foreach(var host in (d.Obj("app-server-project-id-by-legacy-project-id-by-host")??new Map()).Values.OfType<Map>())
            foreach(var p in host) if(b.names.ContainsKey(p.Key) && p.Value is string) b.aliases[(string)p.Value]=p.Key;
        foreach(var p in d.Obj("thread-project-assignments")??new Map()) {
            string id=(p.Value as Map).Str("projectId");
            if(id!="") b.assignments[p.Key]=id;
        }
        b.projects.AddRange(Strings(d,"pinned-project-ids").Concat(Strings(d,"project-order")).Concat(b.names.Keys).Distinct());
        b.pins.AddRange(Strings(d,"pinned-thread-ids").Distinct());
        b.unassigned.UnionWith(Strings(d,"projectless-thread-ids"));
        b.Available=b.names.Count>0 || b.pins.Count>0 || b.unassigned.Count>0;
        return b;
    }
    public IEnumerable<string> Extras() {
        return pins.Concat(assignments.Keys).Distinct().Where(x=>{Guid g;return Guid.TryParse(x,out g);});
    }
    public void Resolve(Conversation c) {
        string id=c.ProjectId,legacy,assigned;
        if(aliases.TryGetValue(id,out legacy)) id=legacy;
        if(!names.ContainsKey(id) && assignments.TryGetValue(c.Id,out assigned))
            id=aliases.TryGetValue(assigned,out legacy)?legacy:assigned;
        if(!names.ContainsKey(id) && !unassigned.Contains(c.Id)) {
            var path=Normalize(c.Directory);
            var folder=roots.Keys.Where(x=>x!="" && (path+"\\").StartsWith(x+"\\",StringComparison.OrdinalIgnoreCase))
                                 .OrderByDescending(x=>x.Length).FirstOrDefault();
            if(folder!=null) id=roots[folder];
        }
        string title;
        if(names.TryGetValue(id,out title)) c.Project=title;
        c.Pin=pins.IndexOf(c.Id);
        c.Group=c.Pin>=0?"@pins":names.ContainsKey(id)?id:"@other";
        c.GroupLabel=c.Pin>=0?"置顶":c.Group=="@other"?"最近":c.Project;
        c.GroupOrder=c.Pin>=0?-1:c.Group=="@other"?int.MaxValue:projects.IndexOf(id);
    }
    public static IEnumerable<Conversation> Sorted(IEnumerable<Conversation> items,int mode) {
        if(mode==2) return items.OrderByDescending(x=>x.Created);
        if(mode==1) return items.OrderByDescending(x=>x.Updated);
        return items.OrderBy(x=>x.GroupOrder).ThenBy(x=>x.Pin).ThenByDescending(x=>x.Updated);
    }
    public Page Fetch(Server s,string cursor,int mode,string selected) {
        var page=Conversation.ReadPage(s,cursor,mode==2);
        if(cursor=="") {
            var ids=new List<string>();
            Guid g;
            if(Guid.TryParse(selected,out g)) ids.Add(g.ToString());
            if(mode==0) ids.AddRange(Extras());
            var missing=ids.Distinct().Except(page.Rows.Select(c=>c.Id)).Take(100).ToArray();
            if(missing.Length>0) {
                try {
                    var extra=Conversation.ReadPage(s,"",false,missing);
                    page.Rows.AddRange(extra.Rows.Where(c=>missing.Contains(c.Id)));
                } catch(RpcError) {} // Older clients can still page normally.
            }
        }
        foreach(var thread in page.Rows) Resolve(thread);
        return page;
    }
}
}
