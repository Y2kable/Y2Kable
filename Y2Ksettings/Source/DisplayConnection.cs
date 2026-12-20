using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal sealed record ConnectionAdapter(string Device,string Key,uint Flags,string[] Monitors);
internal sealed record ConnectionState(string Device,string Key,string Mode,bool Primary);
internal sealed record ConnectionLayout(string Device,string Key,string Monitor,byte[] Mode,bool Primary);
internal sealed record ConnectionJob(int Version,DisplayIdentity Identity,string Name,string Device,string Key,string Monitor,
    byte[] Mode,ConnectionState[] Before,string Token,int Owner,long OwnerStart){public ConnectionLayout[]? Layout {get;init;}};

internal interface IConnectionDriver
{
    ConnectionAdapter[] All();
    byte[] ReadMode(string device,int index);
    int Change(string device,byte[]? mode,bool test=false);
    void Settle();
    void ApplyLayout(ConnectionLayout[] layout) => throw new NotSupportedException("Layout restore is unavailable.");
}

// Only the documented Windows selected-display attachment API is used here.
// Main-display handoff stages the saved layout in the current-user Windows display
// configuration. Recovery restores that layout; no DDC or private GPU commands.
internal sealed class WindowsConnectionDriver : IConnectionDriver
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Device {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Key;
    }
    [DllImport("user32.dll",EntryPoint="EnumDisplayDevicesW",ExactSpelling=true,CharSet=CharSet.Unicode)] static extern bool Enum(string? name,uint index,ref Device device,uint flags);
    [DllImport("user32.dll",EntryPoint="EnumDisplaySettingsW",ExactSpelling=true,CharSet=CharSet.Unicode)] static extern bool Mode(string name,int index,[In,Out]byte[] mode);
    [DllImport("user32.dll",EntryPoint="ChangeDisplaySettingsExW",ExactSpelling=true,CharSet=CharSet.Unicode)] static extern int Apply(string name,[In]byte[]? mode,IntPtr window,uint flags,IntPtr parameters);
    static IEnumerable<Device> Devices(string? parent) {
        for(uint i=0;;i++){var d=new Device{Size=Marshal.SizeOf<Device>()};if(!Enum(parent,i,ref d,0))yield break;yield return d;}
    }
    public ConnectionAdapter[] All()=>Devices(null).Where(d=>(d.Flags&8)==0).Select(d=>new ConnectionAdapter(d.Name,d.Key,d.Flags,Devices(d.Name).Select(m=>m.Id).ToArray())).ToArray();
    public byte[] ReadMode(string device,int index) {
        var b=new byte[220];BitConverter.GetBytes((ushort)220).CopyTo(b,68);
        if(!Mode(device,index,b))throw new IOException("Windows could not read the display configuration.");
        if(BitConverter.ToUInt16(b,70)!=0)throw new InvalidOperationException("This driver needs extra configuration data that this version cannot safely restore.");
        return b;
    }
    public int Change(string device,byte[]? mode,bool test=false) {
        if(AppPaths.Testing)throw new InvalidOperationException("Display writes are disabled in tests.");
        if(string.IsNullOrWhiteSpace(device))throw new InvalidOperationException("An exact selected display is required.");
        return Apply(device,mode,IntPtr.Zero,test?2u:0u,IntPtr.Zero);
    }
    public void ApplyLayout(ConnectionLayout[] layout) {
        if(AppPaths.Testing)throw new InvalidOperationException("Display writes are disabled in tests.");
        foreach(var item in layout.OrderByDescending(x=>x.Primary)) {
            var code=Apply(item.Device,item.Mode,IntPtr.Zero,0x10000001u|(item.Primary?16u:0u),IntPtr.Zero);
            if(code!=0)throw new IOException("Windows rejected staging the display layout ("+code+"). Recovery is saved.");
        }
        var result=Apply(null!,null,IntPtr.Zero,0,IntPtr.Zero);
        if(result!=0)throw new IOException("Windows rejected applying the display layout ("+result+"). Recovery is saved.");
        Settle();
    }
    public void Settle()=>Thread.Sleep(800);
}

