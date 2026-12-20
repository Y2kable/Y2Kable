using System.Text.Json.Nodes;
using System.Text.Json;
using System.Net.Http.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    // Rebuild only programming, using saved manifests. No metadata/sidecar edits or media copies.
    // Every selected channel is planned successfully before the first lineup is committed.
    public Task<IReadOnlyList<SavedChannelLineup>> RebuildSavedSchedulesAsync(bool apply=false, string? channelId=null, CancellationToken token=default, bool skipUnmanaged=false)
        => RebuildSavedSchedulesAsync(apply,channelId,token,skipUnmanaged,null);
    public async Task<IReadOnlyList<SavedChannelLineup>> RebuildSavedSchedulesAsync(bool apply, string? channelId, CancellationToken token, bool skipUnmanaged, IReadOnlySet<string>? channelIds)
    {
        await MutationGate.WaitAsync(token);
        try
        {
            using var gate=Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!,"Maintenance"));
            var store=SchedulerStore();var before=store.Load();SchedulePlaybookOverride=JsonSerializer.Deserialize<SchedulerPlaybook>(JsonSerializer.Serialize(before))!;
            var plans=await RebuildSavedSchedulesCoreAsync(false,channelId,token,skipUnmanaged,true,channelIds);
            BeforeCommercialCommit?.Invoke();
            if(apply)await CommitSchedulerAsync(plans,store,before,SchedulePlaybookOverride,token);
            return plans;
        }
        finally {SchedulePlaybookOverride=null;MutationGate.Release();}
    }
    internal SchedulerPlaybook? SchedulePlaybookOverride;
    private SchedulerPlaybookStore SchedulerStore()=>new(Path.Combine(Path.GetDirectoryName(_catalogRoot)!,"Scheduler","playbook.json"));
    private SchedulerPlaybook SchedulerBook()=>SchedulePlaybookOverride ?? SchedulerStore().Load();
    internal AutomaticEventSlot[] AutomaticSlots(SchedulerPlaybook book,IEnumerable<string> channels,DateTime first,DateTime last)
    {
        var known=new List<AutomaticEventSlot>();var folder=ClockScheduleStore.Folder(_catalogRoot);
        if(Directory.Exists(folder))foreach(var file in Directory.EnumerateFiles(folder,"*.json"))
        {
            var clock=ClockScheduleStore.Load(_catalogRoot,Path.GetFileNameWithoutExtension(file));
            if(clock is null)continue;
            known.AddRange((clock.Events??[]).Where(e=>e.Automatic&&e.Id.StartsWith("auto-shared-",StringComparison.Ordinal)).Select(e=>new AutomaticEventSlot(e.Id,clock.ChannelId,DateTimeOffset.FromUnixTimeMilliseconds(e.Start).LocalDateTime)));
        }
        known.AddRange(ArchiveSchedulerLibrary.Channels().SelectMany(p=>(p.Archive.Clock?.Events??[]).Where(e=>e.Automatic&&e.Id.StartsWith("auto-shared-",StringComparison.Ordinal)).Select(e=>new AutomaticEventSlot(e.Id,p.Channel,DateTimeOffset.FromUnixTimeMilliseconds(e.Start).LocalDateTime))));
        channels=channels.Concat(ArchiveSchedulerLibrary.Inventory().Where(p=>!book.AutomaticEvents.ShowPreferences.Any(x=>x.Value==0&&x.Key.Equals(p.Edit.LibraryFolder,StringComparison.OrdinalIgnoreCase))).SelectMany(p=>p.Edit.EffectiveChannels).Where(c=>new[]{1,2,4,8,16}.Any(b=>c.FrequencyAt(b)>0)).Select(c=>c.ChannelId)).Distinct();
        known.AddRange(book.RemovedEvents.Where(e=>e.Id.StartsWith("auto-shared-",StringComparison.Ordinal)).Select(e=>new AutomaticEventSlot(e.Id,e.Channel,DateTimeOffset.FromUnixTimeMilliseconds(e.Start).LocalDateTime)));
        return SharedAutomaticEvents.Allocate(book.AutomaticEvents,channels,first,last,known);
    }
    public async Task<SchedulerApplyResult> SaveSchedulerAsync(SchedulerPlaybook draft,CancellationToken token=default)
    {
        await MutationGate.WaitAsync(token);
        try
        {
            using var gate=Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!,"Maintenance"));
            var store=SchedulerStore();var before=store.Load();
            if(before.Revision!=draft.Revision)throw new IOException("Scheduler settings changed elsewhere. Reload saved settings before saving.");
            var copy=JsonSerializer.Deserialize<SchedulerPlaybook>(JsonSerializer.Serialize(draft))!;copy.Validate();SchedulePlaybookOverride=copy;
            copy.AutomaticEvents.BudgetVersion=1; // Use the shared event budget on save, including for older schedules.
            if(JsonSerializer.Serialize(before.AutomaticEvents)!=JsonSerializer.Serialize(copy.AutomaticEvents))copy.AutomaticEvents.ScheduleSeed=Guid.NewGuid().ToString("N");
            var globalChanged=before.DefaultContinuity!=copy.DefaultContinuity || JsonSerializer.Serialize(before.Continuity)!=JsonSerializer.Serialize(copy.Continuity) || JsonSerializer.Serialize(before.AutomaticEvents)!=JsonSerializer.Serialize(copy.AutomaticEvents);
            var changed=before.Events.Select(e=>e.Id).Union(copy.Events.Select(e=>e.Id)).Where(id=>JsonSerializer.Serialize(before.Events.FirstOrDefault(e=>e.Id==id))!=JsonSerializer.Serialize(copy.Events.FirstOrDefault(e=>e.Id==id))).ToHashSet();
            var targets=globalChanged?null:before.Events.Concat(copy.Events).Where(e=>changed.Contains(e.Id) && (e.Flexible&&!e.Resolved || e.Expires>DateTime.Now)).Select(e=>e.Channel).ToHashSet();
            var removalChannels=before.RemovedEvents.Except(copy.RemovedEvents).Concat(copy.RemovedEvents.Except(before.RemovedEvents)).Where(e=>e.End>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Select(e=>e.Channel).ToHashSet();
            if(targets is not null)targets.UnionWith(removalChannels);
            var dailyChanged=before.DailyRules.Concat(copy.DailyRules).Select(r=>r.Id).Distinct().Where(id=>JsonSerializer.Serialize(before.DailyRules.FirstOrDefault(r=>r.Id==id))!=JsonSerializer.Serialize(copy.DailyRules.FirstOrDefault(r=>r.Id==id))).ToHashSet();
            var dailyTargets=before.DailyRules.Concat(copy.DailyRules).Where(r=>dailyChanged.Contains(r.Id) || before.EventsOverrideDaily!=copy.EventsOverrideDaily ||
                before.DailyChannels.FirstOrDefault(c=>c.Channel==r.Channel)!=copy.DailyChannels.FirstOrDefault(c=>c.Channel==r.Channel)).Select(r=>r.Channel).ToHashSet();
            if(targets is not null)targets.UnionWith(dailyTargets);
            var plans=await RebuildSavedSchedulesCoreAsync(false,null,token,true,true,targets);
            var managed=plans.Select(p=>p.ChannelId).ToHashSet();
            if(copy.DailyRules.Any(r=>r.Enabled && (r.Until is null || r.Until>DateTime.Today) && (targets is null || targets.Contains(r.Channel)) && !managed.Contains(r.Channel)))
                throw new IOException("A daily rule uses a channel without saved programming. Add the show to that channel first.");
            if(removalChannels.Except(managed).Any())throw new IOException("This event's channel has no saved programming to fill its opening. The event was not removed.");
            if(copy.Events.Any(e=>!e.Automatic && (targets is null || targets.Contains(e.Channel)) && !managed.Contains(e.Channel) && (e.Flexible && !e.Resolved || e.Expires>DateTime.Now)))throw new IOException("A custom event uses a channel with no saved programming. Choose a channel with an eligible library.");
            copy.Validate();
            var saved=await CommitSchedulerAsync(plans,store,before,copy,token,true);
            var gaps=plans.Select(p=>JsonNode.Parse(p.After)!.AsArray().Where(n=>n?["type"]?.ToString()=="flex").Sum(ClockScheduleStore.Duration)).Sum()/3600000;
            return new(saved,plans.Count,gaps){Notices=plans.SelectMany(p=>p.ClockAfter?.Daily?.Notices??[]).Distinct().ToArray()};
        }
        finally {SchedulePlaybookOverride=null;MutationGate.Release();}
    }
    private async Task<SchedulerPlaybook> CommitSchedulerAsync(IReadOnlyList<SavedChannelLineup> plans,SchedulerPlaybookStore store,SchedulerPlaybook before,SchedulerPlaybook after,CancellationToken token,bool forceSave=false)
    {
        // All custom choices/conflicts have been resolved before either persisted settings or live lineups change.
        SchedulerPlaybook? saved=null;
        if(forceSave || JsonSerializer.Serialize(before)!=JsonSerializer.Serialize(after))saved=store.Save(after,before.Revision);
        try {await ApplyLineupChanges(plans,false,token);return saved ?? before;}
        catch(Exception ex)
        {
            if(saved is not null)
            {
                var restored=store.Save(before with{Revision=saved.Revision},saved.Revision);
                throw new SchedulerApplyException("Schedule update failed; saved scheduler settings were restored. "+ex.Message,restored.Revision,ex);
            }
            throw;
        }
    }
    // Channel settings already hold MutationGate; plan with the draft before saving any state.
    internal ChannelBrandingStore? ScheduleBrandingStore;
    internal string? ScheduleBrandingChannel;
    internal ChannelBranding? ScheduleBrandingOverride;
    internal CommercialLibraryStore? ScheduleCommercialStore;
    internal CommercialLibrary? ScheduleCommercialOverride;
    internal Action? BeforeCommercialCommit;
    private string BrandingRoot => (ScheduleBrandingStore ?? new ChannelBrandingStore()).Root;
    private bool Offline => HybridMaintenance.Enabled(BrandingRoot);
    private async Task<CommercialBreakPicker> CommercialsForScheduleAsync(string channel,CancellationToken token)
    {
        var store=ScheduleCommercialStore ?? new CommercialLibraryStore();
        var library=ScheduleCommercialOverride ?? store.Load();
        var offline=Offline;
        var items=HybridMaintenance.Spots(library,channel,offline);
        if(ScheduleCommercialOverride is null && (items.Any(i=>string.IsNullOrEmpty(i.TunarrId)) || items.Length>0&&((CommercialSelections.Channel(library,channel).EffectivePlacement.Halfway || CommercialSelections.Channel(library,channel).EffectivePlacement.Detected) || CommercialSelections.Channel(library,channel).TimedBreaks.Enabled)))
        {
            using var service=new CommercialService(new HttpClient{BaseAddress=new Uri(_baseUrl),Timeout=TimeSpan.FromSeconds(30)},store);
            var prepared=await service.PrepareAsync(library,null,token,new HashSet<string>{channel},localOnly:offline);
            library=store.Save(prepared,library.Revision);items=HybridMaintenance.Spots(library,channel,offline);
        }
        return new(items,channel,Random.Shared){Midroll=CommercialSelections.Channel(library,channel).EffectivePlacement.Halfway,BetweenShows=CommercialSelections.Channel(library,channel).EffectivePlacement.BetweenShows,UseDetectedBreaks=CommercialSelections.Channel(library,channel).EffectivePlacement.Detected,NativeGroupId=library.MidrollFillerId,
            CommercialsPerBreak=CommercialSelections.BreakCount(library,channel),Timed=CommercialSelections.Channel(library,channel).TimedBreaks,
            GeneralExcludedBlocks=CommercialSelections.Channel(library,channel).GeneralExcludedBlocks,
            KnownCommercialIds=library.Items.Where(i=>i.TunarrId is not null).Select(i=>i.TunarrId!).ToHashSet()};
    }
    internal bool RebuildForOfflineMode;
    private ILookup<string,ChannelAssignment>? _scheduleAssignments;
    private Dictionary<string,LibraryProgramApi>? _rebuildIndex;
    private ChannelBranding? BrandingForSchedule(string channel)
    {
        if(!Guid.TryParse(channel,out _))return null;
        var store=ScheduleBrandingStore ?? new ChannelBrandingStore();
        var value=channel==ScheduleBrandingChannel ? ScheduleBrandingOverride : store.Load(channel);
        if(value?.Scheduled.Any(n=>n.OpeningBumper is {} b && (b.ArchiveSource is null || !Offline) && !File.Exists(store.Bumpers.PathFor(b.Asset)))==true)
            throw new IOException("A network opening bumper is missing. Choose it again in Edit Channel before rebuilding.");
        return value;
    }
    internal Task CommitNetworkPlansAsync(IReadOnlyList<SavedChannelLineup> plans,bool undo=false) => ApplyLineupChanges(plans,undo,CancellationToken.None);
    internal async Task<IReadOnlyList<SavedChannelLineup>> RebuildSavedSchedulesCoreAsync(bool apply=false, string? channelId=null, CancellationToken token=default, bool skipUnmanaged=false, bool maintenanceLocked=false, IReadOnlySet<string>? channelIds=null)
    {
        var previousIndex=_rebuildIndex;
        var previousAssignments=_scheduleAssignments;
        try
        {
            using var gate=maintenanceLocked ? null : Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!,"Maintenance"));
            var inventory=ProgramInventory.Load(_mediaRoot,_catalogRoot,null).Where(r=>r.Enabled).ToArray();
            _scheduleAssignments=inventory.SelectMany(p=>p.Edit.EffectiveChannels).ToLookup(a=>a.ChannelId);
            if(RebuildForOfflineMode) {
                // Use this transaction's inventory, including local channels with inherited Archive filler.
                var branding=ScheduleBrandingStore ?? new ChannelBrandingStore();
                var ids=ArchiveSchedulerLibrary.Channels(branding).Select(p=>p.Channel).ToHashSet();
                var library=(ScheduleCommercialStore ?? new CommercialLibraryStore()).Load();
                foreach(var group in _scheduleAssignments) {
                    var id=group.Key;
                    if(!Guid.TryParse(id,out _) || ids.Contains(id))continue;
                    if(HybridMaintenance.HasArchiveFiller(library,id,branding.Load(id),group))ids.Add(id);
                }
                if(ids.Count==0)return [];
                channelIds=ids;
            }
            var onlyHybrid=channelId!=null?BrandingForSchedule(channelId)?.Archive!=null:channelIds!=null&&channelIds.All(id=>BrandingForSchedule(id)?.Archive!=null);
            var savedIndex=onlyHybrid?new Dictionary<string,LibraryProgramApi>():await ReadSavedScheduleIndex(token);
            _rebuildIndex=savedIndex;
            var plans=new List<SavedChannelLineup>();
            foreach(var channel in (await GetChannelsAsync(token)).Where(c=>!c.IsLibraryOnly && (channelId is null || c.Id==channelId) && (channelIds is null || channelIds.Contains(c.Id!))))
            {
                var source=BrandingForSchedule(channel.Id!);
                if(source?.Music is not null || source?.Weather is not null || source?.Iptv is not null)continue;
                var bumperStore=(ScheduleBrandingStore??new ChannelBrandingStore()).Bumpers;
                foreach(var bumper in _scheduleAssignments[channel.Id!].SelectMany(a=>a.PreShowBumpers))
                    if((bumper.Video.ArchiveSource is null || !Offline) && !File.Exists(bumperStore.PathFor(bumper.Video.Asset)))throw new IOException("A program pre-show bumper is missing. Choose it again in Edit Program before rebuilding.");
                if(source?.Archive is {} archive){
                    await CommercialsForScheduleAsync(channel.Id!,token);
                    var book=SchedulerBook();var now=DateTimeOffset.Now;
                    var eligible=inventory.Where(p=>!book.AutomaticEvents.ShowPreferences.Any(x=>x.Value==0&&x.Key.Equals(p.Edit.LibraryFolder,StringComparison.OrdinalIgnoreCase))).SelectMany(p=>p.Edit.EffectiveChannels).Where(c=>new[]{1,2,4,8,16}.Any(b=>c.FrequencyAt(b)>0)).Select(c=>c.ChannelId);
                    var slots=AutomaticSlots(book,eligible,now.LocalDateTime,now.AddDays(14).LocalDateTime);
                    var next=ArchiveScheduling.BuildScheduled(channel.Id!,archive,source,ScheduleCommercialOverride??(ScheduleCommercialStore??new CommercialLibraryStore()).Load(),now,null,true,book,slots,BrandingRoot);
                    var target=source with{Archive=next,Networks=new NetworkTimeline(next.Origin,next.Lineup.Sum(ClockScheduleStore.Duration),next.Networks??[])};
                    plans.Add(new(channel.Id!,archive.Lineup.ToJsonString(),next.Lineup.ToJsonString()){ArchiveBefore=source,ArchiveAfter=target,ClockBefore=archive.Clock,ClockAfter=next.Clock});continue;
                }
                if(skipUnmanaged && !inventory.Any(r=>r.Edit.EffectiveChannels.Any(c=>c.ChannelId==channel.Id)))continue;
                var owner=inventory.FirstOrDefault(r=>r.Edit.EffectiveChannels.Any(c=>c.ChannelId==channel.Id))
                    ?? throw new IOException($"{channel.Name}: no saved program setup found. The existing lineup was preserved.");
                var edit=owner.Edit;ValidateEditRevision(edit);
                var manifest=ReadManifest(Path.Combine(edit.LibraryFolder,".y2kable-program.json"))
                    ?? throw new IOException("The saved program setup is unavailable: "+edit.Title);
                var analysis=SchedulingAnalysis(edit.LibraryFolder,manifest);
                var registered=ResolveSavedSchedulePool(analysis,savedIndex);
                if(registered.Count!=analysis.Files.Count)throw new IOException(edit.Title+": some saved files are not indexed. No schedule was written.");
                var request=new ProgramImportRequest(edit.LibraryFolder,edit.Title,edit.Year,edit.MediaKind,channel,
                    new(edit.ScheduleMode,edit.ScheduleMode,""),edit.IncludeOnDemand,false,analysis.Files,manifest.Tags)
                    {Channels=edit.EffectiveChannels,EditContext=edit,ExpectedProgramRevision=edit.Revision};
                plans.Add(await ApplyChannelImport(analysis,request,registered,token,preview:true));
            }
            if(channelId is not null && plans.Count==0 && !skipUnmanaged)throw new IOException("Channel not found.");
            if(apply)await ApplyLineupChanges(plans,false,token);
            return plans;
        }
        finally{_rebuildIndex=previousIndex;_scheduleAssignments=previousAssignments;}
    }

    // Replanning preserves existing media identity; it does not reclassify or rescan files.
    private async Task<Dictionary<string,LibraryProgramApi>> ReadSavedScheduleIndex(CancellationToken token)
    {
        if(_rebuildIndex is not null)return _rebuildIndex;
        var result=new Dictionary<string,LibraryProgramApi>(StringComparer.OrdinalIgnoreCase);
        void Accept(IEnumerable<LibraryProgramApi> programs)
        {
            foreach(var p in programs)
                if(p.Program?.ExternalId is {} path && p.Program.State=="ok" && p.Duration>0 && !string.IsNullOrEmpty(p.Id) && File.Exists(path))result.TryAdd(path,p);
        }
        foreach(var channel in (await GetChannelsAsync(token)).Where(c=>!c.IsLibraryOnly))
        {
            var data=await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{channel.Id}/programming",token);
            if(data?["programs"] is JsonObject programs)Accept(programs.Select(p=>p.Value?.Deserialize<LibraryProgramApi>()).OfType<LibraryProgramApi>());
        }
        var sources=await _http.GetFromJsonAsync<JsonArray>($"{_baseUrl}/api/media-sources",token) ?? [];
        foreach(var id in sources.Where(s=>s?["type"]?.ToString()=="local").SelectMany(s=>(s?["libraries"] as JsonArray ?? []).Select(l=>l?["id"]?.ToString())).OfType<string>().Distinct())
            Accept(await _http.GetFromJsonAsync<List<LibraryProgramApi>>($"{_baseUrl}/api/media-libraries/{id}/programs",token) ?? []);
        return result;
    }
    private static List<LibraryProgramApi> ResolveSavedSchedulePool(ProgramAnalysis analysis,Dictionary<string,LibraryProgramApi> index)
    {
        var missing=analysis.Files.Where(f=>!index.ContainsKey(f.FullPath)).ToArray();
        if(missing.Length>0)throw new IOException($"{analysis.SuggestedTitle}: {missing.Length} saved files have no available Tunarr entry: {string.Join(", ",missing.Take(3).Select(f=>f.FileName))}. No schedule was written.");
        return analysis.Files.Select(f=>index[f.FullPath]).ToList();
    }
}

public sealed record SchedulerApplyResult(SchedulerPlaybook Book,int Channels,double OffAirHours)
{
    public string[] Notices { get; init; } = [];
}
public sealed class SchedulerApplyException(string message,long restoredRevision,Exception inner):IOException(message,inner)
{
    public long RestoredRevision { get; }=restoredRevision;
}
