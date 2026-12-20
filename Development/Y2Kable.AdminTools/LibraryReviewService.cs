using System.IO;
using Y2Kable.Core;
using static Y2Kable.AdminTools.ProgramImportService;

namespace Y2Kable.AdminTools;

public sealed record LibraryReviewItem(string Status, string Name, string Folder, string Details,
    string[] Files, ProgramEditContext? Edit = null, bool CanRestore = false, bool CanAdd = false)
{
    public bool CanReview => Edit is not null || CanAdd;
    public string Count => Files.Length == 0 ? "—" : Files.Length.ToString();
}

public sealed record LibraryReviewResult(string ParentFolder, string ParentStatus, IReadOnlyList<LibraryReviewItem> Items);

/// <summary>Read-only discovery. No Tunarr calls, metadata writes, or maintenance reconciliation.</summary>
public sealed class LibraryReviewService
{
    private readonly Y2KableRuntimeConfig config;
    private readonly string parent;
    private readonly bool invalidParent;
    private readonly HashSet<string> otherMedia;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, string[]> directories = new(Paths);
    private readonly Dictionary<string, string> unavailable = new(Paths);
    private readonly List<LibraryReviewItem> rows = [];
    private readonly Dictionary<string, ProgramManifest> catalog = new(Paths);
    private readonly Dictionary<string, ProgramManifest> local = new(Paths);
    private readonly HashSet<string> videos = new(Paths);
    private readonly HashSet<string> forgotten = new(Paths);
    private readonly HashSet<string> retained = new(Paths);
    private readonly HashSet<string> blocked = new(Paths);
    private static readonly HashSet<string> Extensions = new(Paths)
        { ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".wmv", ".ts", ".m2ts", ".mpg", ".mpeg", ".webm" };

