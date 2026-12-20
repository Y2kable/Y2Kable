using System.IO;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record ProgramInventoryRow(string Name, int Available, int Missing, bool Enabled, ProgramEditContext Edit)
{
    public ChannelImportOrigin? ImportOrigin { get; init; }
    // Carry the tags from this inventory read into the matching On Demand view.
    internal string[]? ArchiveProgramTags { get; init; }
    public string SourceLabel => Edit.HybridLibrarySelection?" (Media Library)":Edit.IsArchive ? " (Internet Archive)" + (ImportOrigin is {} origin ? $" ({origin.Name})" : "") : "";
    public string DisplayName => Name + SourceLabel;
    public string Status => !Enabled ? "HIDDEN" : Available == 0 ? "KEPT FOR LATER" : Missing > 0 ? "PARTLY AVAILABLE" : "READY";
    public string StatusColor => !Enabled ? "#92999F" : Missing > 0 ? "#F0C85B" : "#31C06B";
}

public static class ProgramInventory
{
    public static IReadOnlyList<ProgramInventoryRow> Load(string mediaRoot = ProgramImportService.MediaRoot,
        string? catalogRoot = null, string? legacyPath = ProgramLibraryIndex.LegacyCatalog, bool includeArchive = false)
    {
        var runtime = Y2Kable.Core.Y2KableRuntimeConfig.Load();
        if (mediaRoot == ProgramImportService.MediaRoot) mediaRoot = runtime.MediaRoot;
        if (legacyPath == ProgramLibraryIndex.LegacyCatalog) legacyPath = runtime.LegacyLibraryPath;
        var rows = new List<ProgramInventoryRow>();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var catalog = catalogRoot ?? runtime.ProgramCatalogRoot;
        using var retainedLibrary = new Y2Kable.Library.LibraryMaintenance(media:mediaRoot,catalog:catalog);
        var forgotten = retainedLibrary.Load().Forgotten.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var manifests = new List<(string Folder, ProgramImportService.ProgramManifest Manifest)>();
        if (Directory.Exists(catalog))
            foreach (var path in Directory.EnumerateFiles(catalog, "*.json"))
            {
                var m = ProgramImportService.ReadManifest(path);
                if (m is null || m.ResolveFolder(mediaRoot) is not { } folder) continue;
                manifests.Add((folder, m));
            }
        if (Directory.Exists(mediaRoot))
            foreach (var path in Directory.EnumerateFiles(mediaRoot, ".y2kable-program.json", SearchOption.AllDirectories))
                if (ProgramImportService.ReadManifest(path) is { } m) manifests.Add((Path.GetDirectoryName(path)!, m));
        foreach (var entry in manifests.OrderByDescending(e => e.Manifest.UpdatedAt).DistinctBy(e => e.Manifest.ProgramId))
        {
            var m = entry.Manifest;
            var files = m.Items.Select(i => ProgramLibraryIndex.SafeCombine(entry.Folder, i.RelativePath)).OfType<string>().Where(p => !forgotten.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0 && (m.Items.Count > 0 || m.DeletedRelativePaths.Length == 0)) continue;
            foreach (var path in files) covered.Add(path);
            var included = m.Items.Where(i => i.Enabled).Select(i => ProgramLibraryIndex.SafeCombine(entry.Folder,i.RelativePath)).OfType<string>().Where(p => !forgotten.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var available = included.Count(File.Exists);
            // Do not turn a disconnected media root into hundreds of missing-file alarms.
            var missing = Directory.Exists(entry.Folder) ? included.Length - available : 0;
            var selection = m.SelectionRelativePath is { Length: > 0 } single
                ? ProgramLibraryIndex.SafeCombine(entry.Folder, single) ?? entry.Folder : entry.Folder;
            rows.Add(new(m.Title, available, missing, m.Enabled, new(selection, entry.Folder, m.ProgramId, m.Title,
                m.MediaKind, m.Year, m.ChannelNumber, m.ChannelId, m.ScheduleMode, m.IncludeOnDemand, m.Enabled, files, m.UpdatedAt) { Channels = m.EffectiveChannels, RecoveredFromTunarr = m.RecoveredFromTunarr }));
        }
        foreach (var group in ProgramLibraryIndex.Load(mediaRoot, legacyPath, catalog).Where(e => !covered.Contains(e.FullPath))
            .GroupBy(e => e.LibraryRelativePath!.Replace('\\', '/').Split('/')[0], StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.Combine(mediaRoot, group.Key);
            var nfo = ProgramImportService.LoadNfo(Path.Combine(folder, "tvshow.nfo"));
            var name = ProgramImportService.CleanTitleAnnotations(nfo?.Element("title")?.Value ?? group.First().ShowTitle);
            var files = group.Select(e => e.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var single = files.Length == 1 && nfo is null;
            rows.Add(new(name, files.Length, 0, true, new(single ? files[0] : folder, folder,
                ProgramImportService.StableItemId(group.Key, "program"), name, single ? "movies" : "shows",
                int.TryParse(nfo?.Element("year")?.Value, out var y) ? y : null, null, null,
                ProgramImportService.LegacyScheduleMode(folder, ProgramImportService.LoadNfo(Path.ChangeExtension(files[0], ".nfo"))), true, true, files)));
        }
        if (includeArchive) rows.AddRange(ArchiveSchedulerLibrary.Inventory().Where(p=>!p.Edit.HybridLibrarySelection));
        return rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
