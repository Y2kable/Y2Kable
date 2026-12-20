using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Text.Json;
using Y2Kable.RemoteInput;

internal static class AppPaths
{
    internal static bool Testing;
    internal static string Root = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"))
        ? Path.Combine(AppContext.BaseDirectory, "Data") : Path.Combine(PortableDataPaths.LocalData(), "Y2Ksettings");
    internal static string RemoteRoot => Path.Combine(Root, "Remote");
    internal static void Save<T>(string name, T value)
    {
        Directory.CreateDirectory(Root);
        string path = Path.Combine(Root, name);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(path)) File.Replace(path + ".tmp", path, path + ".bak");
        else File.Move(path + ".tmp", path);
    }
}

internal static class SettingsProgram
{
    [STAThread] static void Main(string[] args)
    {
        if (args.Contains("--tunarr-process-test") || args.Contains("--tunarr-test") || args.Contains("--margin-test") || args.Contains("--clock-test") || args.Contains("--external-streaming-test") || args.Contains("--self-test") || args.Contains("--ui-test") || args.Contains("--recovery-test") || args.Contains("--theme-test")) {
            AppPaths.Testing = true;
            int i = Array.IndexOf(args, "--test-root");
            if (i < 0 || i + 1 == args.Length) return;
            AppPaths.Root = Path.GetFullPath(args[i + 1]);
        }
        if (args.Length == 2 && args[0] == "--revert-watchdog") { DisplayModes.Watchdog(args[1]); return; }
        if (args.Length == 2 && args[0] == "--test-watchdog") { AppPaths.Testing=true;DisplayModes.Watchdog(args[1],true); return; }
        if (args.Length == 2 && args[0] == "--connection-watchdog") { DisplayConnection.Watchdog(args[1]); return; }
        if (args.Length == 2 && args[0] == "--connection-test-watchdog") { AppPaths.Testing=true;DisplayConnection.Watchdog(args[1],true); return; }
        if (args.Length == 1 && args[0] == "--connection-test-owner") { Thread.Sleep(1800);return; }
        if(args.Length==2&&args[0]=="--take-over-startup"){try{StartupTakeover.Adopt(Path.GetFullPath(args[1]));}catch(Exception ex){Directory.CreateDirectory(AppPaths.Root);File.WriteAllText(Path.Combine(AppPaths.Root,"startup-migration-error.txt"),ex.ToString());Environment.ExitCode=1;}return;}
        if(args.Length==1&&args[0]=="--restore-startup"){try{StartupTakeover.Restore();}catch{Environment.ExitCode=1;}return;}
        if(args.Length==2&&args[0]=="--migrate-remote"){try{Directory.CreateDirectory(AppPaths.Root);File.WriteAllText(Path.Combine(AppPaths.Root,"migration-result.txt"),Migration.Copy(Path.GetFullPath(args[1]),Path.Combine(PortableDataPaths.LocalData(),"SenSuiMargin")));}catch(Exception ex){File.WriteAllText(Path.Combine(AppPaths.Root,"migration-result.txt"),ex.ToString());Environment.ExitCode=1;}return;}
        if(args.Length==2&&args[0]=="--set-viewer"){if(!File.Exists(args[1])){Environment.ExitCode=1;return;}Directory.CreateDirectory(AppPaths.Root);File.WriteAllText(Path.Combine(AppPaths.Root,"client-path.txt"),Path.GetFullPath(args[1]));return;}
        if (args.Contains("--copy-legacy")) {
            Directory.CreateDirectory(AppPaths.Root);
            try {File.WriteAllText(Path.Combine(AppPaths.Root,"migration-result.txt"),Migration.Copy(Path.Combine(PortableDataPaths.LocalData(),"Y2Kable.IRMapper"),Path.Combine(PortableDataPaths.LocalData(),"SenSuiMargin")));}
            catch(Exception ex){File.WriteAllText(Path.Combine(AppPaths.Root,"migration-result.txt"),ex.ToString());Environment.ExitCode=1;}
            return;
        }
        if(args.Contains("--inspect-displays")) {
            Directory.CreateDirectory(AppPaths.Root);
            var report=Displays.All().Select(t=>new {t.Name,t.Identity,t.Device,Current=DisplayModes.Current(t.Device),Modes=DisplayModes.List(t.Device)}).ToList();
            AppPaths.Save("display-inspection.json",report);return;
        }
        if(args.Length==2&&args[0]=="--inspect-power") {
            var candidates=Displays.All().Where(t=>t.Identity.Connection.Split('|')[0].Equals(args[1],StringComparison.OrdinalIgnoreCase)).ToList();
            if(candidates.Count!=1)throw new InvalidOperationException("Power inspection requires one matching hardware identity.");
            AppPaths.Save("power-inspection.json",new {Time=DateTime.Now,ReadOnly=true,Result=Win32MonitorPower.InspectPower(candidates[0].Device)});return;
        }
        Y2Kable.Layout.LowResolutionWindows.WatchDialogs();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Contains("--tunarr-test")) { TunarrRecoveryTests.Run(); return; }
        if (args.Contains("--tunarr-process-test")) { TunarrRecoveryTests.ProcessChecks(); return; }
        if (args.Contains("--margin-test")) { MarginRenderingChecks.Run(); return; }
        if (args.Contains("--clock-test")) { ClockPanelUiChecks.Run(); return; }
        if (args.Contains("--recovery-test")) { ClientRecoveryTests.Run().GetAwaiter().GetResult(); return; }
        if (args.Contains("--theme-test")) { ThemeSelfTests.Run(); return; }
        if (args.Contains("--external-streaming-test")) { SelfTests.ExternalRouteTest(); return; }
        if (args.Contains("--self-test")) { SelfTests.Run(); return; }
        if (args.Contains("--ui-test")) { SelfTests.UI(); return; }
        try { if (TunarrRecoveryBinding.Command(args)) return; }
        catch(Exception ex) { Directory.CreateDirectory(AppPaths.Root); File.AppendAllText(Path.Combine(AppPaths.Root,"errors.log"),ex.ToString()); Environment.ExitCode=1; return; }
        bool background = args.Contains("--startup") || args.Contains("--tunarr-start") || args.Contains("--tunarr-root");
        using var instance = new Mutex(true, "Local\\Y2Ksettings", out bool first);
        if (!first) {
            if (!background && EventWaitHandle.TryOpenExisting("Local\\Y2Ksettings." + (args.Contains("--exit") ? "Exit" : "Show"), out var ev))
                using(ev) ev.Set();
            return;
        }
        if (args.Contains("--exit")) return;
        var diagnostics = new SettingsCrashLog(background);
        try {
            ViewerSettings.Initialize();
            using var wakeHotkey = new DisplayWakeHotkey();
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\Y2Ksettings.Show");
            using var exit = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\Y2Ksettings.Exit");
            var form = new MapperForm(background, show, exit);
            string reason = "message loop ended";
            form.FormClosed += (_, e) => reason = form.ExitRequestDescription ?? e.CloseReason.ToString();
            Application.Run(form);
            diagnostics.End("Normal exit: " + reason);
        }
        catch(Exception ex) {
            diagnostics.End("Settings stopped after an exception: " + ex);
            Directory.CreateDirectory(AppPaths.Root);
            File.AppendAllText(Path.Combine(AppPaths.Root,"errors.log"), DateTime.Now + " " + ex + Environment.NewLine);
            MessageBox.Show(ex.Message, "Y2Ksettings");
        }
    }
}

