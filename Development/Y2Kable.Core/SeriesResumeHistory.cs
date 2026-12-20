using System.Text.Json;

namespace Y2Kable.Core;

public sealed record SeriesResumeEntry(string Series, string Path, string Title, DateTimeOffset OpenedAt);

// Independent from per-file progress: finishing a file keeps the series in the list,
// and forgetting a series does not erase progress or favorites.
public sealed class SeriesResumeHistory(string path)
{
    public const int Capacity = 20;
    private readonly object gate = new();
    public IReadOnlyList<SeriesResumeEntry> Read()
    {
        lock (gate)
        {
            try
            {
                var rows = File.Exists(path) ? JsonSerializer.Deserialize<SeriesResumeEntry[]>(File.ReadAllText(path)) ?? [] : [];
                return rows.Where(r => !string.IsNullOrWhiteSpace(r.Series) && !string.IsNullOrWhiteSpace(r.Path))
                    .OrderByDescending(r => r.OpenedAt).DistinctBy(r => r.Series.Trim(), StringComparer.OrdinalIgnoreCase).Take(Capacity).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
        }
    }
    public void Open(string series, string itemPath, string title, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(series) || string.IsNullOrWhiteSpace(itemPath)) return;
        lock (gate) Write(Read().Where(r => !Same(r.Series, series))
            .Prepend(new(series.Trim(), itemPath, title, now ?? DateTimeOffset.UtcNow)).Take(Capacity).ToArray());
    }
    public void Forget(string series) { lock (gate) Write(Read().Where(r => !Same(r.Series, series)).ToArray()); }
    private static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);
    private void Write(SeriesResumeEntry[] rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(rows));
            if (File.Exists(path)) File.Replace(pending, path, path + ".bak"); else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}
