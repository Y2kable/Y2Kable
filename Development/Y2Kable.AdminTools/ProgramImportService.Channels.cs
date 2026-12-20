using System.IO;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    private Y2Kable.Core.DatedEventSpan[]? PlannedEventSpans;
    private Y2Kable.Core.DailyScheduleState? PlannedDaily;
    private IReadOnlyList<PlacementAnchor> PlacementLibrary() => ProgramLibraryIndex.Load(_mediaRoot,
        _mediaRoot == Y2Kable.Core.Y2KableRuntimeConfig.Load().MediaRoot
            ? Y2Kable.Core.Y2KableRuntimeConfig.Load().LegacyLibraryPath : null, _catalogRoot);
    internal static void ValidateChannels(IReadOnlyList<ChannelAssignment> channels)
    {
        foreach (var channel in channels) Y2Kable.Core.ProgramBumper.Validate(channel.PreShowBumpers);
        if (channels.Any(c => string.IsNullOrWhiteSpace(c.ChannelId) || !FrequencyChoice.All.Any(f => f.Value == c.Frequency) || !Y2Kable.Core.DaypartPolicy.Valid(c.TimeOfDay) || !c.EffectiveTimeBlockFrequencies.Valid))
            throw new InvalidDataException("Each channel needs a valid channel and Frequency/priority choice.");
        if (channels.Select(c => c.ChannelId).Distinct(StringComparer.Ordinal).Count() != channels.Count)
            throw new InvalidDataException("A channel can only appear once in this program's channel list.");
    }
    internal static string LegacyScheduleMode(string folder, System.Xml.Linq.XElement? item = null)
    {
        var tags = NfoTags(LoadNfo(Path.Combine(folder, "tvshow.nfo"))).Concat(NfoTags(item)).ToArray();
        if (tags.Any(t => t.Contains("two-episode", StringComparison.OrdinalIgnoreCase) || t == "scheduling-mode:random-pairs")) return "random-pairs";
        if (tags.Any(t => t == "sequential-playback" || t == "scheduling-mode:sequential")) return "sequential";
        return "random-single";
    }
    private static void ValidateProgramSnapshot(ProgramImportRequest request)
    {
        if (request.ExpectedProgramRevision is not { } revision) return;
        var folder = request.EditContext?.LibraryFolder ?? (File.Exists(request.SourceFolder) ? FindContentRoot(request.SourceFolder) : request.SourceFolder);
        if (ReadManifest(Path.Combine(folder, ".y2kable-program.json"))?.UpdatedAt != revision)
            throw new IOException("This program changed after it was opened. Reopen it to see the latest channel assignments before saving.");
    }
    internal static ProgramAnalysis SchedulingAnalysis(string folder, ProgramManifest manifest)
    {
        var files = manifest.Items.Where(i => i.Enabled).Select(i =>
        {
            var path = ProgramLibraryIndex.SafeCombine(folder, i.RelativePath);
            if (path is null || !File.Exists(path)) throw new IOException($"An included file is unavailable: {i.RelativePath}. Reconnect the drive or exclude it before updating channels.");
            return new ProgramCandidate(path, i.RelativePath, Path.GetFileName(path), new FileInfo(path).Length, i.Season, i.Episode, i.Title, File.Exists(Path.ChangeExtension(path, ".nfo")), true, i.Summary) {
                ItemId = i.Id, Kind = i.Kind, Placement = i.Placement, Tags = i.Tags ?? [], RemovedTags = i.RemovedTags ?? [], InheritedTags = manifest.Tags
            };
        }).ToArray();
        return new(folder, folder, false, manifest.Title, manifest.Year, files) { ShowTags = manifest.Tags };
    }
    public async Task<IReadOnlyList<ChannelAssignment>> GetProgramChannelsAsync(IReadOnlyList<string> paths, CancellationToken token = default)
    {
        var known = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<ChannelAssignment>();
        foreach (var channel in (await GetChannelsAsync(token)).Where(c => !c.IsLibraryOnly))
        {
            if(BrandingForSchedule(channel.Id!)?.Archive is {} archive)
            {
                var existing=archive.Videos.FirstOrDefault(v=>v.IsLibrary&&v.LibraryFile is {} path&&known.Contains(path));
                if(existing is not null)result.Add(ArchiveProgramService.Assignment(channel.Id!,existing) with{Number=channel.Number,Name=channel.Name});
                continue;
            }
            var current = await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{channel.Id}/programming", token);
            if (current?["lineup"] is not JsonArray lineup ||
                (current["totalPrograms"]?.GetValue<int>() is int total && total != lineup.Count))
                throw new IOException("Tunarr returned an incomplete channel. Existing assignments could not be verified; reconnect or rescan before editing them.");
            var programIds = (current?["programs"] as JsonObject ?? new()).Where(p => FindLocalPath(p.Value) is { } path && known.Contains(path)).Select(p => p.Key).ToHashSet();
            if ((current?["lineup"] as JsonArray ?? []).Any(n => n?["id"] is JsonValue id && id.TryGetValue<string>(out var value) && programIds.Contains(value)))
                result.Add(new(channel.Id!, channel.Number, channel.Name));
        }
        return result;
    }
    private async Task<(JsonArray Lineup, bool Timed)> ApplyWeightedRotation(JsonArray baseline, JsonObject current, ProgramAnalysis analysis, ProgramImportRequest request,
        Dictionary<string, string> programIds, Dictionary<string, double> durations, TimeSpan clockAnchor, bool wasTimed, CancellationToken token, DatedSchedule? dated=null)
    {
        if (baseline.Any(n => n?["type"]?.GetValue<string>() != "content"))
            throw new InvalidDataException("Frequency/priority currently supports content-only manual lineups. This channel contains filler, redirects or offline slots; its lineup was not changed.");
        var existingPrograms = current["programs"] as JsonObject ?? new();
        var active = request.EffectiveChannels.Single(c => c.ChannelId == request.Channel.Id);
        var analyzed = analysis.Files.ToDictionary(f => programIds[f.ItemId]);
        var files = new List<ProgramCandidate>(analysis.Files);
        var manifests = Directory.Exists(_catalogRoot) ? Directory.EnumerateFiles(_catalogRoot, "*.json").Select(ReadManifest).OfType<ProgramManifest>().ToArray() : [];
        var byPath = new Dictionary<string, (ProgramManifest Manifest, ManifestItem Item)>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in manifests.Where(m => m.Enabled).OrderBy(m => m.UpdatedAt))
        {
            if (manifest.ResolveFolder(_mediaRoot) is not { } folder) continue;
            // The portable record is authoritative if a mirror is stale.
            var latest = ReadManifest(Path.Combine(folder, ".y2kable-program.json"));
            var selected = latest?.UpdatedAt > manifest.UpdatedAt ? latest : manifest;
            foreach (var item in selected.Items.Where(i => i.Enabled))
                if (ProgramLibraryIndex.SafeCombine(folder, item.RelativePath) is { } path) byPath[path] = (selected, item);
        }
        // Even an all-day lineup can omit episodes beyond the scheduling horizon. Rebuild from the
        // full saved pools to avoid losing them on each pass.
        {
            var present=baseline.Select(n=>n!["id"]!.GetValue<string>()).ToHashSet();
            Dictionary<string,LibraryProgramApi>? savedIndex=null;
            foreach(var other in byPath.Values.Select(v=>v.Manifest).DistinctBy(m=>m.ProgramId))
            {
                if(!other.EffectiveChannels.Any(c=>c.ChannelId==active.ChannelId) || other.ResolveFolder(_mediaRoot) is null)continue;
                var folder=other.ResolveFolder(_mediaRoot)!;
                if(Path.GetFullPath(folder).Equals(Path.GetFullPath(analysis.ContentRoot),StringComparison.OrdinalIgnoreCase))continue;
                var pool=SchedulingAnalysis(folder,other);
                savedIndex ??= await ReadSavedScheduleIndex(token);
                var indexed=ResolveSavedSchedulePool(pool,savedIndex);
                if(indexed.Count!=pool.Files.Count)throw new IOException("Another program on this timed channel is not fully indexed. Rescan it before rebuilding the schedule.");
                foreach(var item in indexed)
                {
                    if(present.Add(item.Id))baseline.Add(new JsonObject{["type"]="content",["id"]=item.Id,["duration"]=item.Duration});
                    existingPrograms[item.Id]=new JsonObject{["externalId"]=item.Program!.ExternalId};
                }
            }
        }
        var members = new List<RotationMember>();
        foreach (var slot in baseline.DistinctBy(n => n!["id"]!.GetValue<string>()))
        {
            var id = slot!["id"]!.GetValue<string>();
            var durationNode = slot["duration"] ?? slot["durationMs"];
            durations.TryAdd(id, durationNode?.GetValue<double>() ?? 0);
            if (analyzed.TryGetValue(id, out var added))
            {
                members.Add(new(id, "current-program", active.Frequency, request.Schedule.Id, added.Season, added.Episode, slot)
                    { AiringWeight = Y2Kable.Core.AiringFrequency.Resolve(request.ShowTags ?? analysis.ShowTags, added.Tags, added.Season), TimeOfDay=active.TimeOfDay, Assignment=active });
                continue;
            }
            var path = FindLocalPath(existingPrograms[id]);
            if (path is null || !File.Exists(path)) throw new IOException("A channel item cannot be matched to an available local file. Rescan or repair that channel before changing its rotation.");
            var folder = FindContentRoot(path);
            var saved = byPath.GetValueOrDefault(path);
            if (ReadManifest(Path.Combine(folder, ".y2kable-program.json")) is { } local &&
                local.Items.FirstOrDefault(i => ProgramLibraryIndex.SafeCombine(folder, i.RelativePath)?.Equals(path, StringComparison.OrdinalIgnoreCase) == true) is { } localItem &&
                (saved.Manifest is null || local.UpdatedAt > saved.Manifest.UpdatedAt)) saved = (local, localItem);
            if (saved.Manifest is { } owner && (!owner.Enabled || !saved.Item.Enabled ||
                (owner.SchemaVersion >= 4 && owner.Channels is not null && !owner.EffectiveChannels.Any(c => c.ChannelId == active.ChannelId))))
                throw new InvalidDataException("A channel item conflicts with newer saved program settings. Reconcile that channel before changing its rotation; older settings were not restored.");
            var nfo = LoadNfo(Path.ChangeExtension(path, ".nfo"));
            var title = nfo?.Element("title")?.Value ?? Y2Kable.Core.ProgramTitlePresentation.FromVideoFilename(path);
            var season = int.TryParse(nfo?.Element("season")?.Value, out var s) ? s : (int?)null;
            var episode = int.TryParse(nfo?.Element("episode")?.Value, out var ep) ? ep : (int?)null;
            var candidate = ReadExtraMetadata(new(path, Path.GetRelativePath(folder, path), Path.GetFileName(path), 0, season, episode, title, nfo != null, true), nfo, saved.Item, saved.Manifest?.Tags ?? [], new DirectoryInfo(folder).Name);
            files.Add(candidate); programIds[candidate.ItemId] = id;
            var mode = saved.Manifest?.ScheduleMode ?? LegacyScheduleMode(folder, nfo);
            var assignment = saved.Manifest?.EffectiveChannels.FirstOrDefault(c => c.ChannelId == active.ChannelId);
            members.Add(new(id, saved.Manifest?.ProgramId ?? folder, assignment?.Frequency ?? 50, mode, candidate.Season, candidate.Episode, slot)
                { AiringWeight = Y2Kable.Core.AiringFrequency.Resolve(saved.Manifest?.Tags ?? NfoTags(LoadNfo(Path.Combine(folder,"tvshow.nfo"))), candidate.Tags, candidate.Season), TimeOfDay=assignment?.TimeOfDay ?? 0, Assignment=assignment });
        }
        var result=SharedRotation.Build(members,files,programIds,durations);
        var playbook=SchedulerBook();
        var groupPrograms=members.GroupBy(m=>m.Group).ToDictionary(g=>g.Key,g=>g.Key=="current-program" ? analysis.ContentRoot : byPath.FirstOrDefault(p=>p.Value.Manifest.ProgramId==g.Key).Key is {} knownPath ? FindContentRoot(knownPath) : g.Key);
        var media=members.Select(m=>new EventMedia(m.Id,groupPrograms[m.Group],files.First(f=>programIds[f.ItemId]==m.Id),durations[m.Id],m.AiringWeight,
            m.Assignment ?? new ChannelAssignment(active.ChannelId,active.Number,active.Name,m.Frequency){TimeOfDay=m.TimeOfDay}){ScheduleMode=m.Mode}).ToArray();
        bool AllowsAutomaticShow(string folder)=>!playbook.AutomaticEvents.ShowPreferences.Any(p=>p.Value==0&&p.Key.Equals(folder,StringComparison.OrdinalIgnoreCase));
        bool HasAiringBlock(ChannelAssignment c)=>new[]{1,2,4,8,16}.Any(b=>c.FrequencyAt(b)>0);
        var automaticChannels=manifests.Where(m=>m.Enabled&&AllowsAutomaticShow(m.ResolveFolder(_mediaRoot) ?? "")&&m.Items.Any(i=>i.Enabled&&i.Kind==ProgramItemKind.Episode&&Y2Kable.Core.AiringFrequency.Resolve(m.Tags??[],i.Tags??[],i.Season)>0))
            .SelectMany(m=>m.EffectiveChannels).Where(HasAiringBlock).Select(c=>c.ChannelId)
            .Concat(media.Any(m=>m.Weight>0&&m.File.Kind==ProgramItemKind.Episode&&AllowsAutomaticShow(m.Program))?request.EffectiveChannels.Where(HasAiringBlock).Select(c=>c.ChannelId):[]).Distinct().ToArray();
        var realChannels=(await GetChannelsAsync(token)).Where(c=>!c.IsLibraryOnly).Select(c=>c.Id).ToHashSet();
        var origin=dated is null?DateTimeOffset.Now:DateTimeOffset.FromUnixTimeMilliseconds(dated.Origin);
        var slots=dated is null?[]:AutomaticSlots(playbook,automaticChannels.Where(realChannels.Contains),origin.LocalDateTime,origin.AddDays(14).LocalDateTime);
        var commercials=await CommercialsForScheduleAsync(active.ChannelId!,token);
        var branding=BrandingForSchedule(active.ChannelId!);
        if(Offline) {
            branding=HybridMaintenance.LocalBumpers(branding);
            media=HybridMaintenance.LocalBumpers(media);
        }
        var (lineup,events,daily)=SharedSchedule.Generate(active.ChannelId,origin,dated is null?null:origin,clockAnchor,result,members,media,groupPrograms,playbook,slots,dated,dated?.Daily,commercials,branding,Random.Shared);
        result=lineup;
        PlannedDaily=daily?.State;
        PlannedEventSpans=dated is null ? null : events.Select(e=>new Y2Kable.Core.DatedEventSpan(e.Id,dated.Origin+(long)e.Start,dated.Origin+(long)e.End){Automatic=e.Automatic,SuppressedIds=e.SuppressedIds,Type=e.Type,ItemIds=e.ItemIds,Durations=e.DisplayDurations??e.Content.Select(Y2Kable.Core.ClockScheduleStore.Duration).ToArray()}).Concat(dated.ActiveEvents).Concat(dated.RecentEvents).DistinctBy(e=>(e.Id,e.Start)).ToArray();
        if (result.Count > 50000) throw new InvalidDataException("This rotation would be too large. Reduce the priority difference or split the channel before saving.");
        return (result,true);
    }
}