internal static class ConnectionEngine
{
    static readonly int[] fields={76,80,84,88,168,172,176,180,184};
    internal static string Summary(byte[] b) {
        if(b.Length!=220)throw new InvalidDataException("Invalid saved display mode.");
        return string.Join(",",fields.Select(at=>BitConverter.ToUInt32(b,at)));
    }
    internal static bool SameRegistryMode(byte[] a,byte[] b) {
        Summary(a);Summary(b);
        // Live DEFAULT versus registry STRETCH is normal on some drivers.
        // Exact live scaling is still checked after reconnection.
        return fields.Where(at=>at!=88).All(at=>BitConverter.ToUInt32(a,at)==BitConverter.ToUInt32(b,at));
    }
    internal static ConnectionState[] Snapshot(IConnectionDriver driver)=>driver.All().Where(d=>(d.Flags&1)!=0)
        .OrderBy(d=>d.Device).Select(d=>new ConnectionState(d.Device,d.Key,Summary(driver.ReadMode(d.Device,-1)),(d.Flags&4)!=0)).ToArray();
    internal static byte[] Off(byte[] mode) {
        Summary(mode);var b=(byte[])mode.Clone();BitConverter.GetBytes(0x180020u).CopyTo(b,72);
        BitConverter.GetBytes(0u).CopyTo(b,172);BitConverter.GetBytes(0u).CopyTo(b,176);return b;
    }
    internal static ConnectionAdapter Verify(IConnectionDriver driver,ConnectionJob j) {
        if(j.Version!=1 || string.IsNullOrWhiteSpace(j.Monitor))throw new InvalidDataException("Unrecognized display recovery record.");
        Summary(j.Mode);
        var matches=driver.All().Where(d=>d.Device==j.Device&&d.Key==j.Key).ToArray();
        if(matches.Length!=1)throw new InvalidOperationException("The saved display connection is unavailable. Reconnect its cable to the original port, then press Wake. No other display was changed.");
        var a=matches[0];
        if(a.Monitors.Length>1 || (a.Monitors.Length==1&&a.Monitors[0]!=j.Monitor) || ((a.Flags&1)!=0&&a.Monitors.Length==0))
            throw new InvalidOperationException("The monitor on this connection changed or is ambiguous. No command was sent.");
        return a;
    }
    internal static ConnectionJob Prepare(IConnectionDriver driver,MonitorTarget target,int owner,long ownerStart) {
        var all=driver.All();var matches=all.Where(d=>d.Device==target.Device&&(d.Flags&1)!=0).ToArray();
        if(matches.Length!=1)throw new InvalidOperationException("Refresh and select an active display.");
        var a=matches[0];
        if(all.Count(d=>(d.Flags&1)!=0)<2)throw new InvalidOperationException("Keep one display connected so you can use Wake. The only active display cannot be disconnected.");

        if(a.Monitors.Length!=1 || string.IsNullOrWhiteSpace(a.Monitors[0]))throw new InvalidOperationException("Choose one independently extended display. Mirrored or ambiguous outputs cannot be disconnected separately.");
        var mode=driver.ReadMode(a.Device,-1);
        if(all.Where(d=>(d.Flags&1)!=0&&d.Device!=a.Device).Select(d=>driver.ReadMode(d.Device,-1))
            .Any(b=>BitConverter.ToInt32(b,76)==BitConverter.ToInt32(mode,76)&&BitConverter.ToInt32(b,80)==BitConverter.ToInt32(mode,80)))
            throw new InvalidOperationException("These displays share a desktop position. Use Extend rather than Duplicate in Windows before disconnecting one display.");
        if(!SameRegistryMode(mode,driver.ReadMode(a.Device,-2)))throw new InvalidOperationException("This display's current resolution or position differs from its saved Windows configuration. Save the desired layout in Windows Display settings first. Nothing was changed.");
        if((a.Flags&4)!=0) {
            var layout=all.Where(d=>(d.Flags&1)!=0).Select(d=>{
                if(d.Monitors.Length!=1)throw new InvalidOperationException("Use independently extended displays before main-display standby.");
                var current=driver.ReadMode(d.Device,-1);
                if(!SameRegistryMode(current,driver.ReadMode(d.Device,-2)))throw new InvalidOperationException("Save the current display layout in Windows before main-display standby.");
                return new ConnectionLayout(d.Device,d.Key,d.Monitors[0],current,(d.Flags&4)!=0);
            }).ToArray();
            if(layout.Count(d=>d.Primary)!=1)throw new InvalidOperationException("Windows reported an ambiguous main display. Refresh displays.");
            return new ConnectionJob(1,target.Identity,target.Name,a.Device,a.Key,a.Monitors[0],mode,Snapshot(driver),
                "Local\\Y2Ksettings.Connection."+Guid.NewGuid().ToString("N"),owner,ownerStart){Layout=layout};
        }
        int code=driver.Change(a.Device,Off(mode),true);
        if(code!=0)throw new InvalidOperationException("Windows rejected disconnecting this display ("+code+"). Nothing was changed.");
        return new ConnectionJob(1,target.Identity,target.Name,a.Device,a.Key,a.Monitors[0],mode,Snapshot(driver),
            "Local\\Y2Ksettings.Connection."+Guid.NewGuid().ToString("N"),owner,ownerStart);
    }
    internal static void Disconnect(IConnectionDriver driver,ConnectionJob j) {
        Verify(driver,j);
        if(!Snapshot(driver).SequenceEqual(j.Before) || !SameRegistryMode(j.Mode,driver.ReadMode(j.Device,-2)))
            throw new InvalidOperationException("The display configuration changed during preparation. Nothing was disconnected; refresh and try again.");
        if(j.Layout is not null) {
            var after=StandbyLayout(j);driver.ApplyLayout(after);
            if(!Snapshot(driver).SequenceEqual(LayoutSnapshot(after)))throw new IOException("Windows did not apply the requested standby layout. Restoring the saved layout.");
            return;
        }
        int code=driver.Change(j.Device,Off(j.Mode));
        if(code!=0)throw new IOException("Windows rejected the disconnect request ("+code+").");
        driver.Settle();
        if((Verify(driver,j).Flags&1)!=0)throw new IOException("Windows still reports the selected display as connected.");
        if(!Snapshot(driver).SequenceEqual(j.Before.Where(s=>s.Device!=j.Device)))
            throw new IOException("Windows changed another display's configuration. The selected display will be reconnected; other displays will not be rewritten.");
    }
    internal static ConnectionLayout[] StandbyLayout(ConnectionJob j) {
        var layout=j.Layout??throw new InvalidOperationException("No saved layout.");
        var next=layout.First(x=>x.Device!=j.Device);
        var dx=BitConverter.ToInt32(next.Mode,76);var dy=BitConverter.ToInt32(next.Mode,80);
        return layout.Select(x=>{
            var mode=(byte[])x.Mode.Clone();
            BitConverter.GetBytes(BitConverter.ToUInt32(mode,72)|0x20u).CopyTo(mode,72);
            BitConverter.GetBytes(BitConverter.ToInt32(mode,76)-dx).CopyTo(mode,76);
            BitConverter.GetBytes(BitConverter.ToInt32(mode,80)-dy).CopyTo(mode,80);
            return x with{Mode=x.Device==j.Device?Off(mode):mode,Primary=x.Device==next.Device};
        }).ToArray();
    }
    internal static ConnectionState[] LayoutSnapshot(ConnectionLayout[] layout)=>layout.Where(x=>BitConverter.ToInt32(x.Mode,172)>0&&BitConverter.ToInt32(x.Mode,176)>0).OrderBy(x=>x.Device).Select(x=>new ConnectionState(x.Device,x.Key,Summary(x.Mode),x.Primary)).ToArray();
    internal static string Restore(IConnectionDriver driver,ConnectionJob j) {
        var a=Verify(driver,j);
        if(j.Layout is not null) {
            var all=driver.All();
            foreach(var item in j.Layout) {
                var found=all.SingleOrDefault(x=>x.Device==item.Device&&x.Key==item.Key);
                if(found is null||found.Monitors.Length>1||(found.Monitors.Length==1&&found.Monitors[0]!=item.Monitor))throw new IOException("A saved display was removed or replaced. Recovery is retained; reconnect the original displays.");
            }
            if(all.Any(x=>(x.Flags&1)!=0&&!j.Layout.Any(y=>y.Device==x.Device)))throw new IOException("An additional display is active. Recovery is retained to avoid replacing a new layout.");
            // Reapply even after a partial staging failure, to restore registry and live state together.
            driver.ApplyLayout(j.Layout);
            if(!Snapshot(driver).SequenceEqual(j.Before))throw new IOException("The original layout did not fully return. Recovery is retained; retry Wake all displays.");
            return "Restored displays, resolutions, positions and the original main display.";
        }
        // An external tool/user may have reconnected it with a new mode: preserve it.
        if((a.Flags&1)!=0)return "Display is already connected. Its current settings were left in place.";
        if(!SameRegistryMode(j.Mode,driver.ReadMode(j.Device,-2)))
            throw new InvalidOperationException("The saved Windows resolution or position changed while this display was disconnected. Recovery is retained; use Windows Display settings to reconnect it with your preferred layout.");
        var others=Snapshot(driver);
        // A null display mode restores just this device from its saved Windows configuration.
        int code=driver.Change(j.Device,null);
        if(code!=0)throw new IOException("Windows could not reconnect the selected display ("+code+"). Recovery is saved; you can retry Wake.");
        driver.Settle();
        if((Verify(driver,j).Flags&1)==0)throw new IOException("Windows still reports this display as disconnected. Recovery is saved; retry Wake.");
        if(Summary(driver.ReadMode(j.Device,-1))!=Summary(j.Mode))
            throw new IOException("The display reconnected, but its resolution, refresh rate, scaling or position differs from the saved state. Check Windows Display settings; no further changes were attempted.");
        if(!Snapshot(driver).Where(s=>s.Device!=j.Device).SequenceEqual(others))
            throw new IOException("The display reconnected, but Windows also changed another display's configuration. Check Windows Display settings; no further changes were attempted.");
        return "Reconnected with its previous resolution, refresh rate and position. Other displays are unchanged.";
    }
}

