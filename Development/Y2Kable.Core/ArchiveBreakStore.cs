using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Y2Kable.Core;

public sealed record ArchiveBreakEntry(string Id, string Fingerprint, string Generation, string Show, string Title, string Url, double DurationMs)
{
    public int Version { get; init; } = NaturalBreakMetadata.CurrentVersion;
    public string State { get; init; } = "Queued";
    public int Attempts { get; init; }
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset RetryAfter { get; init; }
    public string Progress { get; init; } = "";
    public string? Error { get; init; }
    public string RemoteRevision { get; init; } = "";
    public DateTimeOffset SourceChecked { get; init; }
    public NaturalBreakCandidate[] Candidates { get; init; } = [];
    public double[] Suitable() => State == "Ready" ? Candidates.Where(c => c.Confidence >= .8).Select(c => c.PositionMs).Order().ToArray() : [];
}

// Host-owned metadata, separate from both the remote videos and channel schedules.
public sealed class ArchiveBreakStore
{
    public string Root { get; }
    public ArchiveBreakStore(string? brandingRoot = null) => Root = Path.Combine(brandingRoot ?? new ChannelBrandingStore().Root, "Archive Breaks");
    static string Fingerprint(ArchiveVideo v) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { v.Url, v.DurationMs, v.SourceRevision, Version = NaturalBreakMetadata.CurrentVersion }))));
    string PathFor(string id)
    {
        if (id.Length != 64 || id.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("Invalid Archive identity.");
        return Path.Combine(Root, id + ".json");
    }
    public ArchiveBreakEntry? Read(string id)
    {
        var path = PathFor(id);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) return null;
            var value = JsonSerializer.Deserialize<ArchiveBreakEntry>(File.ReadAllText(path));
            return value is not null && value.Id == id && value.Version == NaturalBreakMetadata.CurrentVersion && value.Candidates is not null &&
                double.IsFinite(value.DurationMs) && value.DurationMs > 0 && value.Candidates.All(c => c is not null && double.IsFinite(c.PositionMs) && c.PositionMs > 0 && c.PositionMs < value.DurationMs && double.IsFinite(c.Confidence) && c.Confidence >= 0 && c.Confidence <= 1) ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public ArchiveBreakEntry? Load(ArchiveVideo video)
    {
        if (video.IsLibrary || video.Kind != "Episode") return null;
        var entry = Read(video.Id);
        return entry?.Fingerprint == Fingerprint(video) ? entry : null;
    }
    public ArchiveBreakEntry Ensure(ArchiveVideo video, bool rescan = false)
    {
        if (video.IsLibrary || video.Kind != "Episode") throw new ArgumentException("Only Internet Archive episodes need this queue.");
        video.Validate();
        return Change(video.Id, old => !rescan && old?.Fingerprint == Fingerprint(video) ? old :
            new(video.Id, Fingerprint(video), Guid.NewGuid().ToString("N"), video.Show, video.Title, video.Url, video.DurationMs) { RemoteRevision = video.SourceRevision })!;
    }
    public ArchiveBreakEntry? Update(ArchiveBreakEntry expected, Func<ArchiveBreakEntry, ArchiveBreakEntry> change) =>
        Change(expected.Id, old => old?.Generation == expected.Generation ? change(old) with { Updated = DateTimeOffset.UtcNow } : old);
    ArchiveBreakEntry? Change(string id, Func<ArchiveBreakEntry?, ArchiveBreakEntry?> change)
    {
        Directory.CreateDirectory(Root);
        using var gate = new FileStream(Path.Combine(Root, "queue.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var old = Read(id); var next = change(old);
        if (next == old || next is null) return next;
        var path = PathFor(id); var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(next)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return next;
    }
    public static ArchiveVideo[] ActiveVideos(ChannelBrandingStore branding)
    {
        if (!Directory.Exists(branding.Root)) return [];
        return Directory.EnumerateFiles(branding.Root, "*.json").Where(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out _))
            .SelectMany(f => branding.Load(Path.GetFileNameWithoutExtension(f))?.Archive?.Videos ?? [])
            .Where(v => v.Enabled && !v.IsLibrary && v.Kind == "Episode").DistinctBy(v => v.Id).ToArray();
    }
}