    public LibraryReviewService(Y2KableRuntimeConfig config, string? parentFolder, IEnumerable<string>? commercialFiles = null)
    {
        this.config = config; otherMedia = new(commercialFiles ?? [], Paths);
        parent = parentFolder?.Trim() ?? "";
        if (parent.Length > 0)
            try
            {
                if (!Path.IsPathFullyQualified(parent)) throw new ArgumentException("Use a complete folder location.");
                parent = Path.GetFullPath(parent);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            { invalidParent = true; }
    }

    internal static bool Inside(string path, string folder) => Paths.Equals(path, folder) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public LibraryReviewResult Check(CancellationToken token, IProgress<string>? progress = null)
    {
        directories.Clear(); unavailable.Clear(); rows.Clear(); catalog.Clear(); local.Clear(); videos.Clear(); forgotten.Clear(); retained.Clear(); blocked.Clear();
        token.ThrowIfCancellationRequested();
        // Load retained choices without running the mutating availability reconciler.
        using (var maintenance = new Y2Kable.Library.LibraryMaintenance(media: config.MediaRoot, catalog: config.ProgramCatalogRoot,
            stateRoot: Path.Combine(config.LibraryRoot, "Maintenance")))
        { var state = maintenance.Load(); forgotten.UnionWith(state.Forgotten); retained.UnionWith(state.Retained.Select(r => r.Path)); }
        if (Directory.Exists(config.ProgramCatalogRoot))
            foreach (var file in Directory.EnumerateFiles(config.ProgramCatalogRoot, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                var m = ReadRecord(file);
                if (m is null) continue;
                var folder = m.ResolveFolder(config.MediaRoot);
                if (folder is null) { Issue("Saved location needs attention", m.Title, file, "The saved location is invalid. Nothing was changed."); continue; }
                if (catalog.TryGetValue(folder, out var other) && other.ProgramId != m.ProgramId)
                { blocked.Add(folder); Issue("Conflicting saved records", m.Title, folder, "More than one program claims this folder. Review its saved records before editing."); }
                else if (other is null || m.UpdatedAt > other.UpdatedAt) catalog[folder] = m;
            }

        if (invalidParent) Issue("Folder unavailable", "Media library folder", parent, "The saved parent location is invalid. Choose another folder or clear it. Registered programs are still checked.");
        var roots = catalog.Keys.Append(invalidParent ? "" : parent).Where(p => p.Length > 0).Distinct(Paths).OrderBy(p => p.Length).ToArray();
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            Walk(root, token, progress);
        }
        var owned = new HashSet<string>(Paths);
        foreach (var folder in catalog.Keys.Concat(local.Keys).Distinct(Paths).OrderByDescending(p => p.Length))
        {
            token.ThrowIfCancellationRequested();
            catalog.TryGetValue(folder, out var saved); local.TryGetValue(folder, out var mirror);
            if (saved is not null && mirror is not null && saved.ProgramId != mirror.ProgramId)
            { blocked.Add(folder); Issue("Conflicting saved records", saved.Title, folder, "The folder's saved setup belongs to a different program. Nothing was replaced."); }
            var m = saved is null ? mirror! : mirror is not null && mirror.UpdatedAt > saved.UpdatedAt ? mirror : saved;
            if (m.Items.Any(i => ProgramLibraryIndex.SafeCombine(folder, i.RelativePath) is null))
            { blocked.Add(folder); Issue("Saved location needs attention", m.Title, folder, "A saved file points outside this program folder. Its record was left untouched."); }
            var elsewhere = catalog.FirstOrDefault(p => p.Value.ProgramId == m.ProgramId && !Paths.Equals(p.Key, folder));
            if (elsewhere.Key is not null)
            { blocked.Add(folder); Issue("Location needs review", m.Title, folder, "This saved setup is already registered at " + elsewhere.Key + ". This may be a moved folder or a copy. No paths were changed."); }
            var all = m.Items.Select(i => ProgramLibraryIndex.SafeCombine(folder, i.RelativePath)).OfType<string>().ToHashSet(Paths);
            owned.UnionWith(all);
            if (blocked.Any(b => Inside(folder, b))) continue;
            if (unavailable.ContainsKey(folder) || !directories.ContainsKey(folder))
            { Issue("Folder unavailable", m.Title, folder, "Reconnect the drive or check the folder's location and permissions, then check again. Saved files are kept."); continue; }

            var files = all.Where(p => !forgotten.Contains(p)).ToArray();
            var selection = m.SelectionRelativePath is { Length: > 0 } single ? ProgramLibraryIndex.SafeCombine(folder, single) ?? folder : folder;
            var edit = new ProgramEditContext(selection, folder, m.ProgramId, m.Title, m.MediaKind, m.Year,
                m.ChannelNumber, m.ChannelId, m.ScheduleMode, m.IncludeOnDemand, m.Enabled, files, m.UpdatedAt)
                { Channels = m.EffectiveChannels, RecoveredFromTunarr = m.RecoveredFromTunarr };
            var included = m.Items.Where(i => i.Enabled).Select(i => ProgramLibraryIndex.SafeCombine(folder, i.RelativePath))
                .OfType<string>().Where(p => !forgotten.Contains(p)).ToArray();
            var returned = included.Where(p => retained.Contains(p) && videos.Contains(p)).ToArray();
            if (returned.Length > 0) rows.Add(new("Returned files", m.Title, folder,
                    "Files recorded as missing are available now. They may already have been restored by maintenance. Restore Saved Setup can recheck their registration using the existing recovery workflow.", returned, CanRestore: true));
            var missing = included.Where(p => !videos.Contains(p) && !unavailable.Keys.Any(u => Inside(p, u))).ToArray();
            if (missing.Length > 0) rows.Add(new("Missing files", m.Title, folder,
                "These saved files were not found in an accessible folder. Review them below; nothing has been removed.", missing));
            if (saved is null || mirror is null || saved.UpdatedAt != mirror.UpdatedAt)
                rows.Add(new("Saved setup can be restored", m.Title, folder,
                    "A saved program record is available. Restore reconnects its saved setup using the existing recovery workflow. It may rescan Tunarr and reconcile returned files; it does not create a new rotation.", files, CanRestore: true));
            var additions = videos.Where(p => Inside(p, folder) && !all.Contains(p) && !forgotten.Contains(p) && !otherMedia.Contains(p) &&
                !catalog.Keys.Concat(local.Keys).Any(child => !Paths.Equals(child, folder) && Inside(child, folder) && Inside(p, child))).ToArray();
            // A single-file registration must keep its explicit single-file selection.
            if (m.SelectionRelativePath is null && additions.Length > 0)
            { owned.UnionWith(additions); rows.Add(new("New files in saved program", m.Title, folder,
                "These files are outside the saved selection; some may have been skipped during an earlier import. Open the program editor and check only the files you want to include. Saved exclusions and settings remain in place.", additions, edit)); }
            if (missing.Length == 0 && additions.Length == 0 && saved is not null && mirror is not null)
                rows.Add(new(m.Enabled ? "Available" : "Hidden program", m.Title, folder,
                    "Saved files are present. This checks availability, not full video playback or corruption.", included, edit));
        }
        foreach (var failure in unavailable)
            if (!rows.Any(r => r.Status == "Folder unavailable" && Paths.Equals(r.Folder, failure.Key)))
                Issue("Folder unavailable", Path.GetFileName(failure.Key), failure.Key, failure.Value);

        if (parent.Length > 0 && !invalidParent)
        {
            var candidates = videos.Where(p => Inside(p, parent) && !owned.Contains(p) && !forgotten.Contains(p) && !otherMedia.Contains(p) &&
                !blocked.Any(b => Inside(p, b))).GroupBy(p => DiscoveryFolder(p), Paths);
            foreach (var group in candidates)
                rows.Add(new("New content to review", Path.GetFileName(group.Key), group.Key,
                    "Review this folder in Add a Program. Choose the content type and files to include; nothing is registered until you save.", group.ToArray(), CanAdd: true));
        }
        token.ThrowIfCancellationRequested();
        var parentStatus = parent.Length == 0 ? "Not configured · registered programs are still checked" :
            invalidParent || unavailable.ContainsKey(parent) ? "Unavailable · registered programs elsewhere are still checked" :
            unavailable.Keys.Any(p => Inside(p, parent)) ? "Partly checked · some folders could not be read" : "Available · checked " + DateTime.Now.ToString("h:mm:ss tt");
        return new(parent, parentStatus, rows.OrderBy(r => r.Status is "Available" or "Hidden program" ? 1 : 0).ThenBy(r => r.Name, Paths).ThenBy(r => r.Status).ToArray());
    }

    private string DiscoveryFolder(string file)
    {
        var nearest = Path.GetDirectoryName(file)!;
        // Single-file registrations do not claim their neighboring files as a whole show.
        if (catalog.Keys.Concat(local.Keys).Any(f => Inside(file, f))) return nearest;
        var relative = Path.GetRelativePath(parent, file).Split(Path.DirectorySeparatorChar);
        return relative.Length > 1 ? Path.Combine(parent, relative[0]) : parent;
    }
    private void Issue(string status, string title, string path, string detail) => rows.Add(new(status, title, path, detail, []));
    private ProgramManifest? ReadRecord(string file)
    {
        var m = ReadManifest(file);
        if (m is null || string.IsNullOrWhiteSpace(m.ProgramId) || m.Items is null || m.Items.Any(i => i is null || string.IsNullOrWhiteSpace(i.RelativePath)))
        { Issue("Saved record needs attention", Path.GetFileName(file), Path.GetDirectoryName(file)!, "Could not read " + file + ". It was left untouched."); blocked.Add(Path.GetDirectoryName(file)!); return null; }
        return m;
    }
    private void Walk(string root, CancellationToken token, IProgress<string>? progress)
    {
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (directories.ContainsKey(folder) || unavailable.ContainsKey(folder)) continue;
            progress?.Report("Checking " + folder);
            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                { unavailable[folder] = "Linked folders are skipped to avoid loops or scanning unrelated locations."; continue; }
                var entries = Directory.GetFileSystemEntries(folder);
                directories[folder] = entries;
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                        else if ((attributes & FileAttributes.ReparsePoint) != 0) unavailable[entry] = "Linked or cloud-placeholder files were not inspected.";
                        else if (Paths.Equals(Path.GetFileName(entry), ".y2kable-program.json"))
                        { if (ReadRecord(entry) is { } m) local[folder] = m; }
                        else if (Extensions.Contains(Path.GetExtension(entry))) videos.Add(entry);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    { unavailable[entry] = "Windows could not inspect this item: " + ex.Message; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { unavailable[folder] = "Windows could not open this folder. Reconnect its drive or check access permissions. " + ex.Message; }
        }
    }
}
