using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record ScheduledEventFile(string Id,string Program,string Show,string Title,ProgramItemKind Kind,int? Season,int? Episode,double Duration)
{
    public string Label => Kind==ProgramItemKind.Movie ? Title : $"{Show} · S{Season:00}E{Episode:00} · {Title}";
}
public sealed record ScheduledEventEntry(string Id,string ChannelId,string Channel,DateTime Start,DateTime End,bool Automatic,
    string Type,ScheduledEventFile[] Files,ScheduleEventRule? Rule,bool Scheduled,string Warning="")
{
    public string Name { get; set; } = "";
    public string ExplicitName { get; private set; } = "";
    public string DefaultName => ScheduledEventNames.FromContent(Files.Select(f=>(f.Show,f.Title,f.Kind==ProgramItemKind.Movie)));
    public string Source => Automatic?"Automatic":"Custom";
    public string Status => Warning.Length>0 ? "Needs attention" : !Scheduled?"Not in current schedule":End<=DateTime.Now?"Finished":Start<=DateTime.Now?"Playing":"Upcoming";
    public string When => Start.ToString("ddd MMM d, h:mm tt");
    public string Until => End.ToString("h:mm tt");
    public string Contents => string.Join(" · ",Files.Select(f=>f.Label));
    public bool Matches(string text) => (Name+" "+Channel+" "+Contents).Contains(text.Trim(),StringComparison.OrdinalIgnoreCase);
    public void RemoveFrom(SchedulerPlaybook draft)
    {
        draft.Events.RemoveAll(e=>e.Id==Id && e.Channel==ChannelId);
        if(!Scheduled)return;
        var start=new DateTimeOffset(Start).ToUnixTimeMilliseconds();var end=new DateTimeOffset(End).ToUnixTimeMilliseconds();
        if(!draft.IsEventRemoved(ChannelId,Id,start))draft.RemovedEvents.Add(new(Id,ChannelId,start,end));
    }
    public void ApplyName(IReadOnlyDictionary<string,string> names)
    {
        var saved=names.TryGetValue(ScheduledEventNames.Key(ChannelId,Id),out var label)?label:Rule?.Name;
        ExplicitName=ScheduledEventNames.IsPlaceholder(saved,Channel.Contains(" · ")?Channel.Split(" · ",2)[1]:Channel)?"":saved!;
        Name=ExplicitName.Length==0?DefaultName:ExplicitName;
    }
    public ScheduleEventRule EditableRule()
    {
        if(Warning.Length>0)throw new IOException(Warning);
        if(Rule is not null)return Rule with{Name=ExplicitName};
        if(Files.Length==0 || Files.Any(f=>string.IsNullOrEmpty(f.Id)))throw new IOException("This event's files could not be matched to the library. Refresh the table after checking its channel.");
        return new(){Id=Id,Channel=ChannelId,Name=ExplicitName,Automatic=false,Flexible=true,Resolved=true,
            Type=Type.Length>0?Type:Files.Any(f=>f.Kind==ProgramItemKind.Movie)?"movies":"episodes",
            Start=Start,Expires=Start.AddHours(Files.Sum(f=>f.Duration)/3600000),RequestedDate=Start.Date,RequestedTime=Start.TimeOfDay,Hours=Files.Sum(f=>f.Duration)/3600000,
            Programs=Files.Select(f=>f.Program).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            EpisodeItemIds=Files.All(f=>f.Kind==ProgramItemKind.Episode)?Files.Select(f=>f.Id).Distinct().ToArray():[],
            ResolvedItemIds=Files.Select(f=>f.Id).ToArray(),ResolvedDurations=Files.Select(f=>f.Duration).ToArray(),AutomaticOrder=false,InOrder=true};
    }
}

