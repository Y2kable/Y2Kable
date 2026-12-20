using System.IO;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Y2Kable.AdminTools;

public sealed record SavedChannelLineup(string ChannelId, string Before, string After)
{
    public Y2Kable.Core.ChannelBranding? ArchiveBefore {get;init;}
    public Y2Kable.Core.ChannelBranding? ArchiveAfter {get;init;}
    public Dictionary<string, string> ProgramPaths { get; init; } = [];
    public bool ClockTracked { get; init; }
    public long? StartTimeBefore { get; init; }
    public long? StartTimeAfter { get; init; }
    public Y2Kable.Core.ClockScheduleState? ClockBefore { get; init; }
    public Y2Kable.Core.ClockScheduleState? ClockAfter { get; init; }
}

public sealed partial class ProgramImportService
{
    public async Task SetOnDemandSettingsAsync(ProgramEditContext edit, bool included, IEnumerable<string>? tags = null, CancellationToken token = default)
    {
        if(edit.IsArchive){await ArchiveProgramService.SetVisibilityAsync(edit,null,included,tags,token);return;}
        await MutationGate.WaitAsync(token);
        try
        {
            using var maintenanceLock = Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!, "Maintenance"));
            ValidateEditRevision(edit);
            var local = Path.Combine(edit.LibraryFolder, ".y2kable-program.json");
            var manifest = ReadManifest(local);
            if (manifest is null && Directory.Exists(_catalogRoot))
                manifest = Directory.EnumerateFiles(_catalogRoot, "*.json").Select(ReadManifest)
                    .Where(m => m?.ProgramId == edit.ProgramId).OrderByDescending(m => m!.UpdatedAt).FirstOrDefault();
            if (manifest is null)
            {
                var analysis = AnalyzeSelection(edit.SelectionPath, edit.MediaKind);
                var known = edit.OriginalPaths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                analysis = analysis with { Files = analysis.Files.Where(f => known.Contains(Path.GetFullPath(f.FullPath))).ToArray() };
                if (analysis.Files.Count == 0)
                    throw new IOException("None of this program's saved media files are available, so its older record could not be upgraded.");
                var initialTags = tags is null
                    ? TagRules.ForStorage(analysis.ShowTags, edit.MediaKind == "movies")
                    : TagRules.ForStorage(tags, edit.MediaKind == "movies");
                manifest = new(3, edit.ProgramId, edit.Title, edit.Year, edit.MediaKind, edit.ChannelNumber, "", edit.ScheduleMode,
                    included, DateTimeOffset.UtcNow, analysis.Files.Select(f => new ManifestItem(f.ItemId, f.RelativePath,
                        f.Season, f.Episode, f.Title, f.Summary, f.MetadataSource, f.ExternalMetadataId)
                    {
                        Kind = f.Kind,
                        Tags = f.Tags,
                        RemovedTags = f.RemovedTags,
                        EffectiveTags = f.EffectiveTags,
                        Placement = f.Placement,
                        SummaryManual = f.SummaryManual,
                        TitleManual = f.TitleEdited
                    }).ToList())
                {
                    LibraryRelativePath = Y2Kable.Core.ProgramMediaLocation.RelativeOrAbsolute(_mediaRoot, edit.LibraryFolder), LibraryFolder = Path.GetFullPath(edit.LibraryFolder),
                    Tags = initialTags,
                    Channels = edit.EffectiveChannels,
                    SelectionRelativePath = analysis.IsSingleFile ? analysis.Files.FirstOrDefault()?.RelativePath : null,
                    Enabled = edit.Enabled
                };
                await CommitManifestAsync(edit.LibraryFolder, manifest, token, _catalogRoot);
                return;
            }
            if (manifest.ProgramId != edit.ProgramId || manifest.UpdatedAt != edit.Revision)
                throw new IOException("This program changed since the catalog loaded. Refresh On Demand and try again.");
            var updated = manifest with
            {
                IncludeOnDemand = included,
                Tags = tags is null ? manifest.Tags : TagRules.ForStorage(tags, manifest.MediaKind == "movies"),
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await CommitManifestAsync(edit.LibraryFolder, updated, token, _catalogRoot);
        }
        finally { MutationGate.Release(); }
    }
    internal static bool SameLineup(JsonNode? first, JsonNode? second)
    {
        static JsonNode? Normalize(JsonNode? value)
        {
            var copy = value?.DeepClone();
            if (copy is JsonArray array)
                foreach (var item in array.OfType<JsonObject>())
                {
                    if (item["duration"] is null && item["durationMs"] is not null) item["duration"] = item["durationMs"]!.DeepClone();
                    item.Remove("durationMs");
                }
            return copy;
        }
        return JsonNode.DeepEquals(Normalize(first), Normalize(second));
    }
    internal static JsonArray RemoveProgramPaths(JsonObject current, IReadOnlySet<string> paths, bool keepClock = false)
    {
        var lineup = current["lineup"]?.AsArray() ?? throw new InvalidDataException("Tunarr did not return a complete lineup.");
        if (current["totalPrograms"]?.GetValue<int>() is int total && total != lineup.Count)
            throw new InvalidDataException("Tunarr returned only part of the lineup. Nothing was hidden.");
        var ids = (current["programs"] as JsonObject ?? new JsonObject())
            .Where(p => FindLocalPath(p.Value) is { } path && paths.Contains(Path.GetFullPath(path))).Select(p => p.Key).ToHashSet();
        var result = new JsonArray();
        foreach (var entry in lineup)
            if (entry?["type"]?.GetValue<string>() != "content" || entry?["id"]?.GetValue<string>() is not { } id || !ids.Contains(id))
                result.Add(entry?.DeepClone());
            else if(keepClock)result.Add(Y2Kable.Core.ClockScheduleStore.Gap(entry));
        return result;
    }
    private async Task<List<SavedChannelLineup>> PlanRemoval(IReadOnlySet<string> paths, CancellationToken token, IReadOnlySet<string>? onlyChannels = null)
    {
        var changes = new List<SavedChannelLineup>();
        if (paths.Count == 0 || onlyChannels?.Count == 0) return changes;
        var channels = await GetChannelsAsync(token);
        foreach (var channel in channels.Where(c => !c.IsLibraryOnly && (onlyChannels is null || onlyChannels.Contains(c.Id!))))
        {
            if(Guid.TryParse(channel.Id,out _)&&BrandingForSchedule(channel.Id!) is {Archive:{} mixed} hybrid){
                var kept=mixed.Videos.Where(v=>!v.IsLibrary||!paths.Contains(v.LibraryFile!)).ToArray();
                if(kept.Length!=mixed.Videos.Length)changes.Add(HybridChange(channel.Id!,hybrid,kept));continue;
            }
            var current = await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{channel.Id}/programming", token)
                ?? throw new IOException("Could not inspect a channel.");
            var clock=Y2Kable.Core.ClockScheduleStore.Reconcile(_catalogRoot,channel.Id!,current["lineup"]!.AsArray());
            var next = RemoveProgramPaths(current, paths,clock is not null);
            var original = current["lineup"]!.AsArray();
            if (JsonNode.DeepEquals(original, next)) continue;
            if (current["schedule"] is not null || current["dynamicContentConfig"] is not null)
                throw new InvalidDataException("An affected channel uses an automatic schedule. Nothing was hidden; Y2Kable currently edits manual lineups only.");
            changes.Add(new(channel.Id!, original.ToJsonString(), next.ToJsonString()) {
                ClockTracked=clock is not null, ClockBefore=clock, ClockAfter=clock is null?null:clock with{LineupHash=Y2Kable.Core.ClockScheduleStore.Hash(next)},
                ProgramPaths = (current["programs"] as JsonObject ?? new()).Where(p => FindLocalPath(p.Value) is not null)
                    .ToDictionary(p => p.Key, p => FindLocalPath(p.Value)!)
            });
        }
        return changes;
    }
    private async Task WriteLineupChange(SavedChannelLineup change, bool undo, CancellationToken token)
    {
        if(change.ArchiveBefore is {} before && change.ArchiveAfter is {} after)
        {
            var store=ScheduleBrandingStore??new Y2Kable.Core.ChannelBrandingStore();var actual=store.Load(change.ChannelId)??throw new IOException("Archive channel no longer exists.");var expectedArchive=undo?after:before;var replacementArchive=undo?before:after;
            if(System.Text.Json.JsonSerializer.Serialize(actual with{Revision=""})!=System.Text.Json.JsonSerializer.Serialize(expectedArchive with{Revision=""}))throw new IOException("Archive channel changed while planning. Reopen it before applying.");
            store.Save(change.ChannelId,replacementArchive,actual.Revision);return;
        }
        var expected = JsonNode.Parse(undo ? change.After : change.Before);
        var replacement = JsonNode.Parse(undo ? change.Before : change.After);
        var url = $"{_baseUrl}/api/channels/{change.ChannelId}/programming";
        var current = await _http.GetFromJsonAsync<JsonObject>(url, token);
        if (current?["schedule"] is not null || current?["dynamicContentConfig"] is not null ||
            (current?["totalPrograms"]?.GetValue<int>() is int total && current["lineup"]?.AsArray().Count != total) ||
            !SameLineup(current?["lineup"], expected))
            throw new IOException("The channel changed in the meantime. Its newer lineup was not overwritten. Reopen the program editor to reconcile it.");
        var backupFolder = Path.Combine(_catalogRoot, "Channel Backups");
        Directory.CreateDirectory(backupFolder);
        await File.WriteAllTextAsync(Path.Combine(backupFolder, $"{change.ChannelId}-{Guid.NewGuid():N}.json"), current!.ToJsonString(), token);
        var expectedStart=undo?change.StartTimeAfter:change.StartTimeBefore;
        var targetStart=undo?change.StartTimeBefore:change.StartTimeAfter;
        var channelUrl=$"{_baseUrl}/api/channels/{change.ChannelId}";
        JsonObject? beforeChannel=null;
        if(expectedStart is not null)
        {
            beforeChannel=await _http.GetFromJsonAsync<JsonObject>(channelUrl,token);
            if(beforeChannel?["startTime"]?.GetValue<long>()!=expectedStart)throw new IOException("The channel clock changed during scheduling. Retry from the latest channel.");
        }
        try
        {
            using var response = await _http.PostAsJsonAsync(url, new { type = "manual", lineup = replacement, append = false }, token);
            response.EnsureSuccessStatusCode();
            if(targetStart is not null)
            {
                var update=ChannelManagerService.Editable(beforeChannel!);update["startTime"]=targetStart.Value;
                using var clockWrite=await _http.PutAsJsonAsync(channelUrl,update,token);clockWrite.EnsureSuccessStatusCode();
                var actual=await _http.GetFromJsonAsync<JsonObject>(channelUrl,token);
                if(actual?["startTime"]?.GetValue<long>()!=targetStart)throw new IOException("Tunarr did not retain the dated schedule's clock.");
            }
            if(change.ClockTracked)
            {
                var stamp=undo?change.ClockBefore:change.ClockAfter;
                var latest=Y2Kable.Core.ClockScheduleStore.Load(_catalogRoot,change.ChannelId);
                if(stamp is not null)
                {
                    var channel=await _http.GetFromJsonAsync<JsonObject>(channelUrl,token);
                    stamp=stamp with {StartTime=channel?["startTime"]?.GetValue<long>() ?? stamp.StartTime};
                    if(undo && latest is not null)stamp=stamp with {OffsetMinutes=latest.OffsetMinutes,TimeZoneId=latest.TimeZoneId};
                }
                Y2Kable.Core.ClockScheduleStore.Save(_catalogRoot,change.ChannelId,stamp);
            }
        }
        catch
        {
            if(expectedStart is not null)
            {
                using var restore=await _http.PostAsJsonAsync(url,new{type="manual",lineup=expected,append=false},CancellationToken.None);restore.EnsureSuccessStatusCode();
                using var restoreClock=await _http.PutAsJsonAsync(channelUrl,ChannelManagerService.Editable(beforeChannel!),CancellationToken.None);restoreClock.EnsureSuccessStatusCode();
                Y2Kable.Core.ClockScheduleStore.Save(_catalogRoot,change.ChannelId,undo?change.ClockAfter:change.ClockBefore);
            }
            throw;
        }
    }

    private async Task ApplyLineupChanges(IReadOnlyList<SavedChannelLineup> changes, bool undo, CancellationToken token)
    {
        var applied = new List<SavedChannelLineup>();
        try
        {
            foreach (var change in changes) { await WriteLineupChange(change, undo, token); applied.Add(change); }
        }
        catch
        {
            foreach (var change in applied.AsEnumerable().Reverse())
                try { await WriteLineupChange(change, !undo, CancellationToken.None); } catch { /* Backups retain recovery data; don't clobber newer edits. */ }
            throw;
        }
    }
    public async Task SetProgramEnabledAsync(ProgramEditContext edit, bool enabled, CancellationToken token = default)
    {
        if(edit.IsArchive){await ArchiveProgramService.SetVisibilityAsync(edit,enabled,null,null,token);return;}
        await MutationGate.WaitAsync(token);
        try { using var maintenanceLock = Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!, "Maintenance")); await SetProgramEnabledCoreAsync(edit, enabled, token); }
        finally { MutationGate.Release(); }
    }
    private async Task SetProgramEnabledCoreAsync(ProgramEditContext edit, bool enabled, CancellationToken token)
    {
        ValidateEditRevision(edit);
        var manifestPath = Path.Combine(edit.LibraryFolder, ".y2kable-program.json");
        var previous = ReadManifest(manifestPath);
        var changes = enabled ? previous?.SuspendedChannels ?? [] :
            await PlanRemoval(edit.OriginalPaths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase), token);
        if (enabled && previous is not null)
        {
            using var maintenance = new Y2Kable.Library.LibraryMaintenance(catalog: _catalogRoot);
            var forgotten = maintenance.Load().Forgotten.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ownedPaths = edit.OriginalPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var excluded = previous.Items.Where(i => !i.Enabled || Y2Kable.Core.AiringFrequency.Resolve(previous.Tags,i.Tags ?? [],i.Season)==0)
                .Select(i => ProgramLibraryIndex.SafeCombine(edit.LibraryFolder, i.RelativePath)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            changes = changes.Select(change =>
            {
                var before = JsonNode.Parse(change.Before)!.AsArray();
                var filtered = new JsonArray();
                foreach (var item in before)
                    if (item?["id"]?.GetValue<string>() is not { } id || !change.ProgramPaths.TryGetValue(id, out var path) ||
                        (!excluded.Contains(path) && !forgotten.Contains(path) &&
                         ((!Y2Kable.Library.LibraryMaintenance.Under(path, _mediaRoot) && !ownedPaths.Contains(path)) || Y2Kable.Library.LibraryMaintenance.ExistsChecked(path))))
                        filtered.Add(item?.DeepClone());
                    else if(change.ClockTracked)filtered.Add(Y2Kable.Core.ClockScheduleStore.Gap(item));
                return change with { Before = filtered.ToJsonString(), ClockBefore=change.ClockBefore is {} clock ? clock with {LineupHash=Y2Kable.Core.ClockScheduleStore.Hash(filtered)}:null };
            }).ToList();
        }
        await ApplyLineupChanges(changes, enabled, token);
        var appended = new List<SavedChannelLineup>();
        try
        {
            ProgramManifest manifest;
            if (previous is not null) manifest = previous;
            else
            {
                var analysis = AnalyzeSelection(edit.SelectionPath, edit.MediaKind);
                var known = edit.OriginalPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                analysis = analysis with { Files = analysis.Files.Where(f => known.Contains(f.FullPath)).ToArray() };
                manifest = new(3, edit.ProgramId, edit.Title, edit.Year, edit.MediaKind, edit.ChannelNumber, "", edit.ScheduleMode,
                    edit.IncludeOnDemand, DateTimeOffset.UtcNow, analysis.Files.Select(f => new ManifestItem(f.ItemId, f.RelativePath,
                        f.Season, f.Episode, f.Title, f.Summary, f.MetadataSource, f.ExternalMetadataId) {
                        Kind = f.Kind, Tags = f.Tags, RemovedTags = f.RemovedTags, EffectiveTags = f.EffectiveTags,
                        Placement = f.Placement, SummaryManual = f.SummaryManual, TitleManual = f.TitleEdited
                    }).ToList()) {
                    LibraryRelativePath = Y2Kable.Core.ProgramMediaLocation.RelativeOrAbsolute(_mediaRoot, edit.LibraryFolder), LibraryFolder = Path.GetFullPath(edit.LibraryFolder), Tags = analysis.ShowTags,
                    SelectionRelativePath = analysis.IsSingleFile ? analysis.Files.FirstOrDefault()?.RelativePath : null
                };
            }
            if (enabled && manifest.EffectiveChannels.Count > 0)
            {
                var analysis = AnalyzeSelection(edit.LibraryFolder, edit.MediaKind);
                var included = manifest.Items.Where(i => i.Enabled).Select(i => i.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                analysis = analysis with { Files = analysis.Files.Where(f => included.Contains(f.RelativePath)).ToArray() };
                if (analysis.Files.Count > 0)
                {
                    var indexed = await IndexImportedFiles(analysis, null, token);
                    if (indexed.Count != analysis.Files.Count) throw new IOException("Tunarr has not indexed every included file yet. Showing was cancelled; retry after its scan.");
                    foreach (var channel in manifest.EffectiveChannels)
                    {
                        var request = new ProgramImportRequest(edit.LibraryFolder, manifest.Title, manifest.Year, manifest.MediaKind,
                            channel.Choice, new(manifest.ScheduleMode, "", ""), manifest.IncludeOnDemand, false) { Channels = manifest.Channels };
                        appended.Add(await ApplyChannelImport(analysis, request, indexed, token));
                    }
                }
            }
            manifest = manifest with { Enabled = enabled, SuspendedChannels = enabled ? [] : changes, UpdatedAt = DateTimeOffset.UtcNow };
            ValidateEditRevision(edit);
            await CommitManifestAsync(edit.LibraryFolder, manifest, token, _catalogRoot);
        }
        catch
        {
            foreach (var change in appended.AsEnumerable().Reverse()) await WriteLineupChange(change, true, CancellationToken.None);
            await ApplyLineupChanges(changes, !enabled, CancellationToken.None);
            throw;
        }
    }
}
