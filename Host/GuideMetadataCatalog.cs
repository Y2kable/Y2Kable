using System.IO;
using System.Text.Json;

namespace Y2Kable;

// Indexes saved guide metadata by file path and episode identity.
internal sealed class GuideMetadataCatalog
{
    private sealed record Entry(string Path, string Show, string? Title, string? Summary, bool SummaryManual, int? Season, int? Episode, string[] Tags, bool Movie, bool CropTo43);
    private readonly List<Entry> _entries = [];
    private bool _complete = true;
    private readonly Dictionary<string, Entry> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<(int?, int?), Entry?>> _episodes = new(StringComparer.OrdinalIgnoreCase);
    private sealed class Cached { internal readonly object Gate = new(); internal string? Stamp; internal GuideMetadataCatalog? Value; internal string? AvailabilityStamp; internal Y2Kable.Library.MediaAvailability? Availability; }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Cached> Cache = new(StringComparer.OrdinalIgnoreCase);
    internal static GuideMetadataCatalog Load(string folder, string mediaRoot)
    {
        var key = Path.GetFullPath(folder) + "|" + (string.IsNullOrWhiteSpace(mediaRoot) ? "" : Path.GetFullPath(mediaRoot));
        var cached = Cache.GetOrAdd(key, _ => new Cached());
        lock (cached.Gate)
        {
            // Read only directory metadata when unchanged. Timestamp/length/name
            // checks notice edits, additions and removals without caching them away.
            var files = Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*.json").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray() : [];
            var stamp = string.Join("|", files.Select(f => $"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}"));
            if (cached.Value is not null && cached.Stamp == stamp) return cached.Value;
            var loaded = LoadUncached(folder, mediaRoot);
            if (!loaded._complete) return cached.Value ?? loaded;
            cached.Stamp = stamp; cached.Value = loaded;
            return loaded;
        }
    }
    internal static Y2Kable.Library.MediaAvailability LoadAvailability(string folder, string mediaRoot)
    {
        var key = Path.GetFullPath(folder) + "|" + (string.IsNullOrWhiteSpace(mediaRoot) ? "" : Path.GetFullPath(mediaRoot));
        var cached = Cache.GetOrAdd(key, _ => new Cached());
        lock (cached.Gate)
        {
            var files = Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*.json").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray() : [];
            var state = new FileInfo(Path.Combine(Path.GetDirectoryName(folder)!, "Maintenance", "retained.json"));
            var stamp = string.Join("|", files.Select(f => $"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}")) +
                (state.Exists ? $"|{state.Length}:{state.LastWriteTimeUtc.Ticks}" : "|no-state");
            if (cached.Availability is not null && cached.AvailabilityStamp == stamp) return cached.Availability;
            Y2Kable.Library.MediaAvailability loaded;
            try { loaded = new Y2Kable.Library.MediaAvailability(mediaRoot, folder); }
            catch (Exception ex) when (cached.Availability is not null && ex is IOException or JsonException or UnauthorizedAccessException)
            { return cached.Availability; }
            cached.AvailabilityStamp = stamp; cached.Availability = loaded;
            return loaded;
        }
    }
    private static GuideMetadataCatalog LoadUncached(string folder, string mediaRoot)
    {
        var catalog = new GuideMetadataCatalog();
        if (!Directory.Exists(folder)) return catalog;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Items", out var items)) continue;
                var parentTags = Strings(root, "Tags");
                var showRoot = Y2Kable.Core.ProgramMediaLocation.Resolve(mediaRoot, Text(root, "LibraryRelativePath"), Text(root, "LibraryFolder"));
                if (showRoot is null) continue;
                foreach (var item in items.EnumerateArray())
                {
                    var relative = Text(item, "RelativePath");
                    if (relative is null || Path.IsPathRooted(relative)) continue;
                    var full = Path.GetFullPath(Path.Combine(showRoot, relative));
                    if (!Inside(full, showRoot)) continue;
                    var ownTags = Strings(item, "Tags");
                    var hasOverride = ownTags.Any(t => t is "kids" or "movies" or "sports" || t.StartsWith("guide:", StringComparison.OrdinalIgnoreCase));
                    var inherited = hasOverride ? parentTags.Where(t => t is not ("kids" or "movies" or "sports" or "kid-safe") && !t.StartsWith("guide:", StringComparison.OrdinalIgnoreCase)) : parentTags;
                    var tags = inherited.Concat(ownTags).Except(Strings(item, "RemovedTags"), StringComparer.OrdinalIgnoreCase).ToArray();
                    var movie = Number(item, "Kind") == 1 || Text(item, "Kind") == "Movie";
                    catalog._entries.Add(new(full, Text(root, "Title") ?? "", Text(item, "Title"), Text(item, "Summary"), item.TryGetProperty("SummaryManual", out var manual) && manual.ValueKind == JsonValueKind.True, Number(item, "Season"), Number(item, "Episode"), tags, movie,
                        Y2Kable.Core.PlaybackCrop.Resolve(parentTags, ownTags, Number(item, "Season"))));
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { catalog._complete = false; /* Keep the last good snapshot and retry next time. */ }
        }
        foreach (var entry in catalog._entries)
        {
            catalog._paths.TryAdd(entry.Path, entry);
            if (!catalog._episodes.TryGetValue(entry.Show, out var episodes)) catalog._episodes[entry.Show] = episodes = [];
            var key = (entry.Season, entry.Episode);
            if (!episodes.TryAdd(key, entry)) episodes[key] = null; // ambiguous numbering must never guess
        }
        return catalog;
    }
    private Entry? FindEntry(JsonElement program, string showName)
    {
        var path = FindPath(program);
        Entry? entry = path is null ? null : _paths.GetValueOrDefault(path);
        if (entry is null && path is null && Number(program, "episodeNumber") is int episode)
        {
            var season = program.TryGetProperty("season", out var s) ? Number(s, "index") : Number(program, "seasonNumber");
            // Never use a title-only or ambiguous numbering match.
            if (_episodes.TryGetValue(showName, out var episodes)) entry = episodes.GetValueOrDefault((season, episode));
        }
        return entry;
    }
    internal (string Show, string Title) ResolveTitles(JsonElement program, string showName, string title)
    {
        var entry = FindEntry(program, showName);
        // Saved Admin Tools names are display text, not filenames. Keep punctuation and
        // intentional annotations exactly as saved instead of running release-name cleanup.
        return (string.IsNullOrWhiteSpace(entry?.Show) ? showName : entry.Show,
            string.IsNullOrWhiteSpace(entry?.Title) ? title : entry.Title);
    }
    internal bool UsesItemTitle(JsonElement program, string showName)
    {
        var entry = FindEntry(program, showName);
        if (entry is not null) return Y2Kable.Core.ProgramTitlePresentation.UsesItemTitle(entry.Tags, entry.Movie);
        var path = FindPath(program);
        return Y2Kable.Core.ProgramTitlePresentation.UsesItemTitle(
            path is null ? Strings(program, "tags") : ProgramContentCatalog.ReadSidecarTags(path).Concat(Strings(program, "tags")),
            Text(program, "type") == "movie");
    }
    internal string? ResolveSummary(JsonElement program, string showName, string? fallback)
    {
        var entry = FindEntry(program, showName);
        // Saved file metadata applies to episodes, specials and movies alike.
        // A deliberate manual clearing stays blank; otherwise retain Tunarr's fallback.
        if (entry?.SummaryManual == true)
            return string.IsNullOrWhiteSpace(entry.Summary) ? null : entry.Summary;
        return string.IsNullOrWhiteSpace(entry?.Summary) ? fallback : entry.Summary;
    }
    internal bool ResolveCrop(JsonElement program, string showName) => FindEntry(program, showName)?.CropTo43 == true;
    internal GuideCategory? Resolve(JsonElement program, string showName)
    {
        var entry = FindEntry(program, showName);
        if (entry is not null) return ClassifyTags(entry.Tags, entry.Movie) ?? GuideCategory.Television;
        var path = FindPath(program);
        // Fall back to NFO tags for files without a matching manifest entry.
        if (path is not null && ClassifyTags(ProgramContentCatalog.ReadSidecarTags(path), false) is { } sidecarCategory)
            return sidecarCategory;
        return ClassifyTags(Strings(program, "tags"), Text(program, "type") == "movie");
    }
    internal static GuideCategory? ClassifyTags(IEnumerable<string> tags, bool movie)
    {
        var set = tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (set.Contains("kids")) return GuideCategory.Kids;
        if (set.Contains("sports")) return GuideCategory.Sports;
        if (set.Contains("movies") || movie) return GuideCategory.Movie;
        if (set.Contains("guide:kids")) return GuideCategory.Kids;
        if (set.Contains("guide:sports")) return GuideCategory.Sports;
        if (set.Contains("guide:movie")) return GuideCategory.Movie;
        if (set.Contains("guide:television")) return GuideCategory.Television;
        if (set.Contains("genre:Sports")) return GuideCategory.Sports;
        if (set.Contains("genre:Children") || set.Contains("genre:Kids")) return GuideCategory.Kids;
        // Neither Animation nor kid-safe is a guide-color instruction or a parental permission check.
        return null;
    }
    private static bool Inside(string path, string root) => path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static string? Text(JsonElement node, string key) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int? Number(JsonElement node, string key) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result) ? result : null;
    private static string[] Strings(JsonElement node, string key) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var values) && values.ValueKind == JsonValueKind.Array
        ? values.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : Text(v, "name")).Where(v => v is not null).Cast<string>().ToArray() : [];
    private static string? FindPath(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "externalId", "externalKey", "filePath", "path" })
                if (Text(node, key) is string p && Path.IsPathRooted(p)) return p;
            if (node.TryGetProperty("externalIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
                foreach (var id in ids.EnumerateArray()) if (Text(id, "id") is string p && Path.IsPathRooted(p)) return p;
            foreach (var child in node.EnumerateObject()) { var found = FindPath(child.Value); if (found is not null) return found; }
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var child in node.EnumerateArray()) { var found = FindPath(child); if (found is not null) return found; }
        return null;
    }
}
