using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using Y2Kable.RemoteInput;

internal static class SelfTests
{
    static readonly List<string> results=new List<string>();
    static void Check(string name,bool ok) {results.Add((ok?"PASS ":"FAIL ")+name);if(!ok)Environment.ExitCode=1;}
    internal static void ExternalRouteTest() {
        Directory.CreateDirectory(AppPaths.Root);
        try {ExternalRouteChecks();}catch(Exception ex){Check(ex.ToString(),false);}
        File.WriteAllLines(Path.Combine(AppPaths.Root,"external-route-results.txt"),results);
    }
    static void ExternalRouteChecks() {
            using(var page=new TabPage())
            using(var panel=new FlowLayoutPanel())
            {
                page.Controls.Add(panel);ViewerSettings.BuildExternalStreaming(page,panel);
                Check("External streaming explicitly includes WeatherStar",panel.Controls.OfType<Label>().Any(l=>l.Text.Contains("WeatherStar")));
                var choice=panel.Controls.OfType<ComboBox>().Single(c=>c.Name=="ExternalStreamingRoute");
                Check("External streaming has exactly two plainly named routes",choice.Items.Cast<string>().SequenceEqual(new[]{"Via Y2Kable Host","Direct Internet"}));
                Check("External streaming defaults to Host",choice.SelectedIndex==0);
                choice.SelectedIndex=1;
                var save=panel.Controls.OfType<Button>().Single(b=>b.Text=="Save external streaming");
                typeof(Button).GetMethod("OnClick",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(save,new object[]{EventArgs.Empty});
                var routeFile=Path.Combine(AppPaths.Root,"ViewerFixture","external-streaming.json");
                Check("External streaming UI saves selected PC route",Y2Kable.Core.ExternalStreamingSettings.Load(routeFile).Route=="direct");
                using var reopened=new FlowLayoutPanel();ViewerSettings.BuildExternalStreaming(page,reopened);
                Check("External streaming UI restores selection",reopened.Controls.OfType<ComboBox>().Single().SelectedIndex==1);
            }
    }
    internal static void Run() {
        Directory.CreateDirectory(AppPaths.Root);
        try {
            ExternalRouteChecks();
            var detectRoot=Path.Combine(AppPaths.Root,"DiscoveryFixture");
            Directory.CreateDirectory(Path.Combine(detectRoot,"Y2Ksettings"));
            var clientExe=Path.Combine(detectRoot,"Y2Kable.Client.exe");File.WriteAllText(clientExe,"");
            Check("Fresh portable Settings locates its sibling client",ViewerSettings.ResolvePath("",Path.Combine(detectRoot,"Y2Ksettings"),Array.Empty<string>())==clientExe);
            Check("Moved package recovers from missing saved EXE",ViewerSettings.ResolvePath(Path.Combine(detectRoot,"old","Y2Kable.Client.exe"),Path.Combine(detectRoot,"Y2Ksettings"),Array.Empty<string>())==clientExe);
            var standalone=Path.Combine(AppPaths.Root,"StandaloneFixture");Directory.CreateDirectory(standalone);
            Check("Standalone Settings locates unique running viewer",ViewerSettings.ResolvePath("",standalone,new[]{clientExe})==clientExe);
            var hostExe=Path.Combine(detectRoot,"Y2Kable.exe");File.WriteAllText(hostExe,"");
            Check("Multiple running viewers require an explicit choice",ViewerSettings.ResolvePath("",standalone,new[]{clientExe,hostExe})=="");
            Check("Saved host selection remains stable",ViewerSettings.ResolvePath(hostExe,standalone,new[]{clientExe})==hostExe);
            var offline=Path.Combine(AppPaths.Root,"OfflineFixture");Directory.CreateDirectory(offline);
            var stationExe=Path.Combine(offline,"Y2Kstation.exe");File.WriteAllText(stationExe,"");ViewerSettings.SaveStation(offline,stationExe);
            Check("Station selection persists without a running viewer",JsonSerializer.Deserialize<string>(File.ReadAllText(Path.Combine(offline,"aux-settings.json")))==stationExe);
            var driveFile=Path.Combine(offline,"local-viewer.json");new Y2Kable.Core.LocalViewerOptions("Z:\\","test-device").Save(driveFile);
            Check("Optical selection persists offline with device identity",Y2Kable.Core.LocalViewerOptions.Load(driveFile).OpticalIdentity=="test-device");
            new Y2Kable.Core.LocalViewerOptions().Save(driveFile);Check("Automatic drive selection clears the saved specific drive",Y2Kable.Core.LocalViewerOptions.Load(driveFile).OpticalPath==null);
            Check("Host and client use separate existing settings folders",ViewerSettings.ViewerRoot(clientExe,offline)==Path.Combine(offline,"Y2Kable Client")&&ViewerSettings.ViewerRoot(hostExe,offline)==Path.Combine(offline,"Y2Kable"));
            File.WriteAllText(Path.Combine(offline,"connection.json"),"pairing must be preserved");
            new SavedConnectionPreferences("server-a","192.0.2.1",false).Save(offline);
            Check("Offline preferences preserve pairing file",File.ReadAllText(Path.Combine(offline,"connection.json"))=="pairing must be preserved");
            Check("Preferences cannot leak to another paired server",SavedConnectionPreferences.ReadFor(offline,"server-b").Address==null);
            int wakeCalls=0;
            using(var shortcut=new DisplayWakeHotkey(()=>wakeCalls++)) {
                Check("Ctrl Alt W registers globally",shortcut.Registered);
                using(var conflict=new DisplayWakeHotkey(()=>{}))Check("Shortcut collision is detected",!conflict.Registered);
                shortcut.TestDispatch();Check("Wake message reaches the background recovery handler",wakeCalls==1);
            }
            using(var rebound=new DisplayWakeHotkey(()=>{}))Check("Shortcut released cleanly on exit",rebound.Registered);
            var oldRecovery=Path.Combine(AppPaths.Root,"RecoveryFixture","Old");var newRecovery=Path.Combine(AppPaths.Root,"RecoveryFixture","New");var backupRecovery=Path.Combine(AppPaths.Root,"RecoveryFixture","Backup","receiver-recovery.txt");
            Directory.CreateDirectory(oldRecovery);File.WriteAllText(Path.Combine(oldRecovery,"receiver-recovery.txt"),"0");
            ReceiverRecoveryHandoff.Transfer(oldRecovery,newRecovery,backupRecovery);
            Check("Pending receiver recovery is transferred and backed up",!File.Exists(Path.Combine(oldRecovery,"receiver-recovery.txt"))&&File.ReadAllText(Path.Combine(newRecovery,"receiver-recovery.txt"))=="0"&&File.ReadAllText(backupRecovery)=="0");
            File.WriteAllText(Path.Combine(oldRecovery,"receiver-recovery.txt"),"1");bool conflictingRecovery=false;try{ReceiverRecoveryHandoff.Transfer(oldRecovery,newRecovery,backupRecovery);}catch(IOException){conflictingRecovery=true;}
            Check("Conflicting recovery journals are preserved",conflictingRecovery&&File.ReadAllText(Path.Combine(oldRecovery,"receiver-recovery.txt"))=="1"&&File.ReadAllText(Path.Combine(newRecovery,"receiver-recovery.txt"))=="0");
            var router=new IrPressRouter();
            var first=router.Receive("RCA:123EDC",RemoteAction.VolumeUp,0);
            Check("First press retained",first.Count==1&&!first[0].Released&&!first[0].Repeat);
            router.Receive("RCA:123EDC",RemoteAction.VolumeUp,200);router.Receive("RCA:123EDC",RemoteAction.VolumeUp,400);
            Check("Held volume repeats",router.Tick(500).Any(e=>e.Repeat));
            Check("Held action released after signal gap",router.Tick(1000).Any(e=>e.Released));
            Check("No duplicate release",router.Tick(1500).Count==0);
            var pulses=new ushort[51];pulses[0]=4000;pulses[1]=4000;uint code=0x123EDC;
            for(int i=0;i<24;i++){pulses[2+i*2]=500;pulses[3+i*2]=(ushort)(((code>>(23-i)&1)==1)?2000:1000);}pulses[50]=500;
            Check("Original RCA decoder valid frame",Decoder.Read(pulses).Single().Code=="RCA:123EDC");pulses[3]=100;Check("Decoder rejects malformed frame",Decoder.Read(pulses).Count==0);
            string old=Path.Combine(AppPaths.Root,"Fixture","Remote");var binding=new Dictionary<string,RemoteAction>{{"RCA:123EDC",RemoteAction.VolumeUp}};
            var store=new ProfileStore(old);store.Load();store.Save(binding);string before=File.ReadAllText(Path.Combine(old,"buttons.json"));
            string margins=Path.Combine(AppPaths.Root,"Fixture","Margins");Directory.CreateDirectory(margins);File.WriteAllText(Path.Combine(margins,"settings.txt"),"Target=fixture\nLeft=10\nRight=5\nTop=0\nBottom=10");
            Migration.Copy(old,margins);Check("Original profile unchanged by migration",before==File.ReadAllText(Path.Combine(old,"buttons.json")));
            Check("Migrated mapping survives reload",new ProfileStore().Load()["RCA:123EDC"]==RemoteAction.VolumeUp);
            var custom=new Dictionary<string,RemoteAction>{{"RCA:ABC543",RemoteAction.VolumeDown}};var currentStore=new ProfileStore();currentStore.Load();currentStore.Save(custom);Migration.Copy(old,margins);
            Check("Second migration preserves new mappings",new ProfileStore().Load().ContainsKey("RCA:ABC543"));
            string portableCopy=Path.Combine(AppPaths.Root,"MovedRemote");
            foreach(string f in Directory.GetFiles(AppPaths.RemoteRoot,"*",SearchOption.AllDirectories)){string to=Path.Combine(portableCopy,Path.GetRelativePath(AppPaths.RemoteRoot,f));Directory.CreateDirectory(Path.GetDirectoryName(to)!);File.Copy(f,to);}
            Check("Portable profile selection is relative",!Path.IsPathRooted(File.ReadAllText(Path.Combine(portableCopy,"last-profile.txt"))));
            var relocated=new ProfileStore(portableCopy);var relocatedMap=relocated.Load();relocatedMap.Add("RCA:456BA9",RemoteAction.VolumeUp);relocated.Save(relocatedMap);
            Check("Moving portable data writes only relocated profile",!new ProfileStore().Load().ContainsKey("RCA:456BA9")&&new ProfileStore(portableCopy).Load().ContainsKey("RCA:456BA9"));
            Check("Margin settings copied exactly",File.ReadAllText(Path.Combine(margins,"settings.txt"))==File.ReadAllText(Path.Combine(AppPaths.Root,"SenSuiMargin","settings.txt")));
            var id=new DisplayIdentity("MODEL|PORTA","EDID-A");var moved=new MonitorTarget(new DisplayIdentity("MODEL|PORTB","EDID-A"),"DISPLAY9","fixture",new Rectangle(0,0,640,480));
            Check("Display identity survives display-number and port changes",Displays.Resolve(id,new[]{moved})==moved);
            bool blocked=false;try{Displays.Resolve(id,new[]{moved,moved with {Device="DISPLAY10"}});}catch(InvalidOperationException){blocked=true;}Check("Ambiguous identical displays refused",blocked);
            blocked=false;try{Displays.Resolve(id,new[]{moved with {Identity=new DisplayIdentity("MODEL|PORTA","DIFFERENT")}});}catch(InvalidOperationException){blocked=true;}Check("Replaced monitor on same connection refused",blocked);
            using var stop=new CancellationTokenSource();var fake=new FakeReceiver(stop);int ready=0;
            ReceiverSession.Run(fake,()=>null,stop.Token,(live,s)=>{if(live)ready++;},(codes,at)=>{},1);
            Check("Receiver retries failed open and cleans both attempts",fake.OpenCount==2&&fake.CloseCount==2&&ready==1);
            using var stopBusy=new CancellationTokenSource();var blockedFake=new FakeReceiver(stopBusy);ReceiverSession.Run(blockedFake,()=>{stopBusy.Cancel();return "Other app owns receiver";},stopBusy.Token,(a,b)=>{},(a,b)=>{},1);
            Check("Competing receiver never opened",blockedFake.OpenCount==0);
            var detected=Displays.All();Check("At least one actual display detected",detected.Count>0);
            Check("Display modes are read without mutation",detected.Count>0&&detected.All(t=>DisplayModes.List(t.Device).Count>0));
            Check("Display structure matches Win32 Unicode DEVMODE",System.Runtime.InteropServices.Marshal.SizeOf<DisplayModes.DevMode>()==220);
            var normalMode=new Mode(640,480,60,32,0,0,0);DisplayModes.RequireRestorable(normalMode,new[]{normalMode});
            blocked=false;try{DisplayModes.RequireRestorable(new Mode(1400,1050,90,32,0,0,0),new[]{normalMode});}catch(InvalidOperationException){blocked=true;}Check("Unrestorable custom current timing blocks mode changes",blocked);
            var inset=new SenSui.Insets{Left=10,Right=5,Top=0,Bottom=10};Check("Original margin destination preserved",inset.Destination(new Size(640,480))==new Rectangle(10,0,625,470));
            blocked=false;try{inset.Destination(new Size(32,32));}catch(ArgumentException){blocked=true;}Check("Unusable margin sizes rejected",blocked);
            Check("New startup default is opt-in",!new StartupOptions().StartWithWindows);
            PowerFixtures();
            ConnectionTests.Run(Check);
            WatchdogFixture("keep");WatchdogFixture("revert");WatchdogFixture("timeout");
        } catch(Exception ex){Check(ex.ToString(),false);}
        File.WriteAllLines(Path.Combine(AppPaths.Root,"test-results.txt"),results);
    }
    static void PowerFixtures() {
        var id=new DisplayIdentity("fixture","edid");
        var target=new MonitorTarget(id,"DISPLAY1","fixture",new Rectangle());
        int reads=0,writes=0,fallbacks=0;
        var result=MonitorPower.Execute(id,4,_=>{reads++;return target;},(d,v)=>{writes++;},(d,v)=>{fallbacks++;return "sent";},_=>{});
        Check("Successful Windows power request does not probe other transports",result.Route=="Windows"&&reads==1&&writes==1&&fallbacks==0);
        reads=0;string fallbackDevice="";
        result=MonitorPower.Execute(id,1,_=>target with {Device="DISPLAY"+(++reads)},(d,v)=>throw new System.ComponentModel.Win32Exception(unchecked((int)0xC0262582)),(d,v)=>{fallbackDevice=d;return "sent";},_=>{});
        Check("Fallback resolves the selected identity again after display renumbering",result.Route=="NVIDIA"&&fallbackDevice=="DISPLAY2");
        fallbacks=0;bool blocked=false;
        try{MonitorPower.Execute(id,4,_=>target,(d,v)=>throw new InvalidOperationException("Ambiguous physical monitor"),(d,v)=>{fallbacks++;return "sent";},_=>{});}catch(InvalidOperationException){blocked=true;}
        Check("Physical monitor ambiguity never triggers fallback",blocked&&fallbacks==0);
        reads=0;fallbacks=0;blocked=false;
        try{MonitorPower.Execute(id,4,_=>{if(++reads>1)throw new InvalidOperationException("Disconnected");return target;},(d,v)=>throw new System.ComponentModel.Win32Exception(unchecked((int)0xC0262582)),(d,v)=>{fallbacks++;return "sent";},_=>{});}catch(InvalidOperationException){blocked=true;}
        Check("Disconnect between transports prevents a stale output write",blocked&&fallbacks==0);
        writes=0;fallbacks=0;blocked=false;
        try{MonitorPower.Execute(id,1,_=>target,(d,v)=>{writes++;throw new System.ComponentModel.Win32Exception(unchecked((int)0xC0262582));},(d,v)=>{fallbacks++;throw new NotSupportedException("Fixture unavailable");},_=>{});}catch(IOException){blocked=true;}
        Check("Both transports failing exhausts bounded retries and reports failure",blocked&&writes==3&&fallbacks==3);
        var unsupported=new byte[]{0x6E,0x88,2,1,0xD6,0,0,0xFF,0,0,0x9C};
        Check("Unsupported status read does not rule out sleep and wake",NvidiaMonitorPower.DescribeReply(unsupported).Contains("still accept"));
        unsupported[10]^=1;
        Check("Corrupt and absent monitor replies are not treated as power status",NvidiaMonitorPower.DescribeReply(unsupported).StartsWith("No valid")&&NvidiaMonitorPower.DescribeReply(Enumerable.Repeat((byte)255,11).ToArray()).StartsWith("No valid"));
        blocked=false;try{NvidiaMonitorPower.PowerPacket(5);}catch(ArgumentOutOfRangeException){blocked=true;}
        Check("Driver power packets only permit bounded sleep and wake values",blocked&&NvidiaMonitorPower.PowerPacket(4).SequenceEqual(new byte[]{0x51,0x84,3,0xD6,0,4,0x6A})&&NvidiaMonitorPower.PowerPacket(1).SequenceEqual(new byte[]{0x51,0x84,3,0xD6,0,1,0x6F}));
    }
    static void WatchdogFixture(string action) {
        string token="Local\\Y2Ksettings.Test."+Guid.NewGuid().ToString("N");
        string file=Path.Combine(AppPaths.Root,"watchdog-"+action+".json");
        File.WriteAllText(file,JsonSerializer.Serialize(new RestoreJob(new DisplayIdentity("fixture","fixture"),new Mode(640,480,60,32,0,0,0),token)));
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Ready");
        using var keep=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Keep");
        using var revert=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Revert");
        using var done=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Done");
        var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--test-watchdog");start.ArgumentList.Add(file);
        using var process=System.Diagnostics.Process.Start(start)!;
        bool initialized=ready.WaitOne(5000);
        if(action=="keep")keep.Set();else if(action=="revert")revert.Set();
        bool finished=done.WaitOne(5000)&&process.WaitForExit(5000);
        Check("Independent revert helper "+action,initialized&&finished&&File.ReadAllText(file+".result")== (action=="keep"?"Kept new mode.":"Fixture revert requested."));
    }
    internal static void UI() {
        Directory.CreateDirectory(AppPaths.Root);
        var form=new MapperForm();
        form.Shown+=(_,__)=>form.BeginInvoke(new Action(()=>{
            try {
                var names=form.Controls.OfType<TabControl>().Single().TabPages.Cast<TabPage>().Select(p=>p.Text).ToArray();
#if Y2KABLE_BETA
                Check("Beta does not expose Display settings",!names.Contains("Displays"));
#else
                Check("Full build retains Display settings",names.Contains("Displays"));
#endif
                Check("Ordinary settings pages remain available",new[]{"Setup","Remote","Margin settings","AUX","Themes"}.All(names.Contains));
                foreach(TabPage page in form.Controls.OfType<TabControl>().Single().TabPages) {
                    form.Controls.OfType<TabControl>().Single().SelectedTab=page;Application.DoEvents();
                    using var bmp=new Bitmap(form.Width,form.Height);form.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save(Path.Combine(AppPaths.Root,"ui-"+page.TabIndex+"-"+page.Text.Split(' ')[0]+".png"));
                }
                Check("Window X hides, reopen works, deliberate exit disposes",form.TestTrayLifecycle());
                Check("No orphan overlay windows",Application.OpenForms.Count==0);
            } catch(Exception ex){Check(ex.ToString(),false);form.Dispose();Application.ExitThread();}
            File.WriteAllLines(Path.Combine(AppPaths.Root,"ui-results.txt"),results);
        }));
        Application.Run(form);
    }
    sealed class FakeReceiver : IRemoteReceiver {
        internal int OpenCount,CloseCount;readonly CancellationTokenSource stop;
        internal FakeReceiver(CancellationTokenSource s){stop=s;}
        public void Open(){if(++OpenCount==1)throw new IOException("Fixture unplugged");}
        public string[]? Poll(){stop.Cancel();return null;}
        public void Close(){CloseCount++;}
    }
}
