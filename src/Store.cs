using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CodexPilot {
// Windows 10/11 supplies the SQLite engine. All access stays on the UI dispatcher.
internal sealed class Store : IDisposable {
    const string Lib="winsqlite3.dll";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int sqlite3_open16(string path,out IntPtr db);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int size,out IntPtr stmt,IntPtr tail);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int sqlite3_bind_text16(IntPtr stmt,int index,string value,int size,IntPtr copy);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int index);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr stmt,int index);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    IntPtr db;
    string previous="";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] file,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
    public long LastSample() {
        long t=0;Run("SELECT max(t) FROM samples",null,s=>t=sqlite3_column_int64(s,0));return t;
    }
    public Store(string path,bool readOnly=false) {
        if(readOnly) {
            Check(sqlite3_open_v2(System.Text.Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero));
            Check(sqlite3_busy_timeout(db,2500));return;
        }
        Check(sqlite3_open16(path,out db));
        Run("CREATE TABLE IF NOT EXISTS config(id INTEGER PRIMARY KEY, data TEXT)");
        Run("CREATE TABLE IF NOT EXISTS samples(t INTEGER PRIMARY KEY, five INTEGER, week INTEGER)");
        bool hasInterval=false,hasReset=false;
        Run("PRAGMA table_info(samples)",null,s=>{
            string col=Marshal.PtrToStringUni(sqlite3_column_text16(s,1));
            if(col=="period") hasInterval=true;
            if(col=="reset_at") hasReset=true;
        });
        if(!hasInterval) Run("ALTER TABLE samples ADD COLUMN period INTEGER NOT NULL DEFAULT 30");
        if(!hasReset) Run("ALTER TABLE samples ADD COLUMN reset_at INTEGER NOT NULL DEFAULT 0");
        Run("CREATE TABLE IF NOT EXISTS history(t INTEGER, message TEXT, sent INTEGER)");
        Run("DELETE FROM history WHERE t<"+(Json.Now-8*86400));
        Run("DELETE FROM samples WHERE t<"+(Json.Now-8*86400));
    }
    void Check(int rc) {
        if(rc!=0) throw new IOException("本地数据库错误  "+Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
    }
    void Run(string sql,string value=null,Action<IntPtr> read=null) {
        IntPtr s;
        Check(sqlite3_prepare16_v2(db,sql,-1,out s,IntPtr.Zero));
        try {
            if(value!=null) Check(sqlite3_bind_text16(s,1,value,-1,new IntPtr(-1)));
            int rc;
            while((rc=sqlite3_step(s))==100) if(read!=null) read(s);
            if(rc!=101) Check(rc);
        } finally {sqlite3_finalize(s);}
    }
    public State Load() {
        State result=null;
        Run("SELECT data FROM config WHERE id=1",null,s=> {
            previous=Marshal.PtrToStringUni(sqlite3_column_text16(s,0));
            result=Json.Codec().Deserialize<State>(previous);
        });
        return result??State.New();
    }
    public void Save(State state) {
        var value=Json.Codec().Serialize(state);
        if(value==previous) return;
        Run("INSERT OR REPLACE INTO config VALUES(1,?)",value);
        previous=value;
    }
    public void Sample(Quota q,int interval=30) {
        Run(String.Format("INSERT OR REPLACE INTO samples(t,five,week,period,reset_at) VALUES({0},{1},{2},{3},{4})",Json.Now,q.Five,q.Week,interval,q.Reset));
        Run("DELETE FROM samples WHERE t<"+(Json.Now-8*86400));
    }
    public List<PointData> Read(long from) {
        var rows=new List<PointData>();
        Run("SELECT t,five,week,period,reset_at FROM samples WHERE t>="+from+" ORDER BY t",null,s=>rows.Add(new PointData{
            T=sqlite3_column_int64(s,0), Five=(int)sqlite3_column_int64(s,1), Week=(int)sqlite3_column_int64(s,2), Interval=(int)sqlite3_column_int64(s,3),Reset=sqlite3_column_int64(s,4)}));
        return rows;
    }
    public void Log(string text,bool sent=false) {
        Run("INSERT INTO history VALUES("+Json.Now+",?,"+(sent?1:0)+")",text);
        Run("DELETE FROM history WHERE t<"+(Json.Now-8*86400));
    }
    public long Count(long from) {
        long n=0;
        Run("SELECT sum(sent) FROM history WHERE t>="+from,null,s=>n=sqlite3_column_int64(s,0));
        return n;
    }
    public string Logs() {
        var lines=new List<string>();
        Run("SELECT t,message FROM history ORDER BY rowid DESC LIMIT 250",null,s=>
            lines.Add(Json.Local(sqlite3_column_int64(s,0)).ToString("MM-dd  HH:mm:ss")+"    "+Marshal.PtrToStringUni(sqlite3_column_text16(s,1))));
        return String.Join(Environment.NewLine,lines);
    }
    public void Dispose() { if(db!=IntPtr.Zero) sqlite3_close(db); db=IntPtr.Zero; }
}
}
