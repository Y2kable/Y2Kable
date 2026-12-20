using System.IO;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    ReturnToTvHotkey? _returnToTvHotkey;
    ReturnToTvShortcut? _returnToTvShortcut;
    long _returnToTvWriteTicks;
    DispatcherTimer? _returnToTvTimer;
    HwndSource? _returnToTvSource;
    void InitializeReturnToTvShortcut()
    {
        SourceInitialized += (_, _) =>
        {
            _returnToTvSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _returnToTvSource?.AddHook(ReturnToTvMessage);
            ReloadReturnToTvShortcut();
            _returnToTvTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _returnToTvTimer.Tick += (_, _) => ReloadReturnToTvShortcut();
            _returnToTvTimer.Start();
        };
        Closed += (_, _) => { _returnToTvTimer?.Stop(); _returnToTvHotkey?.Dispose(); _returnToTvSource?.RemoveHook(ReturnToTvMessage); };
    }
    void ReloadReturnToTvShortcut()
    {
        var folder = Path.GetDirectoryName(ScreenFitOptionsPath)!;
        try
        {
            var next = ReturnToTvShortcut.Load(folder);
            var path = Path.Combine(folder, "return-to-tv.json");
            var writeTicks = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            if (next == _returnToTvShortcut && writeTicks == _returnToTvWriteTicks) return;
            _returnToTvHotkey?.Dispose();
            _returnToTvShortcut = next;
            _returnToTvWriteTicks = writeTicks;
            _returnToTvHotkey = new ReturnToTvHotkey(new WindowInteropHelper(this).Handle, next);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "return-to-tv-status.json"), JsonSerializer.Serialize(new { Shortcut = next, ProcessId = Environment.ProcessId, Registered = _returnToTvHotkey.Registered, Error = _returnToTvHotkey.Error }));
            PlaybackDiagnostics.Write("return-to-tv-shortcut", new { enabled = next.Enabled, registered = _returnToTvHotkey.Registered, error = _returnToTvHotkey.Error });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { PlaybackDiagnostics.Write("return-to-tv-settings-unavailable", new { exception = ex.GetType().Name }); }
    }
    nint ReturnToTvMessage(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == ReturnToTvHotkey.Message && wparam == ReturnToTvHotkey.Id && _returnToTvHotkey?.Registered == true)
        {
            handled = true;
            if (!_auxActive || _residentHidden) return 0;
            // Existing AUX teardown stops the disc, preserves Station's game,
            // and enforces bedtime/power restrictions before resuming television.
            LeaveAux(true);
            _auxInput = 1;
            ActivateForRemote();
        }
        return 0;
    }
}
