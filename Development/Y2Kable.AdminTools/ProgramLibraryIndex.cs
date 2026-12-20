using System.IO;
using System.Text.Json;

namespace Y2Kable.AdminTools;

public static class ProgramLibraryIndex
{
    public const string LegacyCatalog = "<configured-legacy-library>";
    public static IReadOnlyList<PlacementAnchor> Load(string mediaRoot = ProgramImportService.MediaRoot, string? catalogPath = LegacyCatalog, string? catalogRoot = null)
    {
        var runtime = Y2Kable.Core.Y2KableRuntimeConfig.Load();
        if (mediaRoot == ProgramImportService.MediaRoot) mediaRoot = runtime.MediaRoot;
        if (catalogPath == LegacyCatalog) catalogPath = runtime.LegacyLibraryPath;
        var entries = new Dictionary<string, PlacementAnchor>(StringComparer.OrdinalIgnoreCase);
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(mediaRoot == runtime.MediaRoot)
        { using var retainedLibrary = new Y2Kable.Library.LibraryMaintenance(); hidden.UnionWith(retainedLibrary.Load().Forgotten); }
        var catalog = catalogRoot ?? (catalogPath is not null ? Path.Combine(Path.GetDirectoryName(catalogPath)!, "Programs") : null);
        var manifests = new List<(string Folder, ProgramImportService.ProgramManifest Manifest)>();
        if (catalog is not null && Directory.Exists(catalog))
            foreach (var path in Directory.EnumerateFiles(catalog, "*.json"))
                if (ProgramImportService.ReadManifest(path) is { } m && m.ResolveFolder(mediaRoot) is { } folder)
                    manifests.Add((folder, m));
        if (Directory.Exists(mediaRoot))
            foreach (var path in Directory.EnumerateFiles(mediaRoot, ".y2kable-program.json", SearchOption.AllDirectories))
                if (ProgramImportService.ReadManifest(path) is { } m) manifests.Add((Path.GetDirectoryName(path)!, m));
        foreach (var entry in manifests.OrderByDescending(e => e.Manifest.UpdatedAt).DistinctBy(e => e.Manifest.ProgramId))
        {
            var manifest = entry.Manifest;
            foreach(var relative in manifest.DeletedRelativePaths)
                if(SafeCombine(entry.Folder,relative) is {} deleted)hidden.Add(deleted);
            foreach (var item in manifest.Items)
            {
                var full = SafeCombine(entry.Folder, item.RelativePath);
                if (full is null || !File.Exists(full) || hidden.Contains(full)) continue;
                if (!manifest.Enabled || !item.Enabled) { hidden.Add(full); continue; }
                entries[full] = new(item.Id, manifest.Title, item.Title, item.Season, item.Episode, full, Y2Kable.Core.ProgramMediaLocation.RelativeOrAbsolute(mediaRoot, full));
            }
        }
        if (catalogPath is not null && File.Exists(catalogPath))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(catalogPath));
            if (document.RootElement.TryGetProperty("items", out var items))
            foreach (var item in items.EnumerateArray())
            {
                var relative = item.TryGetProperty("relativePath", out var r) ? r.GetString() : null;
                var full = relative is null ? null : SafeCombine(mediaRoot, relative);
                if (full is null || !File.Exists(full) || entries.ContainsKey(full) || hidden.Contains(full)) continue;
                var nfo = ProgramImportService.LoadNfo(Path.ChangeExtension(full, ".nfo"));
                var showFolder = relative!.Replace('\\', '/').Split('/')[0];
                var title = nfo?.Element("title")?.Value ?? Path.GetFileNameWithoutExtension(full);
                var show = nfo?.Element("showtitle")?.Value ?? ProgramImportService.LoadNfo(Path.Combine(mediaRoot, showFolder, "tvshow.nfo"))?.Element("title")?.Value ?? showFolder;
                var id = nfo?.Elements("uniqueid").FirstOrDefault(e => (string?)e.Attribute("type") == "y2kable")?.Value
                    ?? ProgramImportService.StableItemId(showFolder, Path.GetRelativePath(Path.Combine(mediaRoot, showFolder), full));
                entries[full] = new(id, show, title,
                    int.TryParse(nfo?.Element("season")?.Value, out var season) ? season : null,
                    int.TryParse(nfo?.Element("episode")?.Value, out var episode) ? episode : null, full, relative);
            }
        }
        return entries.Values.OrderBy(a => a.ShowTitle).ThenBy(a => a.Season).ThenBy(a => a.Episode).ThenBy(a => a.Title).ToArray();
    }
    public static string? SafeCombine(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return null;
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
