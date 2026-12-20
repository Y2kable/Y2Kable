using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Y2Kable.Core;

public sealed record NetworkBumper(string Asset, string Title, string TunarrId, double DurationMs)
{
    public ArchiveMedia? ArchiveSource { get; init; }
    public void Validate()
    {
        ArchiveSource?.Validate();
        if (!NetworkBumperAssets.IsId(Asset) || !Guid.TryParse(TunarrId, out _) ||
            !double.IsFinite(DurationMs) || DurationMs <= 0 || DurationMs > 3600000)
            throw new ArgumentException("Choose a playable opening bumper no longer than one hour.");
    }
}

// Assets are copied, immutable files in a dedicated source, never mixed into the ad pool.
public sealed class NetworkBumperAssets(string root)
{
    public string Root => root;
    public static readonly string[] Extensions = [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".mpg", ".mpeg", ".m4v", ".ts", ".m2ts"];
    public static bool IsId(string id) => id.Length > 65 && id[..64].All(Uri.IsHexDigit) && Extensions.Contains(id[64..]);
    public string PathFor(string id) => IsId(id) ? Path.Combine(root, id[..64], "Opening bumper" + id[64..]) : throw new ArgumentException("Invalid bumper identity.");
    public bool ContainsPath(string path) => Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    public async Task<string> ImportAsync(string source, CancellationToken token)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(extension)) throw new IOException("Choose a supported video file.");
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token)).ToLowerInvariant();
        var id = hash + extension; var target = PathFor(id);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target))
        {
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                input.Position = 0;
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    await input.CopyToAsync(output, token);
                File.Move(temp, target, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        return id;
    }
}

public sealed record NetworkSpan(double StartMs, double EndMs, string? Asset, bool Bumper)
{
    public string? NetworkKey { get; init; }
    public bool ProgramIntro { get; init; }
}
public sealed record NetworkTimeline(long ChannelStartMs, double DurationMs, NetworkSpan[] Spans)
{
    public NetworkSpan? At(DateTimeOffset time)
    {
        if (DurationMs <= 0) return null;
        var offset = ((time.ToUnixTimeMilliseconds() - ChannelStartMs) % DurationMs + DurationMs) % DurationMs;
        // Spans are ordered. Binary search avoids walking a two-week lineup every UI tick.
        int low = 0, high = Spans.Length - 1;
        while (low <= high)
        {
            int mid = (low + high) / 2; var span = Spans[mid];
            if (offset < span.StartMs) high = mid - 1;
            else if (offset >= span.EndMs) low = mid + 1;
            else return span;
        }
        return null;
    }
    // Planner annotations never leave Y2Kable; Tunarr receives ordinary content/flex entries.
    public static NetworkSpan[] Extract(JsonArray lineup)
    {
        var spans = new List<NetworkSpan>(); double elapsed = 0;
        foreach (var node in lineup.OfType<JsonObject>())
        {
            var duration = ClockScheduleStore.Duration(node);
            var asset = node["_networkAsset"]?.GetValue<string>();
            var bumper = node["_networkBumper"]?.GetValue<bool>() == true;
            var key = node["_networkKey"]?.GetValue<string>();
            var intro=node["_programIntro"]?.GetValue<bool>()==true;node.Remove("_programIntro");
            node.Remove("_networkAsset"); node.Remove("_networkBumper"); node.Remove("_networkKey");
            if (spans.LastOrDefault() is {} last && last.Asset == asset && last.Bumper == bumper && last.NetworkKey == key && last.ProgramIntro == intro)
                spans[^1] = last with { EndMs = elapsed + duration };
            else spans.Add(new(elapsed, elapsed + duration, asset, bumper) { NetworkKey = key, ProgramIntro=intro });
            elapsed += duration;
        }
        return spans.ToArray();
    }
}
