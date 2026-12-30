using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace CodexPilot {
internal static class Desktop {
    const string Marker="CodexPilot Desktop";
    public const string ActivationEvent=@"Local\CodexPilot.Activate.v1";
    [DllImport("user32.dll")]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool AllowSetForegroundWindow(int processId);
    public static void RequestActivation(EventWaitHandle signal) {
        var owner=Pulse.Read();
        if(owner!=null && owner.Alive && owner.Pid>0) AllowSetForegroundWindow(owner.Pid);
        signal.Set();
    }
    public static RegisteredWaitHandle ListenForActivation(EventWaitHandle signal,Dispatcher dispatcher,Action restore) {
        return ThreadPool.RegisterWaitForSingleObject(signal,(state,timedOut)=>{
            if(!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(restore);
        },null,Timeout.Infinite,false);
    }
    public static bool Shortcut(string desktop,string exe) {
        if(String.IsNullOrEmpty(desktop)) return false;
        object shell=null,shortcut=null;
        try {
            string leaf=Path.GetFileNameWithoutExtension(exe);
            string path=Path.Combine(desktop,leaf+".lnk");
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            shortcut=((dynamic)shell).CreateShortcut(path);
            dynamic link=shortcut;
            if(File.Exists(path)) {
                if(String.Equals((string)link.TargetPath,exe,StringComparison.OrdinalIgnoreCase)) return true;
                if((string)link.Description!=Marker) return false;
            }
            link.TargetPath=exe;link.WorkingDirectory=Path.GetDirectoryName(exe);
            link.Description=Marker;link.Arguments="";link.IconLocation=exe+",0";link.Save();
            return File.Exists(path);
        } catch {return false;}
        finally {
            if(shortcut!=null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if(shell!=null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }
    public static bool InstallShortcut() {
        return Shortcut(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Assembly.GetExecutingAssembly().Location);
    }
}
// Session-local heartbeat. The checker can distinguish a stalled scheduler
// from a current process with a sample left over from a previous launch.
internal sealed class Pulse:IDisposable {
    static readonly string Key=@"Local\CodexPilot.Scheduler.14"+(typeof(Pulse).Assembly.GetType("CodexPilot.Tests")==null?"":".Tests");
    MemoryMappedFile map;
    MemoryMappedViewAccessor output;
    public int Pid;
    public long Stamp,Last,Next;
    public bool Failed,Paused,Busy;
    public void Start() {
        try {
            Pid=Process.GetCurrentProcess().Id;
            map=MemoryMappedFile.CreateOrOpen(Key,64);
            output=map.CreateViewAccessor();
        } catch {Dispose();}
    }
    public void Tick(long last,long next,bool failed,bool paused,bool busy) {
        if(output==null) return;
        output.Write(0,Pid);output.Write(16,last);output.Write(24,next);
        output.Write(32,failed);output.Write(33,paused);output.Write(34,busy);
        output.Write(8,Json.Now);
    }
    public static Pulse Read() {
        try {
            using(var file=MemoryMappedFile.OpenExisting(Key,MemoryMappedFileRights.Read))
            using(var input=file.CreateViewAccessor(0,64,MemoryMappedFileAccess.Read))
                return new Pulse{Pid=input.ReadInt32(0),Stamp=input.ReadInt64(8),Last=input.ReadInt64(16),
                    Next=input.ReadInt64(24),Failed=input.ReadBoolean(32),Paused=input.ReadBoolean(33),Busy=input.ReadBoolean(34)};
        } catch {return null;}
    }
    public bool Alive {get {return Stamp>0 && Json.Now>=Stamp && Json.Now-Stamp<=15;}}
    public void Dispose() {
        if(output!=null) output.Dispose();if(map!=null) map.Dispose();output=null;map=null;
    }
}
// Hold ES_SYSTEM_REQUIRED only while unattended work is active or armed.
// Never alter power plans and never block display turn-off.
internal sealed class WakeLock:IDisposable {
    internal const uint EsContinuous=0x80000000u;
    internal const uint EsSystemRequired=0x00000001u;
    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
    readonly Func<uint,uint> apply;
    bool held,failed,disposed;
    public bool Active {get {return held && !disposed;}}
    public bool Failed {get {return failed && !disposed;}}
    public WakeLock(Func<uint,uint> apply=null) {this.apply=apply??SetThreadExecutionState;}
    public bool Update(bool needed) {
        if(disposed) return false;
        if(needed==held && (!needed || !failed)) return false;
        uint previous=apply(needed?(EsContinuous|EsSystemRequired):EsContinuous);
        if(needed) {
            held=previous!=0;
            failed=!held;
        } else {
            held=false;
            failed=false;
        }
        return true;
    }
    public void Dispose() {
        if(disposed) return;
        disposed=true;
        if(held) {
            try {apply(EsContinuous);} catch {}
            held=false;
        }
        failed=false;
    }
}
}
