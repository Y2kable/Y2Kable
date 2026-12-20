using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Y2Kable.Recovery;

// The existing Tunarr state/engine is hosted by Settings, not a second process.
internal sealed class TunarrRecoveryService : IDisposable
{
    readonly RecoveryStore store;
    readonly RecoveryEngine engine;
    readonly SemaphoreSlim operation = new(1, 1);
    readonly Mutex ownership;
    readonly System.Threading.Timer timer;
    readonly Func<bool> shuttingDown;
    volatile bool disposed;
    string error = "";
    internal string Status => error.Length > 0 ? "Recovery unavailable: " + error : engine.Status;
    internal string Root => store.Root;
    internal TunarrRecoveryService(string root, Func<bool> shutdown, IServerHost? host = null, bool automatic = true)
    {
        store = new(root); shuttingDown = shutdown;
        ownership = new Mutex(true, store.MutexName + ".Instance", out var first);
        if (!first) { ownership.Dispose(); throw new IOException("Another recovery controller is still running."); }
        engine = new(store, host ?? new ServerHost(root), () => disposed || shutdown());
        timer = new System.Threading.Timer(async _ => await CheckAsync(), null,
            automatic ? 0 : Timeout.Infinite, automatic ? 2000 : Timeout.Infinite);
    }
    internal async Task CheckAsync()
    {
        if (disposed || !await operation.WaitAsync(0).ConfigureAwait(false)) return;
        try { if (!disposed) { engine.Tick(DateTimeOffset.UtcNow); error = ""; } }
        catch (Exception ex) { Report(ex); }
        finally { operation.Release(); }
    }
    void Report(Exception ex)
    {
        if (error == ex.Message) return;
        error = ex.Message;
        try { store.Log("Settings recovery: " + error); } catch { }
    }
    internal async Task StartAsync()
    {
        await operation.WaitAsync().ConfigureAwait(false);
        try {
            if (disposed || shuttingDown()) return;
            store.Request(true); engine.Tick(DateTimeOffset.UtcNow); error = "";
        } catch (Exception ex) { Report(ex); throw; }
        finally { operation.Release(); }
    }
    internal async Task StopAsync(bool restart = false, Func<Task>? stopOverride = null)
    {
        await operation.WaitAsync().ConfigureAwait(false);
        try {
            if (disposed || shuttingDown()) return;
            store.Request(false);
            if (stopOverride != null) await stopOverride().ConfigureAwait(false);
            else {
                var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell/v1.0/powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "RemoteSigned", "-File", Path.Combine(Root, "Stop-Y2Kable.ps1"), "-TunarrOnly" }) psi.ArgumentList.Add(arg);
                using var process = Process.Start(psi) ?? throw new IOException("Tunarr shutdown could not start.");
                await process.WaitForExitAsync().ConfigureAwait(false);
                if (process.ExitCode != 0) throw new IOException("Tunarr could not close normally. Recovery remains paused; see shutdown.log.");
            }
            if (restart && !disposed && !shuttingDown()) store.Request(true);
            if (!disposed) engine.Tick(DateTimeOffset.UtcNow);
            error = "";
        } catch (Exception ex) { Report(ex); throw; }
        finally { operation.Release(); }
    }
    public void Dispose()
    {
        // Called on the owning UI thread. Pending work sees disposed before any restart.
        disposed = true; timer.Dispose();
        operation.Wait();
        try { ownership.ReleaseMutex(); ownership.Dispose(); }
        finally { operation.Release(); }
    }
}