internal sealed partial class MapperForm
{
    private SenSui.MarginControl? margins;
    private EventWaitHandle? marginStop;
    private TabControl? tabs;
    private Label? migrationStatus;
    internal void SetupModules()
    {
        ClientSize = new Size(920, 760);
        LowResolutionForms.Attach(this);
        var remote = Controls[0]; Controls.Remove(remote);
        tabs = new Y2Pages { Dock = DockStyle.Fill, Padding = new Point(18, 8) };
        Controls.Add(tabs);
        var home = Page("Setup");
        var panel = Column(home);
        Note(panel,"Y2Ksettings",22);
        Note(panel,"Remote, clock panel, picture margins, playback and themes. Closing this window keeps enabled tools running. Use the tray menu to Exit.");
        ActionButton(panel,"Open Windows startup settings",() => { if(!AppPaths.Testing) Process.Start(new ProcessStartInfo("ms-settings:startupapps"){UseShellExecute=true}); });
        ActionButton(panel,"Open this app's data folder",() => {Directory.CreateDirectory(AppPaths.Root);Process.Start(new ProcessStartInfo(AppPaths.Root){UseShellExecute=true});});
        ViewerSettings.BuildPlayback(home,panel);
        var remotePage=Page("Remote"); remotePage.Controls.Add(remote);
        var remoteScroll=LowResolutionForms.Scroll(remotePage,remote);
        var remoteTable=(TableLayoutPanel)remote;
        remoteTable.RowCount=9; remoteTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var importPanel=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};
        ActionButton(importPanel,"Import previous setup…",ShowRemoteImport);
        remoteTable.Controls.Add(importPanel,0,8);
        remoteTable.AutoSize=true;remoteTable.AutoSizeMode=AutoSizeMode.GrowAndShrink;remoteTable.Dock=DockStyle.Top;
        remoteTable.MinimumSize=new Size(0,560);
        Page("Margin settings"); RecreateMargins();
#if !Y2KABLE_BETA
        Page("Displays").Controls.Add(new DisplayPanel { Dock=DockStyle.Fill });
#endif
        BuildIntegration(Page("AUX"));
        Page("Themes").Controls.Add(new ThemesPage());
        var streams=Page("External Video");StreamsPage.Build(streams);
        var maintenance=Page("Maintenance");ClientRecovery.Build(maintenance,Column(maintenance));
        BuildClockPanel(Page("Clock"));
        ApplyY2KableAppearance();
        Shown += (_,__) => {
            LowResolutionForms.Constrain(this,Screen.FromHandle(Handle).WorkingArea);
            margins?.StartBackground();
        };
        FormClosed += (_,__) => { margins?.Close(); margins?.Dispose(); marginStop?.Dispose(); };
    }
    private void ShowRemoteImport()
    {
        using var dialog=new Form{Text="Import previous setup",Size=new Size(620,430),MinimumSize=new Size(450,360),StartPosition=FormStartPosition.CenterParent,BackColor=BackColor,ForeColor=ForeColor,Font=Font};
        LowResolutionForms.Attach(dialog);
        var panel=Column(dialog);
        Note(panel,"Import previous setup",15);
        Note(panel,"Import profiles and margins from the old tools. Existing settings are kept.");
        ActionButton(panel,"Copy existing settings…", async () => {
            await End();
            try {
                string remoteRoot = Path.Combine(PortableDataPaths.LocalData(),"Y2Kable.IRMapper");
                string marginRoot = Path.Combine(PortableDataPaths.LocalData(),"SenSuiMargin");
                migrationStatus!.Text = Migration.Copy(remoteRoot, marginRoot);
                LoadSettings(); RefreshRows(); RecreateMargins();
            } catch(Exception ex) { migrationStatus!.Text = "Copy stopped: " + ex.Message; }
        });
        migrationStatus = Note(panel,"Copying settings does not take over the USB receiver or turn picture margins on.");
        ActionButton(panel,"Use the remote here", async () => {
            if (AppPaths.Testing) return;
            if (EventWaitHandle.TryOpenExisting("Local\\Y2Kable.IRMapper.Exit",out var ev)) using(ev) ev.Set();
            for(int i=0;i<30 && Process.GetProcessesByName("Y2Kable.IRMapper").Length>0;i++) await Task.Delay(100);
            if(Process.GetProcessesByName("Y2Kable.IRMapper").Length>0) { migrationStatus.Text="The original Remote is still running. Exit it from its tray, then try again."; return; }
            string recovery = Path.Combine(PortableDataPaths.LocalData(),"Y2Kable.IRMapper","receiver-recovery.txt");
            if(File.Exists(recovery)) { migrationStatus.Text="The original Remote has an unfinished receiver recovery. Reopen and cleanly exit it before switching."; return; }
            Begin(); dialog.Close();
        });
        dialog.ShowDialog(this);
    }
    private TabPage Page(string name) { var p=new TabPage(name){BackColor=BackColor,ForeColor=ForeColor};tabs!.TabPages.Add(p);return p; }
    internal static FlowLayoutPanel Column(Control parent) {
        var p=new FlowLayoutPanel { Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,AutoScrollMargin=new Size(0,12),Padding=new Padding(12) };parent.Controls.Add(p);p.SizeChanged+=(_,_)=>LowResolutionForms.FitColumn(p);p.ControlAdded+=(_,_)=>LowResolutionForms.FitColumn(p);p.VisibleChanged+=(_,_)=>{if(p.Visible){LowResolutionForms.FitColumn(p);if(p.IsHandleCreated)p.BeginInvoke(new Action(()=>{if(!p.IsDisposed)LowResolutionForms.UpdateExtent(p);}));}};
        bool queued=false;p.Layout+=(_,_)=>{if(!queued&&p.IsHandleCreated){queued=true;p.BeginInvoke(new Action(()=>{try{if(!p.IsDisposed)LowResolutionForms.UpdateExtent(p);}finally{queued=false;}}));}};return p;
    }
    internal static Label Note(FlowLayoutPanel p,string text,float size=11) {
        var l=new Label { Text=text,AutoSize=true,MaximumSize=new Size(800,0),Margin=new Padding(0,0,0,16),Font=new Font("Segoe UI",size) };p.Controls.Add(l);return l;
    }
    internal static Button ActionButton(FlowLayoutPanel p,string text,Action action) {
        var b=new Y2Button {Text=text,AutoSize=true,MinimumSize=new Size(150,34),ForeColor=Color.Black,BackColor=Color.FromArgb(214,222,228),Margin=new Padding(0,0,8,12)};
        b.Click+=(_,__)=> {try{action();}catch(Exception ex){MessageBox.Show(ex.Message,"Y2Ksettings");}};p.Controls.Add(b);return b;
    }
    private void RecreateMargins() {
        if(tabs==null || tabs.TabPages.Count<3) return;
        margins?.Close(); margins?.Dispose(); marginStop?.Dispose();
        marginStop=new EventWaitHandle(false,EventResetMode.AutoReset);
        margins=new SenSui.MarginControl(marginStop){TopLevel=false,FormBorderStyle=FormBorderStyle.None,Dock=DockStyle.Fill,BackColor=BackColor,ForeColor=ForeColor,AutoScroll=true};
        foreach(Button button in margins.Controls.OfType<Button>()){button.ForeColor=Color.Black;button.BackColor=Color.FromArgb(214,222,228);}
        tabs.TabPages[2].Controls.Clear();tabs.TabPages[2].Controls.Add(margins);LowResolutionForms.Scroll(tabs.TabPages[2],margins,510,565);margins.Show();
        if(IsHandleCreated)margins.StartBackground();
    }
    private void BuildIntegration(TabPage page) => ViewerSettings.Build(page);
    internal bool TestTrayLifecycle() { Show();Close();bool hidden=!Visible&&!IsDisposed;ShowSettings();bool reopened=Visible&&!IsDisposed;closing=true;Close();return hidden&&reopened&&IsDisposed; }
}

