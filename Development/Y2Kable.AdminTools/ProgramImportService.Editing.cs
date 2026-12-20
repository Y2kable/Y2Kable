using System.IO;
using System.Text.Json;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    private ProgramManifest? SavedManifestForFolder(string folder)
    {
        var records = new List<ProgramManifest>();
        var local = Path.Combine(folder, ".y2kable-program.json");
        if (File.Exists(local)) records.Add(ReadManifest(local) ?? throw new IOException("The saved program record is unreadable. It was not replaced."));
        if (Directory.Exists(_catalogRoot))
            records.AddRange(Directory.EnumerateFiles(_catalogRoot, "*.json").Select(ReadManifest).OfType<ProgramManifest>()
                .Where(m => m.ResolveFolder(_mediaRoot)?.Equals(folder, StringComparison.OrdinalIgnoreCase) == true));
        return records.OrderByDescending(m => m.UpdatedAt).FirstOrDefault();
    }
    public ExistingProgramSetup? InspectExistingSetup(string selection)
    {
        var folder = Directory.Exists(selection) ? Path.GetFullPath(selection) : FindContentRoot(selection);
        for (var directory = new DirectoryInfo(folder); directory is not null; directory = directory.Parent)
        {
            var saved = SavedManifestForFolder(directory.FullName);
            if (saved is not null)
            {
                var paths = saved.Items.Where(i => i.Enabled).Select(i => ProgramLibraryIndex.SafeCombine(directory.FullName, i.RelativePath)).OfType<string>().ToArray();
                return new(directory.FullName, saved.Title, true, paths.Length, paths.Count(File.Exists));
            }
            var nfo = LoadNfo(Path.Combine(directory.FullName, "tvshow.nfo"));
            if (nfo?.Elements("uniqueid").Any(e => (string?)e.Attribute("type") == "y2kable" && !string.IsNullOrWhiteSpace(e.Value)) == true)
                return new(directory.FullName, nfo.Element("title")?.Value ?? directory.Name, false, 0, 0);
            if (!string.IsNullOrWhiteSpace(_mediaRoot) && directory.FullName.Equals(Path.GetFullPath(_mediaRoot), StringComparison.OrdinalIgnoreCase)) break;
        }
        return null;
    }
    public async Task<ProgramImportResult> RestoreSavedSetupAsync(string selection, CancellationToken token = default)
    {
        var found = InspectExistingSetup(selection) ?? throw new InvalidOperationException("No saved setup was found. Add this as a new program.");
        if (!found.Registered) await RestoreExistingProgramsAsync(found.LibraryFolder, token);
        await MutationGate.WaitAsync(token);
        ProgramManifest saved;
        try
        {
            using var gate = Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!, "Maintenance"));
            saved = SavedManifestForFolder(found.LibraryFolder) ?? throw new InvalidOperationException("Only prepared metadata was found, not a completed program setup. You can continue adding this program normally.");
            saved = saved with { LibraryFolder = Path.GetFullPath(found.LibraryFolder), LibraryRelativePath = Y2Kable.Core.ProgramMediaLocation.RelativeOrAbsolute(_mediaRoot, found.LibraryFolder) };
            // Repair missing mirrors with the same identity/revision and all existing settings.
            await CommitManifestAsync(found.LibraryFolder, saved, token, _catalogRoot);
        }
        finally { MutationGate.Release(); }
        var analysis = AnalyzeSelection(found.LibraryFolder, saved.MediaKind);
        var paths = saved.Items.Where(i => i.Enabled).Select(i => ProgramLibraryIndex.SafeCombine(found.LibraryFolder, i.RelativePath)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        analysis = analysis with { Files = analysis.Files.Where(f => paths.Contains(f.FullPath)).ToArray() };
        if (analysis.Files.Count > 0)
            foreach (var library in (await ResolveImportLibraries(analysis, token)).DistinctBy(l => l.LibraryId))
            {
                using var scan = await _http.PostAsync($"{_baseUrl}/api/media-sources/{library.SourceId}/libraries/{library.LibraryId}/scan?forceScan=true", null, token);
                scan.EnsureSuccessStatusCode();
            }
        // The service owns this borrowed HTTP client. Existing reconciliation restores retained
        // slots only when the saved lineup still matches; it never builds a new rotation.
        var maintenance = new Y2Kable.Library.LibraryMaintenance(_http, _mediaRoot, _catalogRoot);
        await maintenance.ReconcileAsync(true);
        var available = paths.Count(File.Exists);
        var message = $"{saved.Title} was already set up. Restored its saved registration and found {available} of {paths.Count} saved files. Your saved settings were kept; no duplicate program or new rotation was created.";
        if (analysis.Files.Count > 0) message += " Tunarr's file rescan was requested and may continue in the background.";
        if (available < paths.Count) message += " Missing files remain kept for later.";
        if (!saved.Enabled) message += " The program remains hidden.";
        if (maintenance.Load().Channels.Values.Any(c => c.NeedsReview)) message += " Some channel lineups changed since files went missing; their newer changes were preserved. Review those assignments before restoring extra entries.";
        return new(true, message, found.LibraryFolder, available, available, false);
    }

    public async Task<int> RestoreExistingProgramsAsync(string? selectedFolder = null, CancellationToken token = default)
    {
        await MutationGate.WaitAsync(token);
        try
        {
            using var gate = Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!, "Maintenance"));
            using var maintenance = new Y2Kable.Library.LibraryMaintenance(media: _mediaRoot, catalog: _catalogRoot);
            var forgotten = maintenance.Load().Forgotten.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existing = Directory.Exists(_catalogRoot) ? Directory.EnumerateFiles(_catalogRoot, "*.json").Select(ReadManifest).OfType<ProgramManifest>().ToArray() : [];
            var folders = new Dictionary<string, List<ChannelAssignment>>(StringComparer.OrdinalIgnoreCase);
            var scheduledPaths = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var localSeries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var channel in (await GetChannelsAsync(token)).Where(c => !c.IsLibraryOnly))
            {
                var data = await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{channel.Id}/programming", token);
                if (data?["lineup"] is not JsonArray lineup || data["programs"] is not JsonObject programs ||
                    data["totalPrograms"]?.GetValue<int>() is int total && total != lineup.Count)
                    throw new IOException("Tunarr returned an incomplete lineup. Library restoration was not started.");
                var ids = lineup.Select(n => n?["id"]?.GetValue<string>()).OfType<string>().ToHashSet();
                foreach (var entry in programs.Where(p => ids.Contains(p.Key)))
                {
                    if (FindLocalPath(entry.Value) is not { } path) continue;
                    if (!File.Exists(path) || forgotten.Contains(path)) continue;
                    var folder = FindContentRoot(path);
                    if (selectedFolder is not null && !Path.GetFullPath(selectedFolder).TrimEnd(Path.DirectorySeparatorChar).Equals(folder, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!folders.TryGetValue(folder, out var assignments)) folders[folder] = assignments = [];
                    if (!assignments.Any(c => c.ChannelId == channel.Id)) assignments.Add(new(channel.Id!, channel.Number, channel.Name));
                    if (!scheduledPaths.TryGetValue(folder, out var paths)) scheduledPaths[folder] = paths = new(StringComparer.OrdinalIgnoreCase);
                    paths.Add(path);
                    var program = entry.Value?["program"] ?? entry.Value;
                    if (program?["sourceType"]?.GetValue<string>() == "local" && program["type"]?.GetValue<string>() == "episode" &&
                        program["show"]?["externalId"]?.GetValue<string>() is { } showPath &&
                        Path.GetFullPath(showPath).TrimEnd(Path.DirectorySeparatorChar).Equals(folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                        localSeries.Add(folder);
                }
            }
            var restored = 0;
            foreach (var (folder, assignments) in folders)
            {
                if (File.Exists(Path.Combine(folder, ".y2kable-program.json")) || existing.Any(m => m.ResolveFolder(_mediaRoot)?.Equals(folder, StringComparison.OrdinalIgnoreCase) == true)) continue;
                var nfo = LoadNfo(Path.Combine(folder, "tvshow.nfo"));
                var programId = nfo?.Elements("uniqueid").FirstOrDefault(e => (string?)e.Attribute("type") == "y2kable")?.Value;
                // Older Tunarr-only series have no Y2Kable sidecars to recover. A real local
                // episode/show mapping in the committed lineup is sufficient to reconnect
                // those scheduled files. Never sweep unrelated extras into their rotation.
                var tunarrOnly = string.IsNullOrWhiteSpace(programId);
                if (tunarrOnly && !localSeries.Contains(folder)) continue;
                var analysis = AnalyzeSelection(folder, "shows");
                if (tunarrOnly)
                {
                    analysis = analysis with { Files = analysis.Files.Where(f => scheduledPaths[folder].Contains(f.FullPath)).ToArray() };
                    programId = StableItemId(Y2Kable.Core.ProgramMediaLocation.RelativeOrAbsolute(_mediaRoot, folder), "program");
                }
                if (analysis.Files.Count == 0 || analysis.ReviewCount > 0 || analysis.Files.Any(f => forgotten.Contains(f.FullPath))) continue;
                var request = new ProgramImportRequest(folder, analysis.SuggestedTitle, analysis.SuggestedYear, "shows",
                    assignments[0].Choice, new(LegacyScheduleMode(folder), "Existing rotation", ""), true, false, analysis.Files)
                    { Channels = assignments };
                var manifest = await WriteProgramManifestAsync(folder, analysis, request, token, _catalogRoot, persist: false, mediaRoot: _mediaRoot);
                manifest = manifest with { ProgramId = programId!, RecoveredFromTunarr = true };
                await CommitManifestAsync(folder, manifest, token, _catalogRoot);
                restored++;
            }
            return restored;
        }
        finally { MutationGate.Release(); }
    }

    internal static void ValidateEditRevision(ProgramEditContext? edit)
    {
        if (edit is null) return;
        if (!Directory.Exists(edit.LibraryFolder)) throw new IOException("The original library folder is offline. Nothing was replaced.");
        var path = Path.Combine(edit.LibraryFolder, ".y2kable-program.json");
        var current = ReadManifest(path);
        if (File.Exists(path) && current is null) throw new InvalidDataException("The existing program record is unreadable; it was not replaced.");
        if (current is not null && (current.ProgramId != edit.ProgramId || current.UpdatedAt != edit.Revision))
            throw new IOException("This program changed since the editor opened. Reopen it before saving.");
    }
    internal static string FindGlobalManifestPath(ProgramManifest manifest, string catalog)
    {
        var matches = Directory.EnumerateFiles(catalog, "*.json")
            .Where(path => ReadManifest(path)?.ProgramId == manifest.ProgramId).ToArray();
        if (matches.Length > 0) return matches[0];
        var titlePath = Path.Combine(catalog, SanitizeFileName(manifest.Title) + ".json");
        return File.Exists(titlePath) ? Path.Combine(catalog, SanitizeFileName(manifest.ProgramId) + ".json") : titlePath;
    }
    internal static async Task CommitManifestAsync(string libraryFolder, ProgramManifest manifest, CancellationToken token, string? catalogRoot = null)
    {
        var catalog = catalogRoot ?? Y2Kable.Core.Y2KableRuntimeConfig.Load().ProgramCatalogRoot;
        Directory.CreateDirectory(catalog);
        var local = Path.Combine(libraryFolder, ".y2kable-program.json");
        var global = FindGlobalManifestPath(manifest, catalog);
        var original = File.Exists(local) ? await File.ReadAllTextAsync(local, token) : null;
        await SaveJsonAtomic(local, manifest, token);
        try { await SaveJsonAtomic(global, manifest, token); }
        catch
        {
            // Restore only our own just-written version. Preserve any independent newer writer.
            var current = ReadManifest(local);
            if (current?.ProgramId == manifest.ProgramId && current.UpdatedAt == manifest.UpdatedAt)
            {
                if (original is null) File.Delete(local);
                else await SaveJsonAtomic(local, JsonSerializer.Deserialize<ProgramManifest>(original, MetadataJson)!, CancellationToken.None);
            }
            throw;
        }
    }
}
