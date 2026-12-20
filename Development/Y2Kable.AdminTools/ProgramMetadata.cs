using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    internal static readonly JsonSerializerOptions MetadataJson = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    internal static string StableItemId(string showFolder, string relativePath) => "y2-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes((showFolder + "/" + relativePath.Replace('\\', '/')).ToLowerInvariant())))[..32].ToLowerInvariant();
    internal static XElement? LoadNfo(string path)
    {
        return ReadMetadataNfo(path);
    }
    internal static string[] NfoTags(XElement? root) => TagRules.Clean(
        (root?.Elements("tag").Select(e => e.Value) ?? []).Concat(root?.Elements("genre").Select(e => "genre:" + e.Value) ?? []));
    internal static PlacementRule? ReadPlacement(XElement? root)
    {
        var place = root?.Element("y2kable_placement");
        return place?.Attribute("anchor")?.Value is { Length: > 0 } id
            ? new(id, place.Attribute("relation")?.Value ?? "", place.Attribute("label")?.Value ?? id, place.Attribute("path")?.Value) : null;
    }
    internal static ProgramCandidate ReadExtraMetadata(ProgramCandidate file, XElement? nfo, ManifestItem? saved, string[] inherited, string showFolder, string? showTitle = null)
    {
        var kind = saved?.Kind ?? (Enum.TryParse<ProgramItemKind>(nfo?.Element("y2kable_kind")?.Value, true, out var parsed) ? parsed
            : (nfo?.Name.LocalName == "movie" ? ProgramItemKind.Movie : file.Kind));
        var tags = saved?.Tags ?? NfoTags(nfo);
        var removed = saved?.RemovedTags ?? (nfo?.Elements("y2kable_removed_tag").Select(e => e.Value).ToArray() ?? []);
        var id = nfo?.Elements("uniqueid").FirstOrDefault(e => (string?)e.Attribute("type") == "y2kable")?.Value;
        var manualTitle = saved?.TitleManual == true || nfo?.Element("y2kable_title_manual")?.Value == "true";
        var originalTitle = saved?.Title ?? file.Title;
        // Provenance (embedded/filename/saved) is not a manual override. Automatic
        // names must pass the same cleanup on both first import and later edits.
        var title = manualTitle ? originalTitle : kind == ProgramItemKind.Episode
            ? CleanAutomaticEpisodeTitle(originalTitle, showTitle ?? CleanTitleAnnotations(showFolder))
            : CleanTitleAnnotations(originalTitle);
        if (!manualTitle && string.IsNullOrWhiteSpace(title)) title = showTitle ?? CleanTitleAnnotations(showFolder);
        return file with
        {
            ItemId = saved?.Id ?? id ?? StableItemId(showFolder, file.RelativePath), Kind = kind,
            Season = kind == ProgramItemKind.Episode ? saved?.Season ?? file.Season : null,
            Episode = kind == ProgramItemKind.Episode ? saved?.Episode ?? file.Episode : null,
            Title = title,
            TitleSource = saved?.TitleSource ?? nfo?.Element("y2kable_title_source")?.Value ??
                (!string.IsNullOrWhiteSpace(saved?.Title) || !string.IsNullOrWhiteSpace(nfo?.Element("title")?.Value) ? "saved" : file.TitleSource),
            TitleNeedsSave = !manualTitle && (title != originalTitle || (nfo?.Element("title")?.Value is string nfoTitle && nfoTitle != title && CleanTitleAnnotations(nfoTitle) == title)),
            Summary = saved?.Summary ?? nfo?.Element("plot")?.Value,
            MetadataSource = saved?.MetadataSource ?? nfo?.Element("y2kable_description_source")?.Value,
            ExternalMetadataId = saved?.ExternalMetadataId ?? nfo?.Elements("uniqueid").FirstOrDefault(e => (string?)e.Attribute("type") == "tvmaze")?.Value,
            SummaryManual = saved?.SummaryManual == true || nfo?.Element("y2kable_description_manual")?.Value == "true",
            TitleEdited = manualTitle,
            Tags = tags, RemovedTags = removed, InheritedTags = inherited,
            Placement = saved?.Placement ?? ReadPlacement(nfo),
            IsIncluded = saved?.Enabled ?? true,
            IsRecognized = !string.IsNullOrWhiteSpace(title)
        };
    }
    internal static void SetNfoTags(XElement root, IEnumerable<string> tags, IEnumerable<string>? removed = null)
    {
        root.Elements("tag").Remove(); root.Elements("genre").Remove(); root.Elements("y2kable_removed_tag").Remove();
        foreach (var tag in TagRules.ForStorage(tags))
            root.Add(tag.StartsWith("genre:", StringComparison.OrdinalIgnoreCase) ? new XElement("genre", tag[6..]) : new XElement("tag", tag));
        foreach (var tag in removed ?? []) root.Add(new XElement("y2kable_removed_tag", tag));
    }
    internal static void ApplyExtraNfoFields(XElement root, ProgramCandidate file, bool all)
    {
        if (!string.IsNullOrWhiteSpace(file.ItemId))
        {
            var identity = root.Elements("uniqueid").FirstOrDefault(e => (string?)e.Attribute("type") == "y2kable");
            if (identity is null) root.Add(new XElement("uniqueid", new XAttribute("type", "y2kable"), file.ItemId));
            else identity.Value = file.ItemId;
        }
        if (all || file.KindEdited || file.NumberingEdited)
        {
            root.Name = file.Kind == ProgramItemKind.Episode && file.Season.HasValue && file.Episode.HasValue ? "episodedetails" : "movie";
            root.SetElementValue("y2kable_kind", file.Kind.ToString());
            if (file.Kind != ProgramItemKind.Episode) { root.Elements("season").Remove(); root.Elements("episode").Remove(); }
        }
        if (all || file.SummaryEdited)
        {
            root.SetElementValue("plot", file.Summary ?? "");
            root.SetElementValue("y2kable_description_manual", file.SummaryManual ? "true" : "false");
        }
        if (file.TitleEdited) root.SetElementValue("y2kable_title_manual", "true");
        if(all || file.TitleEdited || file.TitleNeedsSave)root.SetElementValue("y2kable_title_source",file.TitleEdited?"manual":file.TitleSource);
        if (all || file.TagsEdited) SetNfoTags(root, file.EffectiveTags, file.RemovedTags);
        if (all || file.PlacementEdited)
        {
            root.Elements("y2kable_placement").Remove();
            if (file.Placement is { } p) root.Add(new XElement("y2kable_placement", new XAttribute("anchor", p.AnchorId),
                new XAttribute("relation", p.Relation), new XAttribute("label", p.AnchorLabel),
                p.AnchorLibraryPath is null ? null : new XAttribute("path", p.AnchorLibraryPath)));
        }
    }
    internal static void SaveWithBackup(string path, XDocument document)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var pending = path + $".y2kable-{suffix}.tmp";
        try { document.Save(pending); File.Replace(pending, path, path + $".y2kable-{suffix}.bak"); }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
    internal static ProgramManifest? ReadManifest(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<ProgramManifest>(File.ReadAllText(path), MetadataJson); } catch { return null; }
    }
    internal static async Task SaveJsonAtomic(string path, ProgramManifest manifest, CancellationToken token)
    {
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(manifest, MetadataJson), token);
            token.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(pending, path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
    public static string[] LoadTagBank(string? catalogRoot = null)
    {
        var folder = catalogRoot ?? Y2Kable.Core.Y2KableRuntimeConfig.Load().ProgramCatalogRoot;
        var path = Path.Combine(folder, "tag-bank.json");
        var tags = new List<string>(TagRules.Defaults);
        try { tags.AddRange(JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? []); } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        if (Directory.Exists(folder))
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            var manifest = ReadManifest(file);
            if (manifest is null) continue;
            tags.AddRange(manifest.Tags); tags.AddRange(manifest.Items.SelectMany(i => i.Tags ?? []));
        }
        return TagRules.Clean(tags);
    }
    public static string? ValidatePlacements(IReadOnlyList<ProgramCandidate> files, IReadOnlyList<PlacementAnchor> library)
    {
        if (!files.Any(f => f.IsIncluded && f.Placement != null)) return null;
        if (files.Any(f => string.IsNullOrWhiteSpace(f.ItemId)) || files.Select(f => f.ItemId).Distinct().Count() != files.Count)
            return "The preview has conflicting item identities. Rescan before setting placement.";
        var all = files.ToDictionary(f => f.ItemId, StringComparer.Ordinal);
        var available = library.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var file in files.Where(f => f.IsIncluded && f.Placement != null))
        {
            var rule = file.Placement!;
            if (rule.Relation is not ("Before" or "After")) return $"Choose Before or After for {file.Title}.";
            if (rule.AnchorId == file.ItemId) return $"{file.Title} cannot be placed relative to itself.";
            if (all.TryGetValue(rule.AnchorId, out var anchor))
            {
                if (!anchor.IsIncluded) continue;
                if (!anchor.IsRecognized) return $"The placement anchor for {file.Title} is excluded or needs review.";
            }
            else if (!available.Contains(rule.AnchorId)) return $"The placement anchor for {file.Title} is missing. Choose another anchor or clear Place.";
            var seen = new HashSet<string> { file.ItemId };
            var next = rule.AnchorId;
            while (all.TryGetValue(next, out var dependency))
            {
                if (!seen.Add(next)) return "The placements form a loop. Clear or change one of them.";
                if (dependency.Placement is null) break;
                next = dependency.Placement.AnchorId;
            }
        }
        return null;
    }
}