internal static class TunarrRecoveryBinding
{
    internal static string? RequestedRoot;
    static string FilePath => Path.Combine(AppPaths.Root, "host-recovery.json");
    sealed record Binding(string Root, string SettingsExecutable);
    internal static string Validate(string root)
    {
        root = Path.GetFullPath(root);
        if (!File.Exists(Path.Combine(root, "server-config.json"))) throw new IOException("The Host installation settings are missing.");
        return root;
    }
    internal static void Remember(string root)
    {
        root = Validate(root);
        AppPaths.Save("host-recovery.json", new Binding(root, Environment.ProcessPath!));
        RequestedRoot = root;
    }
    internal static string? Resolve()
    {
        if (AppPaths.Testing) return RequestedRoot;
        if (RequestedRoot != null) return Validate(RequestedRoot);
        if (File.Exists(FilePath)) {
            var saved = JsonSerializer.Deserialize<Binding>(File.ReadAllText(FilePath));
            if (saved != null && string.Equals(saved.SettingsExecutable, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return Validate(saved.Root);
        }
        // Normal bundled/legacy layouts. A Client receipt must never acquire Host recovery.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent) {
            var receipt = Path.Combine(dir.FullName, "y2kable-installation.json");
            if (!File.Exists(receipt)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(receipt));
            if (doc.RootElement.GetProperty("Role").GetString() != "Host") return null;
            var settings = doc.RootElement.GetProperty("Components").GetProperty("Settings").GetString();
            if (string.Equals(Path.GetFullPath(settings!), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)) return Validate(dir.FullName);
            return null;
        }
        return null;
    }
    internal static bool Command(string[] args)
    {
        foreach (var command in new[] { "--tunarr-hold", "--tunarr-start", "--tunarr-root" }) {
            var index = Array.IndexOf(args, command);
            if (index < 0) continue;
            if (index + 1 == args.Length) throw new ArgumentException("Host location is missing.");
            var root = Validate(args[index + 1]);
            if (command == "--tunarr-hold") { new RecoveryStore(root).Request(false); return true; }
            Remember(root);
            if (command == "--tunarr-start") new RecoveryStore(root).Request(true);
            return false;
        }
        return false;
    }
}

internal sealed partial class MapperForm
{
    TunarrRecoveryService? tunarrRecovery;
    readonly System.Windows.Forms.Timer recoveryUiTimer = new() { Interval = 2000 };
    volatile bool recoveryShuttingDown;
    ToolStripMenuItem? recoveryMenu;
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    internal void SetupTunarrRecovery(ContextMenuStrip menu)
    {
        recoveryMenu = new ToolStripMenuItem("Tunarr") { Visible = false };
        var status = new ToolStripMenuItem("Starting recovery…") { Enabled = false };
        recoveryMenu.DropDownItems.Add(status);
        async Task Action(Func<TunarrRecoveryService, Task> work) {
            if (tunarrRecovery == null) return;
            recoveryMenu.Enabled = false;
            try { await work(tunarrRecovery); }
            catch (Exception ex) { tray.ShowBalloonTip(7000, "Tunarr recovery", ex.Message, ToolTipIcon.Warning); }
            finally { if (!IsDisposed) recoveryMenu.Enabled = true; }
        }
        recoveryMenu.DropDownItems.Add("Start Tunarr", null, async (_, _) => await Action(r => r.StartAsync()));
        recoveryMenu.DropDownItems.Add("Stop Tunarr", null, async (_, _) => await Action(r => r.StopAsync()));
        recoveryMenu.DropDownItems.Add("Restart Tunarr", null, async (_, _) => await Action(r => r.StopAsync(true)));
        recoveryMenu.DropDownItems.Add("Open Tunarr", null, (_, _) => {
            try {
                using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(tunarrRecovery!.Root, "server-config.json")));
                var uri = new Uri(config.RootElement.GetProperty("TunarrBaseUrl").GetString()!);
                if (!uri.IsLoopback || uri.Scheme != "http") throw new IOException("The local Tunarr address is invalid.");
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            } catch (Exception ex) { tray.ShowBalloonTip(7000, "Tunarr", ex.Message, ToolTipIcon.Warning); }
        });
        recoveryMenu.DropDownItems.Add("Open recovery log", null, (_, _) => {
            try {
                var log = Path.Combine(tunarrRecovery!.Root, "StartupHelper/Recovery/recovery.log");
                var psi = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; psi.ArgumentList.Add(log); Process.Start(psi);
            } catch (Exception ex) { tray.ShowBalloonTip(7000, "Recovery log", ex.Message, ToolTipIcon.Warning); }
        });
        menu.Items.Insert(menu.Items.Count - 2, recoveryMenu);
        void Refresh() {
            if (closing || recoveryShuttingDown) return;
            try {
                var root = TunarrRecoveryBinding.Resolve();
                if (root != null && tunarrRecovery == null) tunarrRecovery = new(root, () => recoveryShuttingDown || GetSystemMetrics(0x2000) != 0);
                recoveryMenu.Visible = root != null;
                status.Text = tunarrRecovery?.Status ?? "Recovery unavailable";
                if (root != null) menu.Items[menu.Items.Count - 1].Text = "Exit Settings (ends recovery)";
            } catch (Exception ex) { recoveryMenu.Visible = true; status.Text = "Recovery unavailable: " + ex.Message; }
        }
        recoveryUiTimer.Tick += (_, _) => Refresh(); recoveryUiTimer.Start(); Refresh();
        FormClosing += (_, e) => { if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) recoveryShuttingDown = true; };
        FormClosed += (_, _) => { recoveryShuttingDown = true; recoveryUiTimer.Stop(); recoveryUiTimer.Dispose(); tunarrRecovery?.Dispose(); };
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x11) recoveryShuttingDown = true;
        if (m.Msg == 0x16) recoveryShuttingDown = m.WParam != IntPtr.Zero;
        base.WndProc(ref m);
    }
}