internal static class Migration
{
    internal static string Copy(string oldRemote,string oldMargin)
    {
        string stamp=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string backup=Path.Combine(AppPaths.Root,"MigrationBackups",stamp);
        Directory.CreateDirectory(backup);
        int count=0;
        string imported=Path.Combine(AppPaths.RemoteRoot,"Profiles","Imported-"+stamp);
        if(Directory.Exists(oldRemote)) {
            CopyTree(oldRemote,Path.Combine(backup,"Remote"));
            Directory.CreateDirectory(imported);
            foreach(string file in Directory.Exists(Path.Combine(oldRemote,"Profiles"))?Directory.GetFiles(Path.Combine(oldRemote,"Profiles"),"*.json",SearchOption.AllDirectories):Array.Empty<string>()) {
                string dest=Path.Combine(imported,Path.GetRelativePath(Path.Combine(oldRemote,"Profiles"),file));Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.Copy(file,dest,false);count++;
            }
            string active=Path.Combine(oldRemote,"last-profile.txt");
            string source=File.Exists(active)?File.ReadAllText(active).Trim():"";
            if(source.Length>0&&!Path.IsPathRooted(source))source=Path.Combine(oldRemote,source);
            if(!File.Exists(source))source=Path.Combine(oldRemote,"buttons.json");
            if(File.Exists(source)) {
                // Validate the active profile before any profile is selected in the new app.
                string target=Path.Combine(imported,"Current remote.json");
                File.Copy(source,target,false);
                var validator=new ProfileStore(Path.Combine(backup,"Validation"));
                var mappings=validator.Import(target);
                bool hasBindings=new ProfileStore().Load().Count>0;
                if(!hasBindings) {new ProfileStore().SaveAs(target,mappings);}
                count++;
            }
        }
        string oldFile=Path.Combine(oldMargin,"settings.txt"),newFile=Path.Combine(AppPaths.Root,"SenSuiMargin","settings.txt");
        if(File.Exists(oldFile)) {Directory.CreateDirectory(Path.Combine(backup,"SenSuiMargin"));File.Copy(oldFile,Path.Combine(backup,"SenSuiMargin","settings.txt"));Directory.CreateDirectory(Path.GetDirectoryName(newFile)!);if(!File.Exists(newFile)){File.Copy(oldFile,newFile);count++;}}
        return count==0?"No settings found to copy. You can load a Remote profile manually.":$"Copied {count} settings/profile files. Originals and any existing Y2Ksettings mappings are preserved. Imported profiles are available through Load Profile.";
    }
    private static void CopyTree(string source,string dest) {Directory.CreateDirectory(dest);foreach(string f in Directory.GetFiles(source))File.Copy(f,Path.Combine(dest,Path.GetFileName(f)));foreach(string d in Directory.GetDirectories(source))CopyTree(d,Path.Combine(dest,Path.GetFileName(d)));}
}
