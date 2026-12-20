using System.IO;
using System.Text.Json;

namespace Y2Kable;

internal sealed record OnDemandProgress(
    string Path,
    string Title,
    string SeriesTitle,
    long PositionMs,
    long DurationMs,
    DateTimeOffset UpdatedAt);

internal sealed class OnDemandProgressStore
{
    private readonly string _filePath;
    private readonly object _gate = new();

    internal OnDemandProgressStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            BetaPaths.LocalData(),
            "Y2Kable", "on-demand-progress.json");
    }

    internal OnDemandProgress? LastResumable()
    {
        lock (_gate)
            return Load().Where(IsResumable).OrderByDescending(item => item.UpdatedAt).FirstOrDefault();
    }

    internal OnDemandProgress? ForPath(string path)
    {
        lock (_gate)
            return Load().FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && IsResumable(item));
    }

    internal void Record(OnDemandCatalogItem item, long positionMs, long durationMs)
    {
        if (string.IsNullOrWhiteSpace(item.Path) || !(Y2Kable.Core.ArchiveLibrary.IsIdentity(item.Path)||File.Exists(item.Path)) || positionMs < 1_000) return;
        lock (_gate)
        {
            var entries = Load().Where(entry => !entry.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (durationMs <= 0 || positionMs < durationMs - CompletionWindow(durationMs))
                entries.Add(new(item.Path, item.Title, item.SeriesTitle, positionMs, durationMs, DateTimeOffset.UtcNow));
            Save(entries);
        }
    }

    internal void Complete(string path)
    {
        lock (_gate)
        {
            var entries = Load().Where(entry => !entry.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList();
            Save(entries);
        }
    }

    private static bool IsResumable(OnDemandProgress item) =>
        (Y2Kable.Core.ArchiveLibrary.IsIdentity(item.Path)||File.Exists(item.Path)) && item.PositionMs >= 1_000 &&
        (item.DurationMs <= 0 || item.PositionMs < item.DurationMs - CompletionWindow(item.DurationMs));

    private static long CompletionWindow(long durationMs) => Math.Min(120_000, Math.Max(15_000, durationMs / 20));

    private List<OnDemandProgress> Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return [];
            return JsonSerializer.Deserialize<List<OnDemandProgress>>(File.ReadAllText(_filePath)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Save(List<OnDemandProgress> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var pending = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(_filePath)) File.Replace(pending, _filePath, _filePath + ".bak");
            else File.Move(pending, _filePath);
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
    }
}
