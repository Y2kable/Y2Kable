using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Globalization;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public static class ArchiveScheduling
{
    public static ArchiveChannel Build(string channel,ArchiveChannel source,ChannelBranding branding,CommercialLibrary library,DateTimeOffset origin,Random? random=null,bool preserveCurrent=false)
    {
        var book=new SchedulerPlaybookStore().Load();
        var slots=Array.Empty<AutomaticEventSlot>();
        if(book.AutomaticEvents.Enabled){
            using var service=new ProgramImportService();
            var channels=ProgramInventory.Load().Where(p=>p.Enabled).SelectMany(p=>p.Edit.EffectiveChannels).Select(c=>c.ChannelId).Append(channel);
            slots=service.AutomaticSlots(book,channels,origin.LocalDateTime,origin.AddDays(14).LocalDateTime);
        }
        return BuildScheduled(channel,source,branding,library,origin,random,preserveCurrent,book,slots);
    }
    internal static ArchiveChannel BuildScheduled(string channel,ArchiveChannel source,ChannelBranding branding,CommercialLibrary library,DateTimeOffset origin,Random? random,bool preserveCurrent,SchedulerPlaybook? book,AutomaticEventSlot[] slots,string? brandingRoot=null)
    {
        var owned=source.Videos;
        if(source.AtlasRarity!=null){
            source=AtlasLinks.Expand(source,new ChannelBrandingStore(brandingRoot));
            var nextRevision=AtlasLinks.Fingerprint(source);
            if(nextRevision!=source.AtlasRevision)preserveCurrent=false;
            source=source with{AtlasRevision=nextRevision};
        }
        source.Validate();random??=Random.Shared;
        var offline=HybridMaintenance.Enabled(brandingRoot??new ChannelBrandingStore().Root);
        var active=source.Videos.Where(v=>v.Enabled&&!v.OutOfRotation&&(!v.IsLibrary||File.Exists(v.LibraryFile))&&(!offline||v.IsLibrary)).ToArray();
        var limited=source.Videos.Any(v=>v.OutOfRotation)||offline||source.Videos.Any(v=>v.Enabled&&v.IsLibrary&&!File.Exists(v.LibraryFile));
        source=source with{OfflineMode=offline};
        if(active.Length==0)return source with{Videos=owned,Origin=origin.ToUnixTimeMilliseconds(),Lineup=[],Programs=new(),Commercials=[],Bumpers=[],Networks=[],Clock=source.Clock?.Daily is {} savedDaily?new ClockScheduleState(channel,origin.ToUnixTimeMilliseconds(),0,TimeZoneInfo.Local.Id,ClockScheduleStore.Hash([])){Daily=savedDaily with{Occurrences=[]}}:null};
        var priorDaily=source.Clock?.Daily;
        var dated=preserveCurrent&&source.Lineup.Count>0?DatedSchedule.PreserveCurrent(source.Lineup,source.Origin,origin.ToUnixTimeMilliseconds(),source.Clock??new ClockScheduleState(channel,source.Origin,0,TimeZoneInfo.Local.Id,ClockScheduleStore.Hash(source.Lineup)){Networks=source.Networks},book:book):null;
        if(limited&&dated is not null){var excluded=source.Videos.Except(active).Select(v=>v.Id).ToHashSet();if(dated.Prefix.Any(n=>n?["id"]?.ToString() is {} id&&excluded.Contains(id)))dated=null;}
        if(offline) {
            if(dated!=null && HybridMaintenance.ContainsRemoteSpot(dated,library,branding,source.Videos.SelectMany(v=>v.PreShowBumpers)))dated=null;
            branding=HybridMaintenance.LocalBumpers(branding)!;
        }
        if(dated is not null)origin=DateTimeOffset.FromUnixTimeMilliseconds(dated.Origin);
        var members=active.Select(v=>new RotationMember(v.Id,v.Show.Length==0?v.Item:v.Show,v.Frequency,v.Mode,v.Season,v.Episode,new JsonObject{["type"]="content",["id"]=v.Id,["duration"]=v.DurationMs}){AiringWeight=AiringFrequency.Resolve(v.ProgramTags,v.Tags,v.Season),TimeOfDay=v.Blocks,Assignment=ArchiveProgramService.Assignment(channel,v)}).ToArray();
        var rotation=SharedRotation.Build(members,active.Select(ArchiveProgramService.Candidate).ToArray(),active.ToDictionary(v=>v.Id,v=>v.Id),active.ToDictionary(v=>v.Id,v=>v.DurationMs),random);
        var chosen=HybridMaintenance.Spots(library,channel,offline).Where(i=>!string.IsNullOrWhiteSpace(i.TunarrId)).ToArray();var options=CommercialSelections.Channel(library,channel);
        var picker=new CommercialBreakPicker(chosen,channel,random){GeneralExcludedBlocks=options.GeneralExcludedBlocks,Midroll=options.EffectivePlacement.Halfway,BetweenShows=options.EffectivePlacement.BetweenShows,UseDetectedBreaks=options.EffectivePlacement.Detected,NativeGroupId=library.MidrollFillerId,CommercialsPerBreak=CommercialSelections.BreakCount(library,channel),Timed=options.TimedBreaks,KnownCommercialIds=library.Items.Select(i=>i.TunarrId).OfType<string>().ToHashSet()};
        var media=ArchiveSchedulerLibrary.Media(channel,source with{Videos=active});
        if(offline)media=HybridMaintenance.LocalBumpers(media);
        if(limited&&book!=null){
            book=JsonSerializer.Deserialize<SchedulerPlaybook>(JsonSerializer.Serialize(book))!;
            var ids=media.Select(m=>m.File.ItemId).ToHashSet();
            book.DailyRules.RemoveAll(r=>r.Channel==channel&&(!media.Any(m=>m.Program==r.Program)||(r.Mode!="random"&&(r.EpisodeId==null||!ids.Contains(r.EpisodeId)))));
            foreach(var e in book.Events.Where(e=>e.Channel==channel)){
                e.EpisodeItemIds=e.EpisodeItemIds.Where(ids.Contains).ToArray();
                var kept=e.ResolvedItemIds.Select((id,i)=>(id,i)).Where(x=>ids.Contains(x.id)).ToArray();
                e.ResolvedDurations=kept.Select(x=>e.ResolvedDurations[x.i]).ToArray();e.ResolvedItemIds=kept.Select(x=>x.id).ToArray();if(e.Resolved&&kept.Length>0)e.Hours=e.ResolvedDurations.Sum()/3600000;
            }
            book.Events.RemoveAll(e=>e.Channel==channel&&(e.Resolved&&e.ResolvedItemIds.Length==0||e.MovieItemId is {} movie&&!ids.Contains(movie)||e.Type=="episodes"&&e.EpisodeItemIds.Length==0));
        }
        var keys=active.GroupBy(ArchiveSchedulerLibrary.Show).ToDictionary(g=>g.Key,g=>ArchiveSchedulerLibrary.Key(channel,g.First()));
        var breakStore=new ArchiveBreakStore(brandingRoot);
        var remoteBreaks=picker.UseDetectedBreaks?active.Where(v=>!v.IsLibrary&&v.Kind=="Episode").ToDictionary(v=>v.Id,v=>breakStore.Load(v)?.Suitable()??[]):null;
        var (lineup,events,daily)=SharedSchedule.Generate(channel,origin,origin,origin.LocalDateTime.TimeOfDay,rotation,members,media,keys,book,slots,dated,priorDaily,picker,branding,random,limited,remoteBreaks);
        if(lineup.Count>50000)throw new IOException("This Archive schedule exceeds 50,000 entries. Use longer videos or split the library between channels.");
        var programs=preserveCurrent?(JsonObject)source.Programs.DeepClone():new JsonObject();
        foreach(var v in source.Videos)programs[v.Id]=new JsonObject{["program"]=new JsonObject{["externalId"]=v.Url,["title"]=v.Title,["summary"]=v.Description,["show"]=new JsonObject{["title"]=v.Show.Length>0?v.Show:v.Item},["season"]=new JsonObject{["index"]=v.Season??0},["episodeNumber"]=v.Episode??0}};
        foreach(var ad in chosen)programs[ad.TunarrId!]=new JsonObject{["program"]=new JsonObject{["externalId"]=ad.Path,["title"]=ad.Title}};
        var bumperIds=new List<string>();var assets=new ChannelBrandingStore().Bumpers;
        foreach(var network in branding.Scheduled.Where(n=>n.OpeningBumper is not null)){var bumper=network.OpeningBumper!;bumperIds.Add(bumper.TunarrId);programs[bumper.TunarrId]=new JsonObject{["program"]=new JsonObject{["externalId"]=bumper.ArchiveSource?.Url??assets.PathFor(bumper.Asset),["title"]=bumper.Title}};}
        foreach(var bumper in media.SelectMany(v=>v.Assignment.PreShowBumpers).Select(b=>b.Video).DistinctBy(b=>b.TunarrId)) {
            bumperIds.Add(bumper.TunarrId);
            programs[bumper.TunarrId]=new JsonObject{["program"]=new JsonObject{["externalId"]=bumper.ArchiveSource?.Url??assets.PathFor(bumper.Asset),["title"]=bumper.Title}};
        }
        var networks=NetworkTimeline.Extract(lineup);
        var spans=events.Select(e=>new DatedEventSpan(e.Id,origin.ToUnixTimeMilliseconds()+(long)e.Start,origin.ToUnixTimeMilliseconds()+(long)e.End){Automatic=e.Automatic,SuppressedIds=e.SuppressedIds,Type=e.Type,ItemIds=e.ItemIds,Durations=e.DisplayDurations??e.Content.Select(ClockScheduleStore.Duration).ToArray()}).Concat(dated?.ActiveEvents??[]).Concat(dated?.RecentEvents??[]).DistinctBy(e=>(e.Id,e.Start)).ToArray();
        var clock=new ClockScheduleState(channel,origin.ToUnixTimeMilliseconds(),0,TimeZoneInfo.Local.Id,ClockScheduleStore.Hash(lineup)){Networks=networks,Events=spans,Daily=daily?.State??dated?.Daily,EventRefreshAfter=origin.AddDays(13).ToUnixTimeMilliseconds()};
        // Keep only the guide metadata needed by this schedule. Linked media stay with their owners.
        if(source.AtlasRarity!=null){
            var scheduled=lineup.Select(n=>n?["id"]?.ToString()).OfType<string>().ToHashSet();
            foreach(var v in source.Videos.Skip(owned.Length)){
                if(!scheduled.Contains(v.Id))programs.Remove(v.Id);
                else programs[v.Id]!["atlasCategory"]=v.Category;
            }
        }
        return source with{Videos=owned,Origin=origin.ToUnixTimeMilliseconds(),Lineup=lineup,Programs=programs,Commercials=chosen.Select(i=>i.TunarrId!).ToArray(),Bumpers=bumperIds.ToArray(),Networks=networks,Clock=clock};
    }
    public static Task<double> ProbeDuration(string url,CancellationToken token)=>Probe(url,token,false);
    public static Task<double> ProbeVideo(string url,CancellationToken token)=>Probe(url,token,true);
    static async Task<double> Probe(string url,CancellationToken token,bool video)
    {
        ArchiveCatalog.Address(url);var start=new ProcessStartInfo(CommercialScanner.FindProbe()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        if(video){start.ArgumentList.Add("-select_streams");start.ArgumentList.Add("V:0");}
        foreach(var a in new[]{"-v","error","-rw_timeout","15000000","-show_entries",video?"stream=codec_type:format=duration":"format=duration","-of","default=noprint_wrappers=1:nokey=1",url})start.ArgumentList.Add(a);
        using var process=Process.Start(start)??throw new IOException("Could not inspect this video.");var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try{await process.WaitForExitAsync(deadline.Token);}catch{if(!process.HasExited)process.Kill();await process.WaitForExitAsync(CancellationToken.None);throw;}
        var text=await output;await error;
        if(video){
            var lines=text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            if(lines.Length<2 || lines[0]!="video")throw new IOException("Choose a playable video with a readable duration.");
            text=lines[^1];
        }
        if(process.ExitCode!=0||!double.TryParse(text.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)||!double.IsFinite(value)||value<=0)throw new IOException("Duration could not be read. Enter its duration or leave this video unselected.");return value*1000;
    }
}
