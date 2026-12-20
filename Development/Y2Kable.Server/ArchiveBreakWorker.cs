using Y2Kable.AdminTools;
using Y2Kable.Core;
namespace Y2Kable.Server;

public sealed class ArchiveBreakWorker(ILogger<ArchiveBreakWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var branding = new ChannelBrandingStore(); var store = new ArchiveBreakStore(branding.Root);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                Directory.CreateDirectory(store.Root);
                using var owner = new FileStream(Path.Combine(store.Root, "worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                var probe = CommercialScanner.FindProbe();
                var detector = new NaturalBreakDetector(probe, Path.Combine(Path.GetDirectoryName(probe)!, "ffmpeg.exe")) { TimeLimit = TimeSpan.FromHours(2) };
                var scanner = new ArchiveBreakScanner(store, (entry, progress, token) => detector.AnalyzeRemoteAsync(entry.Url, entry.DurationMs, progress, token));
                while (!stop.IsCancellationRequested)
                {
                    var active = ArchiveBreakStore.ActiveVideos(branding);
                    await scanner.RefreshSourceAsync(active, ArchiveCatalog.LoadAllFiles, stop);
                    var worked = await scanner.ScanOneAsync(active, stop);
                    await Task.Delay(worked ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(15), stop);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
            { log.LogWarning("Archive gap worker will retry ({FailureType}).", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        }
    }
}
