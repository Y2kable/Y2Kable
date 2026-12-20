using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Y2Kable.NetworkSupervisor;
internal static class Program
{
    [STAThread] static int Main(string[] args)
    {
        var index=Array.IndexOf(args,"--root");if(index<0||index+1>=args.Length)return 2;
        var state=new NetworkState(Path.GetFullPath(args[index+1]));
        try {
            if(args.Contains("--hold")){state.Request(false);return 0;}
            if(args.Contains("--enable")){state.Request(true);return 0;}
            if(args.Contains("--start"))state.Request(true);
            using var mutex=new Mutex(true,state.MutexName,out var first);if(!first)return 0;
            ApplicationConfiguration.Initialize();Application.Run(new Supervisor(state));return 0;
        } catch(Exception ex){state.Log("Controller failed: "+ex.Message);return 1;}
    }
}
internal sealed record Intent(bool Run,string Revision);
internal sealed class NetworkState(string root)
{
    public string Root=>root;
    public string Folder=>Path.Combine(root,"StartupHelper","NetworkRecovery");
    public string StatePath=>Path.Combine(Folder,"intent.json");
    public string MutexName=>"Local\\Y2Kable.NetworkRecovery."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];
    public Intent Read()=>File.Exists(StatePath)?JsonSerializer.Deserialize<Intent>(File.ReadAllText(StatePath))??throw new IOException("Network recovery intent is invalid."):new(false,"");
    public void Request(bool run){Directory.CreateDirectory(Folder);var temp=StatePath+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(new Intent(run,Guid.NewGuid().ToString("N"))));File.Move(temp,StatePath,true);Log(run?"Start requested.":"Intentional stop requested.");}
    public void Log(string message){Directory.CreateDirectory(Folder);var path=Path.Combine(Folder,"recovery.log");if(File.Exists(path)&&new FileInfo(path).Length>1048576)File.Move(path,path+".old",true);File.AppendAllText(path,$"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");}
}
internal interface IServiceHost { bool IsRunning(); void Start(); }
internal sealed class ServiceRecovery(IServiceHost host,Action<string> log)
{
    DateTimeOffset? retryAt,healthyAt;int failures;bool wasRunning;
    public void Reset(){retryAt=healthyAt=null;failures=0;wasRunning=false;}
    public void Tick(DateTimeOffset now,bool run)
    {
        if(!run){Reset();return;}
        if(host.IsRunning()){
            if(!wasRunning)log("Running.");wasRunning=true;retryAt=null;healthyAt??=now;
            if(now-healthyAt>=TimeSpan.FromSeconds(60))failures=0;return;
        }
        if(wasRunning)log("Unexpected exit detected.");wasRunning=false;healthyAt=null;
        if(retryAt is null){retryAt=now.AddSeconds(Math.Min(300,10*Math.Pow(2,Math.Min(failures,5))));log("Absent; recovery scheduled.");return;}
        if(now<retryAt)return;
        failures++;retryAt=null;
        try{host.Start();log("Restart requested.");}catch(Exception ex){log("Restart failed: "+ex.Message);}
    }
}
internal sealed class ServiceHost(string root,bool portal):IServiceHost
{
    (string Executable,string[] Arguments) Config()
    {
        using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,portal?"portal-service.json":"server-config.json")));
        var exe=json.RootElement.GetProperty(portal?"Executable":"HouseholdServerExecutable").GetString()!;
        var arguments=portal?new[]{"--viewer-config",json.RootElement.GetProperty("Configuration").GetString()!}:Array.Empty<string>();
        if(!Path.IsPathFullyQualified(exe)||!File.Exists(exe))throw new IOException("Service executable missing.");
        if(portal&&(!Path.IsPathFullyQualified(arguments[1])||!File.Exists(arguments[1])))throw new IOException("Portal configuration missing.");
        return(exe,arguments);
    }
    public bool IsRunning()
    {
        var c=Config();bool found=false;
        foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(c.Executable)))using(process){
            try{if(string.Equals(process.MainModule?.FileName,c.Executable,StringComparison.OrdinalIgnoreCase))found=true;}
            catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){throw new IOException("Cannot identify existing service; refusing to start a duplicate.");}
        }
        return found;
    }
    public void Start(){if(IsRunning())return;var c=Config();var start=new ProcessStartInfo(c.Executable){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(c.Executable)!};foreach(var arg in c.Arguments)start.ArgumentList.Add(arg);using var p=Process.Start(start)??throw new IOException("Service did not start.");}
}
internal sealed class Supervisor:ApplicationContext
{
    [DllImport("user32.dll")]static extern int GetSystemMetrics(int index);
    readonly System.Windows.Forms.Timer timer=new(){Interval=2000};
    readonly ShutdownWindow shutdown=new();readonly NetworkState state;readonly ServiceRecovery household,portal;string revision="",lastError="";
    public Supervisor(NetworkState state){this.state=state;household=new(new ServiceHost(state.Root,false),m=>state.Log("Household: "+m));portal=new(new ServiceHost(state.Root,true),m=>state.Log("Portal: "+m));timer.Tick+=(_,_)=>Tick();timer.Start();Tick();}
    void Tick()
    {
        if(shutdown.Ending||GetSystemMetrics(0x2000)!=0)return;
        using var gate=new Mutex(false,"Local\\Y2Kable-Startup");bool entered=false;
        try{
            try{entered=gate.WaitOne(0);}catch(AbandonedMutexException){entered=true;}if(!entered)return;
            var intent=state.Read();if(intent.Revision!=revision){revision=intent.Revision;household.Reset();portal.Reset();}
            // Isolated checks: one failed service/configuration never blocks the other.
            foreach(var service in new[]{household,portal})try{service.Tick(DateTimeOffset.UtcNow,intent.Run);}catch(Exception ex){if(lastError!=ex.Message){lastError=ex.Message;state.Log("Check failed: "+ex.Message);}}
        }catch(Exception ex){if(lastError!=ex.Message){lastError=ex.Message;state.Log("Recovery paused: "+ex.Message);}}
        finally{if(entered)gate.ReleaseMutex();}
    }
    protected override void ExitThreadCore(){timer.Stop();shutdown.DestroyHandle();base.ExitThreadCore();}
    sealed class ShutdownWindow:NativeWindow
    {
        public bool Ending;
        public ShutdownWindow(){CreateHandle(new CreateParams{Caption="Y2Kable network recovery shutdown listener"});}
        protected override void WndProc(ref Message m){if(m.Msg==0x11){Ending=true;m.Result=1;return;}if(m.Msg==0x16)Ending=m.WParam!=0;base.WndProc(ref m);}
    }
}
