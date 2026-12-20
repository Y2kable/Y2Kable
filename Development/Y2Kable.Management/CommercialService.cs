using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class CommercialService : IDisposable
{
    readonly HttpClient http;
    public CommercialLibraryStore Store { get; }
    internal Func<ProgramImportService> SchedulerFactory { get; set; } = () => new();
    public CommercialService(HttpClient? client=null, CommercialLibraryStore? store=null)
    {
        http=client??new HttpClient{BaseAddress=new Uri(Y2KableRuntimeConfig.Load().TunarrBaseUrl),Timeout=TimeSpan.FromSeconds(30)};
        Store=store??new();
    }
    public Task<CommercialLibrary> PrepareAsync(CommercialLibrary library,IProgress<string>? progress,CancellationToken token)
        => PrepareAsync(library,progress,token,null);
    public async Task<CommercialLibrary> PrepareAsync(CommercialLibrary library,IProgress<string>? progress,CancellationToken token,IReadOnlySet<string>? channelIds,bool localOnly=false)
    {
        var referenced=channelIds is null ? CommercialSelections.Referenced(library) : channelIds.SelectMany(c=>CommercialSelections.ForChannel(library,c,false).Select(i=>i.Id)).ToHashSet();
        if(localOnly)referenced.ExceptWith(library.Items.Where(i=>i.ArchiveSource!=null).Select(i=>i.Id));
        var wanted=library.Items.Where(i=>referenced.Contains(i.Id)&&CommercialSelections.Available(i)).ToArray();
        for(int i=0;i<wanted.Length;i++)if(wanted[i].ArchiveSource is not null)
            wanted[i]=wanted[i] with{RegistrationFile=await ArchiveFillerRegistration.Prepare(wanted[i],Store.Root,token)};
        var skipped=library.Items.Count(i=>referenced.Contains(i.Id)&&!CommercialSelections.Available(i));
        if(skipped>0)progress?.Report($"Skipping {skipped} missing, changed or unreadable commercials. Rescan them to check again.");
        // Defer codec handling to playback so registration accepts streams such as Opus.
        var sources=await http.GetFromJsonAsync<JsonArray>("/api/media-sources",token)??[];
        string RegistrationRoot(CommercialItem i)=>i.ArchiveSource is null?Path.GetDirectoryName(i.RegistrationPath)!:Path.Combine(Store.Root,"Archive Registration");
        var result=library.Items.ToDictionary(i=>i.Id,i=>wanted.FirstOrDefault(w=>w.Id==i.Id) is {} prepared?prepared with{TunarrId=null}:i);
        foreach(var folder in wanted.Select(RegistrationRoot).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();progress?.Report("Registering commercials: "+new DirectoryInfo(folder).Name);
            bool Covers(string path,string root)=>path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
            var source=sources.FirstOrDefault(s=>s?["type"]?.ToString()=="local" && s["mediaType"]?.ToString()=="other_videos" &&
                (s["paths"] as JsonArray??[]).Any(p=>Covers(Path.Combine(folder,"file"),p!.ToString())));
            if(source is null)
            {
                using var created=await http.PostAsJsonAsync("/api/media-sources",new {type="local",name="Y2Kable Commercials · "+new DirectoryInfo(folder).Name,mediaType="other_videos",paths=new[]{folder},pathReplacements=Array.Empty<object>()},token);
                created.EnsureSuccessStatusCode();var sourceId=(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!.ToString();
                source=await http.GetFromJsonAsync<JsonObject>("/api/media-sources/"+sourceId,token)??throw new IOException("Tunarr source not available yet. Try Apply again after its scan finishes.");
                sources.Add(source.DeepClone());
            }
            var libraries=(source["libraries"] as JsonArray??[]).Where(l=>l?["externalKey"] is {} p && Covers(Path.Combine(folder,"file"),p.ToString())).ToArray();
            foreach(var lib in libraries)
            {
                var listing=await http.GetFromJsonAsync<JsonArray>($"/api/media-libraries/{lib!["id"]}/programs",token)??[];
                var entries=listing.Where(p=>p?["program"]?["state"]?.ToString()=="ok").ToArray();
                foreach(var item in wanted.Where(i=>RegistrationRoot(i).Equals(folder,StringComparison.OrdinalIgnoreCase)))
                {
                    var match=entries.FirstOrDefault(p=>string.Equals(p?["program"]?["externalId"]?.ToString(),item.RegistrationPath,StringComparison.OrdinalIgnoreCase));
                    if(match?["id"] is {} id && (match["duration"]?.GetValue<double>()??0)>0)
                        result[item.Id]=item with {TunarrId=id.ToString(),DurationMs=item.ArchiveSource is null?match["duration"]!.GetValue<double>():item.DurationMs};
                }
                var folderItems=wanted.Where(i=>RegistrationRoot(i).Equals(folder,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(folderItems.Any(i=>result[i.Id].TunarrId is null))
                {
                    using var scan=await http.PostAsync($"/api/media-sources/{source["id"]}/libraries/{lib["id"]}/scan?forceScan=true",null,token);scan.EnsureSuccessStatusCode();
                    // Tunarr indexes Archive placeholders individually. One scan can take
                    // minutes on a large first install. Poll that scan without restarting it.
                    int pendingArchive=folderItems.Count(i=>i.ArchiveSource!=null && result[i.Id].TunarrId is null);
                    // A five-spot channel can share a folder with hundreds of General
                    // spots. A forced scan revisits that entire library.
                    int scanSize=pendingArchive==0?0:listing.Count+pendingArchive;
                    var budget=TimeSpan.FromSeconds(Math.Clamp(scanSize*2,45,900));
                    var waiting=System.Diagnostics.Stopwatch.StartNew();
                    while(waiting.Elapsed<budget && folderItems.Any(i=>result[i.Id].TunarrId is null))
                    {
                        await Task.Delay(scanSize>45?3000:1000,token);progress?.Report("Waiting for Tunarr to index commercials…");
                        var updated=await http.GetFromJsonAsync<JsonArray>($"/api/media-libraries/{lib["id"]}/programs",token)??[];
                        var indexed=updated.Where(p=>p?["program"]?["state"]?.ToString()=="ok")
                            .ToLookup(p=>p!["program"]!["externalId"]?.ToString()??"",StringComparer.OrdinalIgnoreCase);
                        foreach(var item in folderItems.Where(i=>result[i.Id].TunarrId is null))
                        {
                            var match=indexed[item.RegistrationPath].FirstOrDefault();
                            if(match?["id"] is {} id && (match["duration"]?.GetValue<double>()??0)>0)result[item.Id]=item with{TunarrId=id.ToString(),DurationMs=item.ArchiveSource is null?match["duration"]!.GetValue<double>():item.DurationMs};
                        }
                    }
                }
            }
        }
        if(wanted.Any(i=>result[i.Id].TunarrId is null))throw new IOException("Tunarr has not finished indexing the assigned commercials. Try again after the scan finishes. No channel schedule was changed.");
        if(wanted.Length>0 && library.Channels.Any(c=>(c.EffectivePlacement.Halfway || c.EffectivePlacement.Detected || c.TimedBreaks.Enabled)&&(channelIds is null||channelIds.Contains(c.ChannelId))))
        {
            // Tunarr requires a real filler identity for guide grouping and play-history
            // foreign keys. The empty native group holds no selection rules or copied media.
            var groups=await http.GetFromJsonAsync<JsonArray>("/api/filler-lists",token)??[];
            var group=groups.FirstOrDefault(g=>g?["id"]?.ToString()==library.MidrollFillerId)
                ?? groups.FirstOrDefault(g=>g?["name"]?.ToString()=="Y2Kable · scheduled commercial breaks");
            var groupId=group?["id"]?.ToString();
            if(groupId is null)
            {
                using var created=await http.PostAsJsonAsync("/api/filler-lists",new{name="Y2Kable · scheduled commercial breaks",programs=Array.Empty<object>()},token);
                created.EnsureSuccessStatusCode();groupId=(await created.Content.ReadFromJsonAsync<JsonObject>(token))?["id"]?.ToString();
            }
            if(!Guid.TryParse(groupId,out _))throw new IOException("Tunarr could not prepare mid-roll breaks. No schedule was changed.");
            library=library with{MidrollFillerId=groupId};
        }
        return library with{Items=library.Items.Select(i=>result[i.Id]).ToArray()};
    }
    public async Task ApplyAsync(string expectedRevision,IProgress<string>? progress,CancellationToken token)
    {
        var current=Store.Load();if(current.Revision!=expectedRevision)throw new IOException("Reload the commercial library before applying.");
        var targets=await Targets(current,token);
        if(targets.Count==0){if(current.PendingChannels.Length>0)Store.Save(current with{PendingChannels=[]},current.Revision);progress?.Report("No changed channel selections to apply.");return;}
        var ready=await PrepareAsync(current,progress,token,targets);var saved=Store.Save(ready,current.Revision);
        targets=await Targets(saved,token);
        var pending=saved.PendingChannels.ToHashSet();
        if(pending.Count==0){progress?.Report("No changed channel selections to apply.");return;}
        progress?.Report("Planning affected two-week schedules with the saved commercials-per-break settings…");
        using var programs=SchedulerFactory();
        programs.ScheduleCommercialStore=Store;
        programs.ScheduleCommercialOverride=saved;
        programs.BeforeCommercialCommit=()=>{if(Store.Load().Revision!=saved.Revision)throw new IOException("Commercials changed while schedules were being prepared. Apply again to use the latest settings.");};
        // The existing transaction plans every affected lineup first and rolls back on failure.
        await programs.RebuildSavedSchedulesAsync(true,null,token,true,targets);
        Store.Save(saved with{PendingChannels=[]},saved.Revision);
        progress?.Report("Commercial assignments applied. New streams use the updated schedules.");
    }
    async Task<HashSet<string>> Targets(CommercialLibrary library,CancellationToken token)
    {
        var ids=library.PendingChannels.Where(c=>c!="*").ToHashSet();
        if(library.PendingChannels.Contains("*"))
        {
            var channels=await http.GetFromJsonAsync<JsonArray>("/api/channels",token)??[];
            foreach(var channel in channels)
            {
                var id=channel!["id"]!.ToString();var config=CommercialSelections.Channel(library,id);
                if(!library.Channels.Any(c=>c.ChannelId==id)&&!library.Items.Any(i=>i.Rules.Any(r=>r.Channels.Contains(id))))ids.Add(id);
            }
        }
        return ids;
    }
    public void Dispose()=>http.Dispose();
}