internal static class DisplayConnection
{
    static string Folder=>Path.Combine(AppPaths.Root,"DisplayConnections");
    static readonly JsonSerializerOptions json=new JsonSerializerOptions{WriteIndented=true};
    internal static ConnectionJob Load(string path)=>JsonSerializer.Deserialize<ConnectionJob>(File.ReadAllText(path))??throw new InvalidDataException("Empty display recovery record.");
    internal static IEnumerable<(string File,ConnectionJob Job)> Jobs() {
        if(!Directory.Exists(Folder))yield break;
        foreach(var file in Directory.GetFiles(Folder,"*.json"))yield return (file,Load(file));
    }
    internal static List<MonitorTarget> Available() {
        var list=Displays.All();
        foreach(var entry in Jobs())if(!list.Any(t=>t.Identity==entry.Job.Identity)) {
            var j=entry.Job;list.Add(new MonitorTarget(j.Identity,j.Device,j.Name+" (disconnected — Wake to reconnect)",
                new Rectangle(BitConverter.ToInt32(j.Mode,76),BitConverter.ToInt32(j.Mode,80),BitConverter.ToInt32(j.Mode,172),BitConverter.ToInt32(j.Mode,176))));
        }
        return list;
    }
    internal static bool Pending(DisplayIdentity id)=>Jobs().Any(e=>e.Job.Identity==id);
    internal static string Status(DisplayIdentity id) {
        var job=Jobs().FirstOrDefault(e=>e.Job.Identity==id);
        if(job.Job!=null) {
            var a=ConnectionEngine.Verify(new WindowsConnectionDriver(),job.Job);
            string error=File.Exists(job.File+".error")?" Last recovery: "+File.ReadAllText(job.File+".error"):"";
            return ((a.Flags&1)==0?"Disconnected by Y2Ksettings. Press Wake to reconnect.":"Connected; press Wake to clear the saved recovery record without changing its current settings.")+error;
        }
        Displays.Resolve(id);return "Connected in Windows. This does not measure the monitor's physical power state.";
    }
    internal static IDisposable Lock() {
        var mutex=new Mutex(false,"Local\\Y2Ksettings.DisplayChange");bool held;
        try{held=mutex.WaitOne(0);}catch(AbandonedMutexException){held=true;}
        if(!held){mutex.Dispose();throw new InvalidOperationException("Another display change is in progress. Try again when it finishes.");}
        return new HeldMutex(mutex);
    }
    sealed class HeldMutex : IDisposable {readonly Mutex mutex;internal HeldMutex(Mutex m){mutex=m;}public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}}
    internal static Task<string> Request(DisplayIdentity identity,bool disconnect)=>Task.Run(()=>{
        if(AppPaths.Testing)throw new InvalidOperationException("Display writes are disabled in tests.");
        if(disconnect&&!DisplayWakeHotkey.Ready)throw new InvalidOperationException("Ctrl + Alt + W is unavailable. Close the app using that shortcut and restart Settings before standby.");
        using var guard=Lock();
        var driver=new WindowsConnectionDriver();
        var saved=Jobs().Where(e=>e.Job.Identity==identity).ToArray();
        if(saved.Length>1)throw new InvalidOperationException("Multiple recovery records exist for this display. Review the data folder before changing it.");
        if(!disconnect) {
            if(saved.Length==0){Displays.Resolve(identity);return "Already connected. Nothing changed.";}
            if(Jobs().Any(x=>x.Job.Layout is not null))return RestoreAll(driver);
            return RestoreFile(saved[0].File,driver);
        }
        if(saved.Length!=0)return Status(identity);
        using var owner=Process.GetCurrentProcess();
        var job=ConnectionEngine.Prepare(driver,Displays.Resolve(identity),owner.Id,owner.StartTime.ToUniversalTime().Ticks);
        Directory.CreateDirectory(Folder);string path=Path.Combine(Folder,Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(job,json));File.Move(path+".tmp",path);
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,job.Token+".Ready");
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add("--connection-watchdog");start.ArgumentList.Add(path);
        try {
            using var process=Process.Start(start)??throw new IOException("Could not start display recovery.");
            if(!ready.WaitOne(5000))throw new IOException("Display recovery did not become ready. Nothing was disconnected.");
            ConnectionEngine.Disconnect(driver,job);Log(job,"Disconnect","Windows reports disconnected; physical sleep is not measured.");
            return "Disconnected from Windows. Press Wake to reconnect. Open windows may move to another screen.";
        }catch(Exception ex) {
            Log(job,"Disconnect failed",ex.Message);
            try{RestoreFile(path,driver);}catch(Exception restore){throw new IOException(ex.Message+" Recovery: "+restore.Message,ex);}
            throw;
        }
    });
    internal static string RestoreAll(IConnectionDriver driver) {
        var pending=Jobs().OrderByDescending(x=>File.GetCreationTimeUtc(x.File)).ToArray();
        foreach(var entry in pending)RestoreFile(entry.File,driver);
        return pending.Length==0?"All displays are already connected.":"Displays restored. Original main display and layout recovered.";
    }
    internal static async Task<string> WakeAll() {
        for(int attempt=0;attempt<30;attempt++) {
            try {return await Task.Run(()=>{using var guard=Lock();return RestoreAll(new WindowsConnectionDriver());});}
            catch(InvalidOperationException ex) when(ex.Message.StartsWith("Another display change")&&attempt<29){await Task.Delay(250);}
        }
        throw new IOException("Display recovery is busy. Try Ctrl + Alt + W again.");
    }
    internal static string RestoreFile(string file,IConnectionDriver driver) {
        var job=Load(file);
        try {
            string result=ConnectionEngine.Restore(driver,job);Log(job,"Wake",result);
            File.Delete(file);File.Delete(file+".error");return result;
        }catch(Exception ex){File.WriteAllText(file+".error",ex.Message);Log(job,"Wake failed",ex.Message);throw;}
    }
    static void Log(ConnectionJob j,string action,string message) {
        try{string folder=Path.Combine(AppPaths.Root,"Diagnostics");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"display-connection.jsonl");
            if(File.Exists(path)&&new FileInfo(path).Length>1048576)File.Move(path,path+".previous",true);
            File.AppendAllText(path,JsonSerializer.Serialize(new {Time=DateTimeOffset.Now,Display=j.Identity,Action=action,Message=message})+Environment.NewLine);
        }catch{}
    }
    internal static void Watchdog(string file,bool fixture=false) {
        // Survives UI crashes. Closing to the tray keeps the parent alive and the
        // display disconnected; a real process exit requests reconnection.
        try {
            var job=Load(file);
            AppPaths.Root=Directory.GetParent(Path.GetDirectoryName(Path.GetFullPath(file))!)!.FullName;
            using var ready=EventWaitHandle.OpenExisting(job.Token+".Ready");
            Process? parent=null;
            try{parent=Process.GetProcessById(job.Owner);if(parent.StartTime.ToUniversalTime().Ticks!=job.OwnerStart){parent.Dispose();parent=null;}}catch(ArgumentException){}
            using(parent) {
                ready.Set();
                while(File.Exists(file)&&parent!=null&&!parent.WaitForExit(1000)){}
            }
            if(fixture){File.WriteAllText(file+".fixture",File.Exists(file)?"recovery reached without display writes":"already restored; no action");return;}
            if(!File.Exists(file))return;
            for(int i=0;i<10;i++) {
                IDisposable held;
                try{held=Lock();}catch(InvalidOperationException){Thread.Sleep(1000);continue;}
                using(held){if(File.Exists(file))RestoreAll(new WindowsConnectionDriver());}return;
            }
            throw new IOException("Another display operation blocked recovery. Reopen Y2Ksettings and press Wake.");
        }catch(Exception ex){try{File.WriteAllText(file+".error",ex.Message);}catch{}Environment.ExitCode=1;}
    }
}
