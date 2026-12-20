using System.IO;
using System.Text.Json;
using System.Xml.Linq;

namespace Y2Kable;

public sealed record ProgramContent(string Path, string Show, string Title, string Summary, bool Movie, bool Enabled, bool OnDemand, bool Adult,
    int? Season = null, int? Episode = null)
{
    public string[] ChannelIds {get;init;}=[];
    public bool OutOfRotation {get;init;}
    public bool CropTo43 { get; init; }
    public Y2Kable.Core.LanguagePreference Languages { get; init; } = new();
}

public static class ProgramContentCatalog
{
    public const string DefaultFolder = "<configured-program-catalog>";
    public const string DefaultMediaRoot = "<configured-media-root>";
    public static IReadOnlyList<ProgramContent> Load(string folder = DefaultFolder, string mediaRoot = DefaultMediaRoot,ISet<string>? removedPaths=null)
    {
        var runtime = Y2Kable.Core.Y2KableRuntimeConfig.Load();
        if (folder == DefaultFolder) folder = runtime.ProgramCatalogRoot;
        if (mediaRoot == DefaultMediaRoot) mediaRoot = runtime.MediaRoot;
        var entries = new Dictionary<string, ProgramContent>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder)) return [];
        var documents = new List<(DateTimeOffset Updated, string Id, string Json)>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                var json = File.ReadAllText(path);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Items", out _)) continue;
                documents.Add((DateTimeOffset.TryParse(Text(root, "UpdatedAt"), out var d) ? d : default, Text(root, "ProgramId") ?? path, json));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        foreach (var source in documents.OrderByDescending(d => d.Updated).DistinctBy(d => d.Id))
        {
            try
            {
                using var doc = JsonDocument.Parse(source.Json);
                var root = doc.RootElement;
                var assignments=root.TryGetProperty("Channels",out var list) && list.ValueKind==JsonValueKind.Array
                    ? list.EnumerateArray().Select(x=>Text(x,"ChannelId")).OfType<string>().ToArray() : [];
                if(assignments.Length==0 && Text(root,"ChannelId") is {Length:>0} single)assignments=[single];
                var directory = Y2Kable.Core.ProgramMediaLocation.Resolve(mediaRoot, Text(root, "LibraryRelativePath"), Text(root, "LibraryFolder"));
                if (directory is null) continue;
                if(removedPaths is not null)
                    foreach(var relative in Strings(root,"DeletedRelativePaths"))
                        if(SafePath(directory,relative) is {} deleted)removedPaths.Add(deleted);
                foreach (var item in root.GetProperty("Items").EnumerateArray())
                {
                    var full = SafePath(directory, Text(item, "RelativePath"));
                    if (full is null) continue;
                    var tags = Strings(root, "Tags").Concat(Strings(item, "Tags"))
                        .Except(Strings(item, "RemovedTags"), StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var movie = tags.Contains("movies") || item.TryGetProperty("Kind", out var kind) &&
                        ((kind.ValueKind == JsonValueKind.Number && kind.GetInt32() == 1) || (kind.ValueKind == JsonValueKind.String && kind.GetString() == "Movie"));
                    entries.TryAdd(full, new(full, Text(root, "Title") ?? "", Text(item, "Title") ?? "", Text(item, "Summary") ?? "",
                        movie, Flag(root, "Enabled") && Flag(item, "Enabled"), Flag(root, "IncludeOnDemand"), tags.Contains("adult"),
                        Number(item, "Season"), Number(item, "Episode"))
                        { ChannelIds=assignments, OutOfRotation=Flag(root,"Enabled") && !Flag(item,"Enabled"), Languages = Y2Kable.Core.LanguagePreferences.Resolve(Strings(root,"Tags"),Strings(item,"Tags")), CropTo43 = Y2Kable.Core.PlaybackCrop.Resolve(Strings(root, "Tags"), Strings(item, "Tags"), Number(item, "Season")) });
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { }
        }
        return entries.Values.ToArray();
    }
    public static string[] ReadSidecarTags(string mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath)) return [];
        try
        {
            var sidecar = Path.ChangeExtension(mediaPath, ".nfo");
            var owned = Path.ChangeExtension(mediaPath, ".Y2Kable.nfo");
            if (File.Exists(owned)) sidecar = owned;
            if (!File.Exists(sidecar)) return [];
            var root = XDocument.Load(sidecar).Root;
            if (root is null) return [];
            return root.Elements("tag").Select(node => node.Value.Trim())
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            return [];
        }
    }
    private static string? SafePath(string root, string? relative)
    {
        if (relative is null || Path.IsPathRooted(relative)) return null;
        var path = Path.GetFullPath(Path.Combine(root, relative));
        return path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }
    private static bool Flag(JsonElement element, string key) => !element.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.False;
    private static string? Text(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int? Number(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var number) ? number : null;
    private static IEnumerable<string> Strings(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!) : [];
}