public sealed partial class ProgramImportService
{
    public async Task<ScheduledEventEntry[]> GetScheduledEventsAsync(CancellationToken token=default)
    {
        var book=SchedulerStore().Load();
        var names=new ScheduledEventNames(Path.Combine(Path.GetDirectoryName(_catalogRoot)!,"Scheduler","event-names.json")).Load();
        var files=new Dictionary<string,ScheduledEventFile>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in ProgramInventory.Load(_mediaRoot,_catalogRoot,null))
        {
            var manifest=ReadManifest(Path.Combine(p.Edit.LibraryFolder,".y2kable-program.json"));
            foreach(var item in manifest?.Items ?? [])
                if(ProgramLibraryIndex.SafeCombine(p.Edit.LibraryFolder,item.RelativePath) is {} path)
                    files[path]=new(item.Id,p.Edit.LibraryFolder,p.Name,item.Title,item.Kind,item.Season,item.Episode,0);
        }
        foreach(var pair in ArchiveSchedulerLibrary.Channels())foreach(var video in pair.Archive.Videos.Where(v=>!v.IsLibrary))
            files[video.Url]=new(video.Id,ArchiveSchedulerLibrary.Key(pair.Channel,video),ArchiveSchedulerLibrary.Show(video),video.Title,ArchiveProgramService.Candidate(video).Kind,video.Season,video.Episode,video.DurationMs);
        var byId=files.Values.DistinctBy(f=>f.Id).ToDictionary(f=>f.Id);
        Dictionary<string,ScheduledEventFile> ForChannel(string channel)
        {
            var scoped=new Dictionary<string,ScheduledEventFile>(byId);
            foreach(var video in new ChannelBrandingStore().Load(channel)?.Archive?.Videos??[])
                scoped[video.Id]=new(video.Id,ArchiveSchedulerLibrary.Key(channel,video),ArchiveSchedulerLibrary.Show(video),video.Title,ArchiveProgramService.Candidate(video).Kind,video.Season,video.Episode,video.DurationMs);
            return scoped;
        }
        var result=new List<ScheduledEventEntry>();
        foreach(var channel in (await GetChannelsAsync(token)).Where(c=>!c.IsLibraryOnly))
        {
            var archive=new ChannelBrandingStore().Load(channel.Id!)?.Archive;
            var clock=archive?.Clock??ClockScheduleStore.Load(_catalogRoot,channel.Id!);
            var spans=clock?.Events ?? [];
            if(spans.Length==0)continue;
            var channelFiles=ForChannel(channel.Id!);
            // Validate against actual generated programming, including legacy events without item metadata.
            var data=archive is null?await _http.GetFromJsonAsync<JsonObject>($"{_baseUrl}/api/channels/{channel.Id}/programming",token):new JsonObject{["lineup"]=archive.Lineup.DeepClone(),["programs"]=archive.Programs.DeepClone()};
            var lineup=data?["lineup"] as JsonArray ?? [];
            var programs=data?["programs"] as JsonObject ?? new();
            var valid=clock!.LineupHash==ClockScheduleStore.Hash(lineup);
            var slots=new List<(double At,JsonNode Node)>();double at=clock.StartTime;
            foreach(var node in lineup.OfType<JsonNode>()){slots.Add((at,node));at+=ClockScheduleStore.Duration(node);}
            foreach(var span in spans.DistinctBy(e=>(e.Id,e.Start)))
            {
                if(book.IsEventRemoved(channel.Id!,span.Id,span.Start))continue;
                var content=new List<ScheduledEventFile>();
                var warning=valid?"":"This channel changed outside its saved schedule. Rebuild this channel to refresh its events before editing.";
                if(span.ItemIds.Length>0 && span.ItemIds.Length==span.Durations.Length)
                {
                    for(int i=0;i<span.ItemIds.Length;i++)
                        if(channelFiles.TryGetValue(span.ItemIds[i],out var item))content.Add(item with{Duration=span.Durations[i]});
                        else warning="A scheduled file is no longer in the library. Check its channel before editing this event.";
                }
                else
                {
                    foreach(var slot in slots.Where(s=>s.At>=span.Start-1 && s.At<span.End-1))
                    {
                        var id=slot.Node["id"]?.ToString();
                        var path=id is null?null:programs[id]?["program"]?["externalId"]?.ToString();
                        if(path is not null && files.TryGetValue(path,out var file))
                        {
                            if(channelFiles.TryGetValue(file.Id,out var scopedFile))file=scopedFile;
                            var duration=ClockScheduleStore.Duration(slot.Node);
                            if((slot.Node["startOffsetMs"]?.GetValue<double>()??0)>0 && content.LastOrDefault()?.Id==file.Id)
                                content[^1]=content[^1] with{Duration=content[^1].Duration+duration};
                            else content.Add(file with{Duration=duration});
                        }
                        else if(slot.Node["type"]?.ToString()=="content")warning="A scheduled file could not be matched to the library. Check its channel before editing this event.";
                    }
                }
                if(content.Count==0 && warning.Length==0)warning="No library files could be found for this event. Refresh after checking its channel.";
                var rule=book.Events.FirstOrDefault(e=>e.Id==span.Id && e.Channel==channel.Id);
                var entry=new ScheduledEventEntry(span.Id,channel.Id!,channel.ToString(),DateTimeOffset.FromUnixTimeMilliseconds(span.Start).LocalDateTime,
                    DateTimeOffset.FromUnixTimeMilliseconds(span.End).LocalDateTime,span.Automatic,span.Type.Length>0?span.Type:rule?.Type??"",content.ToArray(),rule,true,warning);
                entry.ApplyName(names);result.Add(entry);
            }
        }
        var channels=await GetChannelsAsync(token);
        foreach(var rule in book.Events.Where(e=>!result.Any(r=>r.Id==e.Id && r.ChannelId==e.Channel)))
        {
            var channelFiles=ForChannel(rule.Channel);
            var content=(rule.ResolvedItemIds.Length>0?rule.ResolvedItemIds:rule.EpisodeItemIds).Select((id,i)=>channelFiles.TryGetValue(id,out var file)?file with{Duration=i<rule.ResolvedDurations.Length?rule.ResolvedDurations[i]:0}:null).OfType<ScheduledEventFile>().ToArray();
            var entry=new ScheduledEventEntry(rule.Id,rule.Channel,channels.FirstOrDefault(c=>c.Id==rule.Channel)?.ToString()??rule.Channel,rule.Start,rule.Start.AddHours(rule.Hours),false,rule.Type,content,rule,false);
            entry.ApplyName(names);result.Add(entry);
        }
        return result.OrderBy(e=>e.Start).ThenBy(e=>e.Channel).ToArray();
    }
}
