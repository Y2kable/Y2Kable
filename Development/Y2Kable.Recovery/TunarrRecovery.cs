using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Text.Json;

namespace Y2Kable.Recovery;

internal sealed record Intent(bool Run = true, string Request = "initial", DateTimeOffset[]? Attempts = null, bool Blocked = false);
internal sealed class RecoveryStore(string root)
{
    public string Root => root;
    public string PathName => Path.Combine(root,"StartupHelper","Recovery","intent.json");
    public string MutexName => "Local\\Y2Kable.TunarrRecovery." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..16];
    public T Locked<T>(Func<T> action)
    {
        using var mutex=new Mutex(false,MutexName+".State");bool entered=false;
        try {try{entered=mutex.WaitOne(5000);}catch(AbandonedMutexException){entered=true;}if(!entered)throw new IOException("Remote startup control is busy.");return action();}
        finally{if(entered)mutex.ReleaseMutex();}
    }
    public Intent Read()
    {
        if(!File.Exists(PathName))return new();
        // A damaged intent must never be interpreted as permission to restart.
        return JsonSerializer.Deserialize<Intent>(File.ReadAllText(PathName)) ?? throw new IOException("Recovery settings are unreadable.");
    }
    public void Write(Intent value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        File.WriteAllText(PathName+".tmp",JsonSerializer.Serialize(value));
        File.Move(PathName+".tmp",PathName,true);
    }
    public void Request(bool run) => Locked(()=>{Write(new(run,Guid.NewGuid().ToString("N")));return true;});
    public void Log(string message)
    {
        var path=Path.Combine(root,"StartupHelper","Recovery","recovery.log");Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if(File.Exists(path)&&new FileInfo(path).Length>1024*1024)File.Move(path,path+".old",true);
        File.AppendAllText(path,$"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
    }
}

internal interface IServerHost
{
    bool IsRunning();
    void Start();
}

internal sealed class RecoveryEngine(RecoveryStore store,IServerHost host,Func<bool> shuttingDown)
{
    DateTimeOffset? retryAt;
    string request="",status="";
    bool wasRunning;
    public string Status => status;
    void SetStatus(string next){if(next==status)return;status=next;store.Log(next);}
    public void Tick(DateTimeOffset now)
    {
        if(shuttingDown()){SetStatus("Windows is shutting down; recovery suspended.");return;}
        store.Locked(()=>
        {
            var state=store.Read();
            if(state.Request!=request){request=state.Request;retryAt=null;}
            if(!state.Run){retryAt=null;wasRunning=false;SetStatus("Intentionally stopped; waiting for Start Tunarr.");return false;}
            if(host.IsRunning()){wasRunning=true;retryAt=null;SetStatus("Tunarr running; automatic recovery active.");return true;}
            if(wasRunning){store.Log("Tunarr exited without an intentional Stop request.");wasRunning=false;}
            if(state.Blocked){SetStatus("Recovery paused after three restart attempts in ten minutes. Use Start Tunarr to retry.");return false;}
            if(retryAt is null){retryAt=now.AddSeconds(10);SetStatus("Tunarr is absent; restart in ten seconds.");return false;}
            if(now<retryAt)return false;
            if(shuttingDown())return false;
            var attempts=(state.Attempts??[]).Where(t=>now-t<TimeSpan.FromMinutes(10)).ToArray();
            if(attempts.Length>=3){store.Write(state with{Attempts=attempts,Blocked=true});SetStatus("Recovery paused after three restart attempts in ten minutes. Use Start Tunarr to retry.");return false;}
            store.Write(state with{Attempts=[..attempts,now]});
            retryAt=now.AddSeconds(10);
            try{host.Start();SetStatus("Restart requested; checking for the Tunarr process.");}
            catch(Exception ex){SetStatus("Restart failed: "+ex.Message);}
            return true;
        });
    }
}

internal sealed class ServerHost(string root) : IServerHost
{
    record Config(string TunarrExecutable,string TunarrRoot,string TunarrBaseUrl);
    Config ReadConfig()=>JsonSerializer.Deserialize<Config>(File.ReadAllText(Path.Combine(root,"server-config.json"))) ?? throw new IOException("Installation settings missing.");
    public bool IsRunning()
    {
        var config=ReadConfig();
        var matches=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(config.TunarrExecutable));
        bool found=false;
        foreach(var p in matches)using(p)
        {
            try {if(string.Equals(p.MainModule?.FileName,config.TunarrExecutable,StringComparison.OrdinalIgnoreCase))found=true;}
            catch(InvalidOperationException){} // Already exited.
            catch(System.ComponentModel.Win32Exception){throw new IOException("Cannot identify the existing Tunarr process; no duplicate will be started.");}
        }
        return found;
    }
    public void Start()
    {
        if(IsRunning())return;
        var config=ReadConfig();
        if(!File.Exists(config.TunarrExecutable))throw new IOException("Tunarr executable missing.");
        var database=Path.Combine(config.TunarrRoot,"db.db");
        using(var file=File.Open(database,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        {
            var header=new byte[16];if(file.Read(header)!=16||System.Text.Encoding.ASCII.GetString(header)!="SQLite format 3\0")throw new IOException("Existing database unavailable; refusing to create an empty replacement.");
        }
        // A private hidden console permits the existing targeted Ctrl+C shutdown.
        var start=new ProcessStartInfo(config.TunarrExecutable){UseShellExecute=false,CreateNoWindow=false,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(config.TunarrExecutable)!};
        start.ArgumentList.Add("--database");start.ArgumentList.Add(config.TunarrRoot);
        start.ArgumentList.Add("--port");start.ArgumentList.Add(new Uri(config.TunarrBaseUrl).Port.ToString());
        using var process=Process.Start(start) ?? throw new IOException("Tunarr did not launch.");
    }
}
