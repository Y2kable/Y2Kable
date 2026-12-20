using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

internal sealed class SettingsCrashLog
{
    static readonly object Gate = new();
    static string Folder => Path.Combine(AppPaths.Root, "Diagnostics");
    internal static string LogPath => Path.Combine(Folder, "Settings.log");
    readonly string marker = Path.Combine(Folder, $"run-{Environment.ProcessId}-{Guid.NewGuid():N}.active");
    FileStream? heartbeat;
    Timer? timer;
    bool finished;

    internal SettingsCrashLog(bool background)
    {
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                foreach (var previous in Directory.EnumerateFiles(Folder, "run-*.active"))
                    ReportInterruptedRun(previous);

                heartbeat = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                Beat();
                timer = new Timer(_ => Beat(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            }
            catch (Exception) { /* Diagnostics are best effort on a read-only or full drive. */ }
            Write($"Started {(background ? "in tray" : "from desktop")}. Settings {typeof(SettingsCrashLog).Assembly.GetName().Version}; session {Path.GetFileName(marker)}");
        }
    }

    static void ReportInterruptedRun(string previous)
    {
        try
        {
            // An editor in a different Windows session may still own this marker.
            using (var stream = new FileStream(previous, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var time = File.GetLastWriteTimeUtc(previous);
                Span<byte> bytes = stackalloc byte[8];
                if (stream.Read(bytes) == bytes.Length)
                {
                    long ticks = BitConverter.ToInt64(bytes);
                    if (ticks > 0 && ticks <= DateTime.UtcNow.Ticks) time = new DateTime(ticks, DateTimeKind.Utc);
                }
                if (!Write($"Previous run ended without a recorded exit. Last heartbeat {time.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}; cause unknown. Session {Path.GetFileName(previous)}")) return;
            }
            File.Delete(previous);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void Beat()
    {
        lock (Gate)
        {
            if (finished || heartbeat == null) return;
            try
            {
                heartbeat.Position = 0;
                heartbeat.Write(BitConverter.GetBytes(DateTime.UtcNow.Ticks));
                heartbeat.Flush();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static bool Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= 512 * 1024)
                File.Move(LogPath, LogPath + ".1", true);
            if (message.Length > 32768) message = message[..32768] + " [truncated]";
            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [PID {Environment.ProcessId}] {message}{Environment.NewLine}", Encoding.UTF8);
            return true;
        }
        catch (Exception) { return false; }
    }

    void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.IsTerminating) End("Fatal managed exception: " + e.ExceptionObject);
    }

    internal void End(string reason)
    {
        lock (Gate)
        {
            if (finished) return;
            finished = true;
            var recorded = Write(reason);
            timer?.Dispose();
            try
            {
                heartbeat?.Dispose();
                if (recorded) File.Delete(marker);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        }
    }
}
