using System.IO;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.Json;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    private sealed record ImportLibrary(string SourceId, string LibraryId, ProgramCandidate[] Files)
    {
        public string Folder => CommonImportFolder(Files);
        public string ScanKey => SourceId + "|" + Folder;
    }
    internal static string CommonImportFolder(IEnumerable<ProgramCandidate> files)
    {
        var paths=files.Select(f=>Path.GetFullPath(f.FullPath)).ToArray();
        var folder=Path.GetDirectoryName(paths[0])!;
        foreach(var file in paths)
            while(!IsPathInside(file,folder))folder=Path.GetDirectoryName(folder) ?? throw new IOException("Selected files must share a media folder.");
        return folder;
    }
    internal Func<DateTimeOffset> ImportScanClock { get; set; } = () => DateTimeOffset.UtcNow;
    internal Func<CancellationToken, Task> ImportScanDelay { get; set; } = token => Task.Delay(5000, token);
    private async Task<List<ImportLibrary>> ResolveImportLibraries(ProgramAnalysis analysis, CancellationToken token)
    {
        var sources = await _http.GetFromJsonAsync<JsonArray>($"{_baseUrl}/api/media-sources", token) ?? [];
        var result = new List<ImportLibrary>();
        // A TV source contains show folders; standalone sources contain their selected files.
        // Reuse matching libraries by their actual paths, never a machine-specific fixed ID.
        var groups = analysis.Files.GroupBy(f => (
            Type: f.Kind == ProgramItemKind.Episode && f.Season.HasValue && f.Episode.HasValue ? "shows" : f.Kind == ProgramItemKind.Movie ? "movies" : "other_videos",
            Directory: f.Kind == ProgramItemKind.Episode && f.Season.HasValue && f.Episode.HasValue
                ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(analysis.ContentRoot)) ?? throw new IOException("Choose a show folder, rather than an entire drive.")
                : Path.GetDirectoryName(f.FullPath)!));
        foreach (var group in groups)
        {
            var source = sources.FirstOrDefault(s => s?["type"]?.GetValue<string>() == "local" && s["mediaType"]?.GetValue<string>() == group.Key.Type &&
                s["libraries"] is JsonArray libs && libs.Any(l => l?["enabled"]?.GetValue<bool>() != false && l?["externalKey"]?.GetValue<string>() is { } root &&
                    (group.Key.Type == "shows" ? Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(group.Key.Directory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                        : IsPathInside(group.Key.Directory + Path.DirectorySeparatorChar + "placeholder", root))));
            // Scope new TV libraries before Tunarr's first scan can discover neighboring downloads.
            // Existing unmanaged libraries keep their established scanning policy.
            if (group.Key.Type == "shows" && (source is null || File.Exists(Path.Combine(group.Key.Directory, ".y2kable-managed-library"))))
                EnableExplicitShowScan(group.Key.Directory, group.Select(f => f.FullPath));
            if (source is null)
            {
                using var created = await _http.PostAsJsonAsync($"{_baseUrl}/api/media-sources", new
                {
                    type = "local", name = $"Y2Kable {group.Key.Type} · {new DirectoryInfo(group.Key.Directory).Name}",
                    mediaType = group.Key.Type, paths = new[] { group.Key.Directory }, pathReplacements = Array.Empty<object>()
                }, token);
                created.EnsureSuccessStatusCode();
                var id = (await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!.GetValue<string>();
                source = await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/media-sources/{id}", token) ?? throw new IOException("Tunarr did not return the new media source.");
                sources.Add(source.DeepClone());
            }
            var library = (source["libraries"] as JsonArray)?.FirstOrDefault(l => l?["enabled"]?.GetValue<bool>() != false && l?["externalKey"] is not null && IsPathInside(group.Key.Directory + Path.DirectorySeparatorChar + "placeholder", l["externalKey"]!.GetValue<string>()));
            if (library is null) throw new IOException("Tunarr has not exposed this folder's library yet. Wait for its scan to finish and try again.");
            result.Add(new(source["id"]!.GetValue<string>(), library["id"]!.GetValue<string>(), group.ToArray()));
        }
        return result;
    }

    internal static void EnableExplicitShowScan(string mediaRoot, IEnumerable<string> files)
    {
        var root = Path.GetFullPath(mediaRoot);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(root, Path.GetFullPath(file));
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
                throw new IOException("The selected show must be inside the configured media folder before indexing.");
            var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Length < 2) throw new IOException("Put this show's episodes in their own folder before adding it.");
            folders.Add(Path.Combine(root, parts[0]));
        }
        // Separate, idempotent marker files avoid lost updates between simultaneous imports.
        foreach (var folder in folders)
            File.WriteAllText(Path.Combine(folder, ".y2kable-scan-enabled"),
                "This folder was explicitly submitted through Y2Kable Add Program.\n");
        File.WriteAllText(Path.Combine(root, ".y2kable-managed-library"),
            "TV scans include only folders with .y2kable-program.json or .y2kable-scan-enabled. Other folders are storage only.\n");
    }
    internal async Task<int> RescanRegisteredFoldersAsync(CancellationToken token)
    {
        await MutationGate.WaitAsync(token);
        try
        {
            var libraries = new List<ImportLibrary>();
            foreach (var row in ProgramInventory.Load(_mediaRoot, _catalogRoot, null).Where(r => r.Enabled && Directory.Exists(r.Edit.LibraryFolder)))
            {
                var saved = SavedManifestForFolder(row.Edit.LibraryFolder);
                var selected = (saved is null ? row.Edit.OriginalPaths : saved.Items.Where(i => i.Enabled)
                    .Select(i => ProgramLibraryIndex.SafeCombine(row.Edit.LibraryFolder, i.RelativePath)).OfType<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var analysis = AnalyzeSelection(row.Edit.SelectionPath, row.Edit.MediaKind);
                analysis = analysis with { Files = analysis.Files.Where(f => selected.Contains(f.FullPath)).ToArray() };
                if (analysis.Files.Count > 0) libraries.AddRange(await ResolveImportLibraries(analysis, token));
            }
            await RefreshOwnedMetadata(libraries, null, token);
            return libraries.Select(l => l.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }
        finally { MutationGate.Release(); }
    }

    private async Task RefreshOwnedMetadata(List<ImportLibrary> libraries, IProgress<string>? progress, CancellationToken token)
    {
        foreach (var library in libraries.DistinctBy(l => l.ScanKey))
        {
            bool requested = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var status = await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/media-sources/{library.SourceId}/all/status", token);
                var state = status?["state"]?.GetValue<string>();
                if (state is "queued" or "in_progress") { }
                else if (!requested)
                {
                    using var response = await _http.PostAsJsonAsync($"{_baseUrl}/api/media-sources/{library.SourceId}/libraries/{library.LibraryId}/scan-folder", new { folder = library.Folder }, token);
                    if (response.StatusCode != System.Net.HttpStatusCode.Conflict) { response.EnsureSuccessStatusCode(); requested = true; }
                }
                else if (state == "not_scanning")
                {
                    // The capability-matched backend marks queued before acknowledging POST.
                    // It is safe to observe completion even when a tiny scan finishes between polls.
                    break;
                }
                else throw new IOException("Tunarr returned an unknown metadata refresh state. Retry before saving the lineup.");
                progress?.Report("Refreshing Y2Kable metadata in Tunarr… STOP keeps your preview.");
                await ImportScanDelay(token);
            }
        }
    }
    private async Task<List<LibraryProgramApi>> IndexImportedFiles(ProgramAnalysis analysis, IProgress<string>? progress, CancellationToken token, bool forceRefresh = false)
    {
        var libraries = await ResolveImportLibraries(analysis, token);
        if (forceRefresh) await RefreshOwnedMetadata(libraries, progress, token);
        var wanted = analysis.Files.ToDictionary(f => f.FullPath, StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<string, LibraryProgramApi>(StringComparer.OrdinalIgnoreCase);
        void Accept(IEnumerable<LibraryProgramApi> programs)
        {
            foreach (var p in programs)
            {
                if (p.Program?.ExternalId is not { } path || !wanted.TryGetValue(path, out var file) ||
                    p.Program.State != "ok" || !File.Exists(path) || p.Duration <= 0 || string.IsNullOrWhiteSpace(p.Id)) continue;
                // A reclassified movie must resolve to its movie ID, never its old episode ID.
                if (p.Program.Type is { } type && (file.Kind == ProgramItemKind.Movie ? type != "movie" :
                    file.Kind == ProgramItemKind.Episode && file.Season.HasValue && file.Episode.HasValue ? type != "episode" : type == "episode")) continue;
                if (file.Kind == ProgramItemKind.Episode && file.Season.HasValue && file.Episode.HasValue &&
                    (p.Program.Season?.Index != file.Season || p.Program.EpisodeNumber != file.Episode)) continue;
                resolved[path] = p;
            }
        }
        async Task ReadLibraries()
        {
            foreach (var library in libraries.DistinctBy(l => l.LibraryId))
                Accept(await _http.GetFromJsonAsync<List<LibraryProgramApi>>($"{_baseUrl}/api/media-libraries/{library.LibraryId}/programs", token) ?? []);
        }
        // Existing channel entries can be valid while source listings retain old missing IDs.
        foreach (var channel in (await GetChannelsAsync(token)).Where(c => !c.IsLibraryOnly))
        {
            var current = await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{channel.Id}/programming", token);
            if (current?["lineup"] is not JsonArray lineup || current["programs"] is not JsonObject programs ||
                current["totalPrograms"]?.GetValue<int>() is int total && total != lineup.Count) continue;
            var ids = lineup.Select(n => n?["id"]?.GetValue<string>()).OfType<string>().ToHashSet();
            Accept(programs.Where(p => ids.Contains(p.Key)).Select(p => p.Value?.Deserialize<LibraryProgramApi>()).OfType<LibraryProgramApi>());
        }
        await ReadLibraries();
        // A forced refresh already scanned the selected folders. Return its results without queuing
        // another scan for rejected files.
        if (resolved.Count == wanted.Count || forceRefresh) return resolved.Values.ToList();
        var requested = new Dictionary<string, DateTimeOffset>();
        var observedRunning = new HashSet<string>();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            await ReadLibraries();
            if (resolved.Count == analysis.Files.Count) break;
            var waiting = false;
            var scanLabels = new List<string>();
            foreach (var sourceGroup in libraries.Where(l => l.Files.Any(f => !resolved.ContainsKey(f.FullPath))).GroupBy(l => l.SourceId))
            {
                // One request per source at a time; a mixed show may have several standalone folders.
                var library=sourceGroup.FirstOrDefault(l=>!requested.ContainsKey(l.ScanKey)) ?? sourceGroup.First();
                var status = await _http.GetFromJsonAsync<JsonObject>(
                    $"{_baseUrl}/api/media-sources/{library.SourceId}/all/status", token);
                var state = status?["state"]?.GetValue<string>();
                if (state is "queued" or "in_progress")
                {
                    // A source scan can spend minutes on other folders before reaching this show.
                    // Follow its actual lifecycle; elapsed time alone is not an import failure.
                    waiting = true;
                    foreach(var pending in sourceGroup.Where(l=>requested.ContainsKey(l.ScanKey)))observedRunning.Add(pending.ScanKey);
                    scanLabels.Add(state == "queued" ? "waiting for its scan to start" :
                        $"scan {status?["percentComplete"]?.GetValue<double>() ?? 0:0}% complete");
                }
                else if (!requested.ContainsKey(library.ScanKey))
                {
                    // If an older scan missed our newly written metadata, request one fresh scan
                    // after it finishes. Never restart or duplicate a scan already in progress.
                    using var response = await _http.PostAsJsonAsync($"{_baseUrl}/api/media-sources/{library.SourceId}/libraries/{library.LibraryId}/scan-folder", new { folder=library.Folder }, token);
                    if(response.StatusCode==System.Net.HttpStatusCode.Conflict)
                    {waiting=true;scanLabels.Add("waiting for the current scan to finish");continue;}
                    if(response.StatusCode==System.Net.HttpStatusCode.NotFound)
                        throw new IOException("Tunarr's folder-scan support is unavailable. Update/restart the bundled Tunarr, then retry. No full-library scan was requested.");
                    response.EnsureSuccessStatusCode();
                    requested[library.ScanKey] = ImportScanClock();
                    waiting = true;
                    scanLabels.Add("scanning selected folder: " + Path.GetFileName(library.Folder));
                }
                else if (sourceGroup.Any(l=>requested.TryGetValue(l.ScanKey,out var started) && !observedRunning.Contains(l.ScanKey) &&
                    ImportScanClock() - started < TimeSpan.FromSeconds(60)))
                {
                    // Allow a newly accepted request to become visible in the status endpoint.
                    waiting = true;
                    scanLabels.Add("waiting for scan status");
                }
            }
            progress?.Report($"Tunarr: {resolved.Count} of {analysis.Files.Count} included files ready. {string.Join("; ", scanLabels)}. STOP keeps your preview.");
            if (!waiting)
            {
                // Read once more after completion to include the scanner's final database writes.
                await ReadLibraries();
                break;
            }
            await ImportScanDelay(token);
        }
        return resolved.Values.ToList();
    }
    private async Task<SavedChannelLineup> ApplyChannelImport(ProgramAnalysis analysis, ProgramImportRequest request, List<LibraryProgramApi> registered, CancellationToken token, bool preview=false)
    {
        if(Guid.TryParse(request.Channel.Id,out _)&&BrandingForSchedule(request.Channel.Id!) is {Archive:not null} hybrid)return await AssignHybrid(analysis,request,registered,hybrid,preview,token);
        var url = $"{_baseUrl}/api/channels/{request.Channel.Id}/programming";
        var original = await _http.GetStringAsync(url, token);
        var current = JsonNode.Parse(original)!.AsObject();
        var beforeClock=Y2Kable.Core.ClockScheduleStore.Reconcile(_catalogRoot,request.Channel.Id!,current["lineup"]!.AsArray());
        var needsClock=request.Channels is not null || beforeClock is not null || request.EffectiveChannels.Any(c=>c.ChannelId==request.Channel.Id && c.TimeOfDay!=0) ||
            (Directory.Exists(_catalogRoot) && Directory.EnumerateFiles(_catalogRoot,"*.json").Select(ReadManifest).OfType<ProgramManifest>()
                .Any(m=>m.Enabled && m.EffectiveChannels.Any(c=>c.ChannelId==request.Channel.Id && c.TimeOfDay!=0)));
        var channelStart=0L;
        var offset=TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow);
        if(needsClock)
        {
            var channel=await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{request.Channel.Id}",token);
            channelStart=channel?["startTime"]?.GetValue<long>() ?? throw new IOException("Tunarr did not return the channel clock. No schedule was written.");
            if(beforeClock is not null)beforeClock=beforeClock with {StartTime=channelStart};
        }
        if (current["schedule"] is not null || current["dynamicContentConfig"] is not null)
            throw new InvalidDataException("This channel uses an automatic schedule. The program was saved, but its lineup was left unchanged; placement currently requires a manual lineup.");
        var baseline = current["lineup"]?.DeepClone().AsArray() ?? throw new InvalidDataException("Tunarr did not return a complete lineup.");
        if (current["totalPrograms"]?.GetValue<int>() is int total && total != baseline.Count) throw new InvalidDataException("Tunarr returned a partial lineup; no channel changes made.");
        if(beforeClock is not null)
            baseline=new JsonArray(baseline.Where(n=>n?["type"]?.GetValue<string>()!="flex").Select(n=>n!.DeepClone()).ToArray());
        // Commercials are reconstructed from their own assignments, never treated as shows.
        var isFiller=ArchiveFillerRegistration.ScheduledFillerMatcher(ScheduleCommercialStore ?? new Y2Kable.Core.CommercialLibraryStore());
        var bumperAssets=(ScheduleBrandingStore ?? new Y2Kable.Core.ChannelBrandingStore()).Bumpers;
        if(request.Channels is not null && current["programs"] is JsonObject knownPrograms)
            baseline=new JsonArray(baseline.Where(n=>{
                if(n?["id"]?.GetValue<string>() is not {} id)return true;
                var path=FindLocalPath(knownPrograms[id]);
                return !isFiller(id,path) && (path is null || !bumperAssets.ContainsPath(path));
            }).Select(n=>n!.DeepClone()).ToArray());
        baseline=CommercialSegments.WholePrograms(baseline);
        var byPath = registered.ToDictionary(p => p.Program!.ExternalId!, StringComparer.OrdinalIgnoreCase);
        var programIds = analysis.Files.ToDictionary(f => f.ItemId, f => byPath[f.FullPath].Id);
        var durations = registered.ToDictionary(p => p.Id, p => p.Duration);
        var anchors = PlacementLibrary();
        var currentPrograms = current["programs"]?.AsObject();
        if (currentPrograms is not null)
        foreach (var entry in currentPrograms)
        {
            var path = FindLocalPath(entry.Value);
            if (path is null) continue;
            // A type/numbering edit can give the same physical file a new Tunarr ID.
            // Replace existing occurrences rather than appending duplicate copies.
            if (byPath.TryGetValue(path, out var replacement) && entry.Key != replacement.Id)
                foreach (var slot in baseline.Where(n => n?["type"]?.GetValue<string>() == "content" && n?["id"]?.GetValue<string>() == entry.Key))
                {
                    slot!["id"] = replacement.Id;
                    slot["duration"] = replacement.Duration;
                }
            foreach (var anchor in anchors.Where(a => a.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase))) programIds[anchor.Id] = entry.Key;
        }
        foreach (var file in analysis.Files) programIds[file.ItemId] = byPath[file.FullPath].Id;
        var existingIds = baseline.Select(n => n?["id"]?.GetValue<string>()).Where(s => s is not null).ToHashSet();
        var roots = analysis.Files.Where(f => f.Placement is null && !existingIds.Contains(programIds[f.ItemId])).OrderBy(f => f.Season).ThenBy(f => f.Episode).ToList();
        roots = request.Schedule.Id switch { "random-single" => Shuffle(roots), "random-pairs" => ShufflePairs(roots), _ => roots };
        foreach (var file in roots) baseline.Add(new JsonObject { ["type"] = "content", ["id"] = programIds[file.ItemId], ["duration"] = durations[programIds[file.ItemId]] });
        // Add inserts once before collecting all series; the weighted planner then expands
        // them with each anchor so neither a shuffle nor a repeat can detach a movie.
        var lineup = PlacementPlanner.Apply(baseline, analysis.Files, programIds, durations);
        var book = SchedulerBook();
        // Rebuild from the current broadcast, preserving both that broadcast and
        // recent file history. Otherwise adding a show would reset repeat spacing.
        var dated = DatedSchedule.PreserveCurrent(current["lineup"]!.AsArray(),channelStart,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),beforeClock,book.AutomaticEvents.Enabled,book);
        if(Offline && dated is not null) {
            var library=ScheduleCommercialOverride ?? (ScheduleCommercialStore ?? new Y2Kable.Core.CommercialLibraryStore()).Load();
            var id=request.Channel.Id!;
            var assignments=_scheduleAssignments?[id] ?? ProgramInventory.Load(_mediaRoot,_catalogRoot,null)
                .Where(p=>p.Enabled).SelectMany(p=>p.Edit.EffectiveChannels).Where(a=>a.ChannelId==id);
            if(HybridMaintenance.ContainsRemoteSpot(dated,library,BrandingForSchedule(id),assignments.SelectMany(a=>a.PreShowBumpers))) {
                // Keep clock scheduling enabled, but drop a retained ad or mid-roll group.
                dated=new DatedSchedule(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/60000*60000,[]){Daily=dated.Daily,RepeatHistory=dated.RepeatHistory};
            }
        }
        PlannedEventSpans=null;
        PlannedDaily=null;
        var planningStart=dated?.Origin ?? channelStart;
        var timed=false;
        if (request.Channels is not null)
        {
            var built=await ApplyWeightedRotation(lineup,current,analysis,request,programIds,durations,
                DateTimeOffset.FromUnixTimeMilliseconds(planningStart).ToOffset(offset).TimeOfDay,beforeClock is not null,token,dated);
            lineup=built.Lineup;timed=built.Timed;
        }
        var latestProgramming = await _http.GetFromJsonAsync<JsonObject>(url, token);
        if (!SameImportSchedule(JsonNode.Parse(original)!.AsObject(), latestProgramming))
            throw new IOException("The channel's scheduled programs changed during import. Its newer lineup was not overwritten; retry using the current schedule.");
        if(needsClock)
        {
            var latest=await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{request.Channel.Id}",token);
            if(latest?["startTime"]?.GetValue<long>()!=channelStart)throw new IOException("The channel clock changed during import. No lineup was written; retry with the latest channel.");
        }
        // Tunarr normalizes away our annotations. Even a channel with no branding
        // needs the intro spans so the viewer applies the bumper deadline.
        var networks = timed && (BrandingForSchedule(request.Channel.Id!) is not null ||
            lineup.Any(n => n?["_programIntro"]?.GetValue<bool>() == true))
            ? Y2Kable.Core.NetworkTimeline.Extract(lineup) : null;
        var afterClock=timed ? new Y2Kable.Core.ClockScheduleState(request.Channel.Id!,planningStart,(int)offset.TotalMinutes,TimeZoneInfo.Local.Id,Y2Kable.Core.ClockScheduleStore.Hash(lineup)){Networks=networks,Events=PlannedEventSpans,Daily=PlannedDaily,
            EventRefreshAfter=dated is not null ? dated.Origin + 13L*86400000 : null} : null;
        if(preview)return new(request.Channel.Id!,current["lineup"]!.ToJsonString(),lineup.ToJsonString())
            {ClockTracked=beforeClock is not null || afterClock is not null,ClockBefore=beforeClock,ClockAfter=afterClock,StartTimeBefore=dated is null?null:channelStart,StartTimeAfter=dated?.Origin};
        if(dated is not null)
        {
            var datedChange=new SavedChannelLineup(request.Channel.Id!,current["lineup"]!.ToJsonString(),lineup.ToJsonString())
                {ClockTracked=true,ClockBefore=beforeClock,ClockAfter=afterClock,StartTimeBefore=channelStart,StartTimeAfter=dated.Origin};
            await WriteLineupChange(datedChange,false,token);return datedChange;
        }
        var backupFolder = Path.Combine(_catalogRoot, "Channel Backups"); Directory.CreateDirectory(backupFolder);
        await File.WriteAllTextAsync(Path.Combine(backupFolder, $"{request.Channel.Id}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json"), original, token);
        using var response = await _http.PostAsJsonAsync(url, new { type = "manual", lineup, append = false }, token);
        response.EnsureSuccessStatusCode();
        try { Y2Kable.Core.ClockScheduleStore.Save(_catalogRoot,request.Channel.Id!,afterClock); }
        catch
        {
            using var rollback=await _http.PostAsJsonAsync(url,new{type="manual",lineup=current["lineup"],append=false},CancellationToken.None);
            rollback.EnsureSuccessStatusCode();throw;
        }
        return new(request.Channel.Id!, current["lineup"]!.ToJsonString(), lineup.ToJsonString())
            { ClockTracked=beforeClock is not null || afterClock is not null, ClockBefore=beforeClock, ClockAfter=afterClock };
    }
    internal static bool SameImportSchedule(JsonObject before, JsonObject? after)
    {
        // Program metadata, channel labels and JSON serialization are not the schedule.
        // Indexing/enrichment may update those while a large import is being planned.
        if (before["lineup"] is not JsonArray original || after?["lineup"] is not JsonArray latest)
            return false;
        if (after["totalPrograms"]?.GetValue<int>() is int total && total != latest.Count)
            return false;
        return after["schedule"] is null && after["dynamicContentConfig"] is null && SameLineup(original, latest);
    }

    internal static string? FindLocalPath(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in new[] { "externalId", "externalKey", "filePath", "path" })
                if (obj[key] is JsonValue value && value.TryGetValue<string>(out var path) && Path.IsPathRooted(path)) return path;
            if (obj["externalIds"] is JsonArray ids)
                foreach (var id in ids)
                    if (id?["id"] is JsonValue v && v.TryGetValue<string>(out var path) && Path.IsPathRooted(path)) return path;
            foreach (var child in obj) { var found = FindLocalPath(child.Value); if (found is not null) return found; }
        }
        else if (node is JsonArray array)
            foreach (var child in array) { var found = FindLocalPath(child); if (found is not null) return found; }
        return null;
    }
}
