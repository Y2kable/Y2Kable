using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public sealed class ArchiveBreakScanner(ArchiveBreakStore store,
    Func<ArchiveBreakEntry, IProgress<string>, CancellationToken, Task<NaturalBreakCandidate[]>> analyze)
{
    public async Task RefreshSourceAsync(IEnumerable<ArchiveVideo> active,
        Func<string,CancellationToken,Task<ArchiveVideo[]>> load, CancellationToken stop)
    {
        // Lightweight metadata check, not a video rescan. Check one item per pass
        // and reuse its listing for all of that item's episodes.
        var group = active.GroupBy(v => v.Item).FirstOrDefault(g => g.Any(v => store.Load(v) is { State: "Ready" } e && e.SourceChecked < DateTimeOffset.UtcNow.AddDays(-1)));
        if (group is null) return;
        ArchiveVideo[]? listing = null;
        try { listing = await load("https://archive.org/details/" + Uri.EscapeDataString(group.Key), stop); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or System.Text.Json.JsonException or OperationCanceledException && !stop.IsCancellationRequested) { }
        stop.ThrowIfCancellationRequested();
        foreach (var video in group)
        {
            var entry=store.Load(video); if(entry is null || entry.State != "Ready")continue;
            var revision=listing?.FirstOrDefault(v=>v.File==video.File)?.SourceRevision;
            bool known=!string.IsNullOrWhiteSpace(revision)&&revision.Trim(':').Length>0;
            bool changed=known&&entry.RemoteRevision.Trim(':').Length>0&&entry.RemoteRevision!=revision;
            store.Update(entry,e=>e with { SourceChecked=listing is null?DateTimeOffset.UtcNow.AddHours(-23):DateTimeOffset.UtcNow,
                RemoteRevision=known?revision!:e.RemoteRevision,
                State=changed?"Queued":e.State,Generation=changed?Guid.NewGuid().ToString("N"):e.Generation,
                Candidates=changed?[]:e.Candidates,Attempts=changed?0:e.Attempts,RetryAfter=changed?default:e.RetryAfter,
                Progress=changed?"Source changed; waiting to scan again":e.Progress });
        }
    }
    // Only the host worker holding worker.lock calls this. Scanning is treated as
    // resumable work, so an interrupted file is restarted rather than marked ready.
    public async Task<bool> ScanOneAsync(IEnumerable<ArchiveVideo> active, CancellationToken stop)
    {
        var entries = active.Select(v => store.Ensure(v)).ToArray();
        var next = entries.Where(e => e.State != "Ready" && e.RetryAfter <= DateTimeOffset.UtcNow)
            .OrderBy(e => e.State == "Scanning" ? 0 : 1).ThenBy(e => e.Attempts).ThenBy(e => e.Updated).FirstOrDefault();
        if (next is null) return false;
        var scanning = store.Update(next, e => e with { State = "Scanning", Attempts = e.Attempts + 1, Progress = "Starting", Error = null });
        if (scanning?.Generation != next.Generation) return true;
        var lastProgress = DateTimeOffset.MinValue;
        try
        {
            var result = await analyze(scanning, new InlineProgress(message =>
            {
                if ((DateTimeOffset.UtcNow - lastProgress).TotalSeconds < 10) return;
                lastProgress = DateTimeOffset.UtcNow;
                store.Update(scanning, e => e with { Progress = message });
            }), stop);
            stop.ThrowIfCancellationRequested();
            if (result.Any(c => !double.IsFinite(c.PositionMs) || c.PositionMs <= 0 || c.PositionMs >= scanning.DurationMs || !double.IsFinite(c.Confidence) || c.Confidence < 0 || c.Confidence > 1)) throw new IOException("Invalid gap analysis results.");
            store.Update(scanning, e => e with { State = "Ready", Candidates = result, Progress = "Ready for the next schedule rebuild", RetryAfter = default, Error = null });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            store.Update(scanning, e => e with { State = "Queued", Progress = "Waiting for the host to resume", RetryAfter = default });
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            store.Update(scanning, e => e with { State = "Retrying", Error = ex is OperationCanceledException ? "Analysis timed out; the host will retry." : "The video could not be scanned; the host will retry.", Progress = "", RetryAfter = DateTimeOffset.UtcNow.AddMinutes(Math.Min(60, Math.Pow(2, Math.Min(e.Attempts, 6)))) });
        }
        return true;
    }
    sealed class InlineProgress(Action<string> report) : IProgress<string> { public void Report(string value) => report(value); }
}
