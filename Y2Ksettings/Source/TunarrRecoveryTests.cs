using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows.Forms;
using Y2Kable.Recovery;

internal static class TunarrRecoveryTests
{
    sealed class FakeHost : IServerHost
    {
        internal bool Running, Fail, Denied;
        internal int Starts;
        public bool IsRunning() { if(Denied)throw new IOException("Process access denied");return Running; }
        public void Start() { Starts++;if(Fail)throw new IOException("Fixture startup failure");Running=true; }
    }
    static readonly List<string> results = new();
    static void Check(string name, bool ok) { results.Add((ok ? "PASS " : "FAIL ")+name);if(!ok)throw new Exception(name); }
    internal static void Run()
    {
        Directory.CreateDirectory(AppPaths.Root);
        try {
            EngineChecks(); ServiceChecks(); UiChecks();
        } catch(Exception ex) { results.Add("FAIL "+ex);Environment.ExitCode=1; }
        finally { File.WriteAllLines(Path.Combine(AppPaths.Root,"tunarr-tests.txt"),results); }
    }
    static void EngineChecks()
    {
        var store=new RecoveryStore(Path.Combine(AppPaths.Root,"Engine"));var host=new FakeHost();bool shutdown=false;
        var engine=new RecoveryEngine(store,host,()=>shutdown);var now=DateTimeOffset.UtcNow;
        store.Request(true);engine.Tick(now);Check("Initial missing process waits ten seconds",host.Starts==0);
        engine.Tick(now.AddSeconds(9));Check("No early restart",host.Starts==0);
        engine.Tick(now.AddSeconds(10));Check("Initial start",host.Starts==1&&host.Running);
        engine.Tick(now.AddSeconds(11));Check("Existing process not duplicated",host.Starts==1);
        host.Running=false;engine.Tick(now.AddSeconds(12));engine.Tick(now.AddSeconds(22));Check("Unexpected exit recovered",host.Starts==2);
        store.Request(false);host.Running=false;engine.Tick(now.AddMinutes(1));engine.Tick(now.AddMinutes(2));Check("Intentional Stop persists",host.Starts==2&&!store.Read().Run);
        store.Request(true);engine.Tick(now.AddMinutes(3));engine.Tick(now.AddMinutes(3).AddSeconds(10));Check("Explicit Start resumes",host.Starts==3);
        host.Running=false;shutdown=true;engine.Tick(now.AddMinutes(4));engine.Tick(now.AddMinutes(5));Check("Windows shutdown prevents recovery",host.Starts==3);
        shutdown=false;store.Request(true);host.Fail=true;var t=now.AddMinutes(6);engine.Tick(t);
        for(int i=1;i<=5;i++)engine.Tick(t.AddSeconds(i*10));
        Check("Three failed starts block a restart loop",host.Starts==6&&store.Read().Blocked);
        engine.Tick(t.AddHours(1));Check("Blocked state waits for explicit Start",host.Starts==6);
        var second=new RecoveryEngine(store,host,()=>false);second.Tick(t.AddHours(2));Check("Restart limit survives Settings restart",host.Starts==6&&store.Read().Blocked);
        host.Fail=false;store.Request(true);second.Tick(t.AddHours(2));second.Tick(t.AddHours(2).AddSeconds(10));Check("Start clears retry limit",host.Starts==7);
        File.WriteAllText(store.PathName,"\0broken");bool rejected=false;
        try{second.Tick(t.AddHours(3));}catch(JsonException){rejected=true;}
        Check("Damaged intent cannot grant restart permission",rejected&&host.Starts==7);
        store.Request(true);host.Running=false;host.Denied=true;rejected=false;
        try{second.Tick(t.AddHours(4));}catch(IOException){rejected=true;}
        Check("Unknown process identity cannot start a duplicate",rejected&&host.Starts==7);
        var dbRoot=Path.Combine(AppPaths.Root,"MissingDb");Directory.CreateDirectory(dbRoot);
        File.WriteAllText(Path.Combine(dbRoot,"server-config.json"),JsonSerializer.Serialize(new{TunarrExecutable=Environment.ProcessPath,TunarrRoot=dbRoot,TunarrBaseUrl="http://127.0.0.1:33331"}));
        var isolatedExe=Path.Combine(dbRoot,"MissingDatabaseFixture.exe");File.Copy(Environment.ProcessPath!,isolatedExe,true);
        File.WriteAllText(Path.Combine(dbRoot,"server-config.json"),JsonSerializer.Serialize(new{TunarrExecutable=isolatedExe,TunarrRoot=dbRoot,TunarrBaseUrl="http://127.0.0.1:33331"}));
        bool badDb=false;try{new ServerHost(dbRoot).Start();}catch(IOException){badDb=true;}Check("Missing database cannot become an empty replacement",badDb&&!File.Exists(Path.Combine(dbRoot,"db.db")));
        File.WriteAllText(Path.Combine(dbRoot,"db.db"),"This is not a valid SQLite database");badDb=false;
        try{new ServerHost(dbRoot).Start();}catch(IOException){badDb=true;}Check("Invalid database is preserved and refuses startup",badDb&&File.ReadAllText(Path.Combine(dbRoot,"db.db")).StartsWith("This is not"));
        Check("Original state and log paths retained",store.PathName.EndsWith("StartupHelper\\Recovery\\intent.json")&&File.Exists(Path.Combine(store.Root,"StartupHelper/Recovery/recovery.log")));
    }
    static void ServiceChecks()
    {
        var root=Path.Combine(AppPaths.Root,"Service");var store=new RecoveryStore(root);store.Request(false);var host=new FakeHost{Running=true};bool shutdown=false;
        using(var service=new TunarrRecoveryService(root,()=>shutdown,host,false)) {
            service.CheckAsync().GetAwaiter().GetResult();Check("Service honors preexisting Stop",!store.Read().Run);
            bool blocked=false;try{using var duplicate=new TunarrRecoveryService(root,()=>false,host,false);}catch(IOException){blocked=true;}
            Check("Legacy-compatible mutex rejects second controller",blocked);
            service.StartAsync().GetAwaiter().GetResult();Check("Tray Start stores run intent",store.Read().Run);
            service.StopAsync(stopOverride:()=>{Check("Stop is recorded before shutdown",!store.Read().Run);host.Running=false;return Task.CompletedTask;}).GetAwaiter().GetResult();
            Check("Tray Stop stays stopped",!store.Read().Run&&!host.Running);
            service.StopAsync(true,()=>Task.CompletedTask).GetAwaiter().GetResult();Check("Tray Restart resumes after successful shutdown",store.Read().Run);
            try{service.StopAsync(true,()=>throw new IOException("shutdown failure")).GetAwaiter().GetResult();}catch(IOException){}
            Check("Failed Restart leaves recovery paused",!store.Read().Run);
            var entered=new TaskCompletionSource();var release=new TaskCompletionSource();
            var stopping=service.StopAsync(false,async()=>{entered.SetResult();await release.Task;});entered.Task.GetAwaiter().GetResult();
            service.CheckAsync().GetAwaiter().GetResult();Check("Recovery check cannot compete with Stop",!store.Read().Run);
            release.SetResult();stopping.GetAwaiter().GetResult();
            shutdown=true;service.StartAsync().GetAwaiter().GetResult();Check("Start suppressed during Windows shutdown",!store.Read().Run);
        }
        using(var replacement=new TunarrRecoveryService(root,()=>false,host,false))Check("Dispose releases controller ownership",true);
        TunarrRecoveryBinding.RequestedRoot=null;Check("Client-only test Settings has no Host recovery",TunarrRecoveryBinding.Resolve()==null);
        var cli=Path.Combine(AppPaths.Root,"Command host");Directory.CreateDirectory(cli);File.WriteAllText(Path.Combine(cli,"server-config.json"),"{}");
        Check("Hold command exits without UI",TunarrRecoveryBinding.Command(new[]{"--tunarr-hold",cli}));Check("Hold command persists stopped state",!new RecoveryStore(cli).Read().Run);
        Check("Start command continues as resident Settings",!TunarrRecoveryBinding.Command(new[]{"--tunarr-start",cli}));Check("Start binds exact Host folder",TunarrRecoveryBinding.Resolve()==Path.GetFullPath(cli));
        Check("Command Start enables recovery",new RecoveryStore(cli).Read().Run);
        TunarrRecoveryBinding.Command(new[]{"--tunarr-hold",cli});
        TunarrRecoveryBinding.Command(new[]{"--tunarr-root",cli});Check("Background reattach does not undo Stop",!new RecoveryStore(cli).Read().Run);
        bool invalid=false;try{TunarrRecoveryBinding.Command(new[]{"--tunarr-start",Path.Combine(cli,"absent")});}catch(IOException){invalid=true;}Check("Missing Host config rejected",invalid);
    }
    static void UiChecks()
    {
        TunarrRecoveryBinding.RequestedRoot=null;
        using(var form=new MapperForm(true,null,null)) {
            var tray=(NotifyIcon)typeof(MapperForm).GetField("tray",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(form)!;
            var item=tray.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text=="Tunarr");
            Check("Client tray hides Host-only menu",!item.Available);
        }
        var root=Path.Combine(AppPaths.Root,"UI Host");Directory.CreateDirectory(root);File.WriteAllText(Path.Combine(root,"server-config.json"),"{}");new RecoveryStore(root).Request(false);TunarrRecoveryBinding.RequestedRoot=root;
        using(var form=new MapperForm(false,null,null)) {
            var tray=(NotifyIcon)typeof(MapperForm).GetField("tray",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(form)!;
            var item=tray.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text=="Tunarr");
            Check("Host tray includes recovery menu",item.Available);
            foreach(var text in new[]{"Start Tunarr","Stop Tunarr","Restart Tunarr","Open Tunarr","Open recovery log"})Check("Tray command: "+text,item.DropDownItems.Cast<ToolStripItem>().Any(i=>i.Text==text));
            Check("Exit explains it ends recovery",tray.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(i=>i.Text=="Exit Settings (ends recovery)"));
            form.Show();Application.DoEvents();form.Close();Application.DoEvents();Check("Closing Settings hides window without exit",!form.Visible&&!form.IsDisposed);
            Check("Closing window preserves controller mutex",!CanOwn(root));
            typeof(MapperForm).GetMethod("ShowSettings",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(form,null);Application.DoEvents();Check("Tray/shortcut reopen Settings",form.Visible);
            var wnd=typeof(MapperForm).GetMethod("WndProc",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            var ending=typeof(MapperForm).GetField("recoveryShuttingDown",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            var query=Message.Create(form.Handle,0x11,IntPtr.Zero,IntPtr.Zero);wnd.Invoke(form,new object[]{query});Check("Windows end-session query suspends monitor",(bool)ending.GetValue(form)!);
            var cancel=Message.Create(form.Handle,0x16,IntPtr.Zero,IntPtr.Zero);wnd.Invoke(form,new object[]{cancel});Check("Cancelled Windows shutdown restores monitoring",!(bool)ending.GetValue(form)!);
            tray.ContextMenuStrip.Show(form,new System.Drawing.Point(20,40));item.ShowDropDown();Application.DoEvents();
            using(var bitmap=new System.Drawing.Bitmap(item.DropDown.Width,item.DropDown.Height)){item.DropDown.DrawToBitmap(bitmap,new System.Drawing.Rectangle(System.Drawing.Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(AppPaths.Root,"recovery-tray.png"));}
            item.HideDropDown();tray.ContextMenuStrip.Close();
            typeof(MapperForm).GetField("closing",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(form,true);form.Close();Application.DoEvents();
            Check("Real exit releases recovery controller",CanOwn(root));Check("Window lifecycle never resumes intentional Stop",!new RecoveryStore(root).Read().Run);
        }
        TunarrRecoveryBinding.RequestedRoot=null;
    }
    static bool CanOwn(string root){using var mutex=new Mutex(true,new RecoveryStore(root).MutexName+".Instance",out var first);if(first)mutex.ReleaseMutex();return first;}
    internal static void ProcessChecks()
    {
        Directory.CreateDirectory(AppPaths.Root);
        using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppPaths.Root,"server-config.json")));
        var exe=config.RootElement.GetProperty("TunarrExecutable").GetString()!;
        if(!Path.GetFullPath(exe).StartsWith(Path.GetFullPath(AppPaths.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("Fixture executable must be inside test root.");
        int[] Pids()=>Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Select(p=>{using(p){try{return p.MainModule?.FileName==exe?p.Id:0;}catch{return 0;}}}).Where(id=>id!=0).ToArray();
        void Wait(Func<bool> condition,string name){var until=DateTime.UtcNow.AddSeconds(40);while(!condition()&&DateTime.UtcNow<until)Thread.Sleep(100);Check(name,condition());File.WriteAllLines(Path.Combine(AppPaths.Root,"process-tests.txt"),results);}
        var store=new RecoveryStore(AppPaths.Root);store.Request(false);
        try {
            using(var service=new TunarrRecoveryService(AppPaths.Root,()=>false)) {
                Thread.Sleep(2300);Check("Fresh monitor honors saved stopped intent",Pids().Length==0);
                service.StartAsync().GetAwaiter().GetResult();Wait(()=>Pids().Length==1,"Timer starts a real isolated process");
                var first=Pids().Single();using(var p=Process.GetProcessById(first)){p.Kill();p.WaitForExit();}
                Wait(()=>Pids().Length==1&&Pids()[0]!=first,"Timer recovers a crashed process");
                Thread.Sleep(2500);Check("Recovered process is not duplicated",Pids().Length==1);
                service.StopAsync().GetAwaiter().GetResult();Wait(()=>Pids().Length==0,"Tray Stop uses actual graceful shutdown script");
                Thread.Sleep(12500);Check("Stop remains stopped beyond restart deadline",Pids().Length==0&&!store.Read().Run);
                service.StartAsync().GetAwaiter().GetResult();Wait(()=>Pids().Length==1,"Start after intentional Stop works");
                var before=Pids().Single();service.StopAsync(true).GetAwaiter().GetResult();Wait(()=>Pids().Length==1&&Pids()[0]!=before,"Restart replaces process after graceful shutdown");
                service.StopAsync().GetAwaiter().GetResult();Wait(()=>Pids().Length==0,"Second stop completes cleanly");
            }
            using(var reopened=new TunarrRecoveryService(AppPaths.Root,()=>false)) {Thread.Sleep(2300);Check("Reopening Settings keeps explicit Stop",Pids().Length==0&&!store.Read().Run);}
        }catch(Exception ex){results.Add("FAIL "+ex);Environment.ExitCode=1;}
        finally {
            store.Request(false);foreach(var id in Pids())using(var p=Process.GetProcessById(id)){p.Kill();p.WaitForExit();}
            File.WriteAllLines(Path.Combine(AppPaths.Root,"process-tests.txt"),results);
        }
    }
}
