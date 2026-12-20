using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public sealed record AdminGuideEntry(string Name,string File,string Kind,string Category,long Start,long Stop)
{
    public string EpisodeTitle {get;init;}="";
}
public sealed record AdminGuideChannel(string Name,AdminGuideEntry[] Entries,string? Error=null);
public static class DetailedGuideService
{
    public sealed record SavedMetadata(string Title,string Category)
    {
        public string Series {get;init;}="";
    }
    internal static Dictionary<string,SavedMetadata> ReadMetadata(Y2KableRuntimeConfig config)
    {
        var result=new Dictionary<string,SavedMetadata>(StringComparer.OrdinalIgnoreCase);
        if(!Directory.Exists(config.ProgramCatalogRoot))return result;
        foreach(var path in Directory.EnumerateFiles(config.ProgramCatalogRoot,"*.json")) {
            var manifest=ProgramImportService.ReadManifest(path);
            if(manifest?.ResolveFolder(config.MediaRoot) is not {} folder)continue;
            foreach(var item in manifest.Items) {
                var file=ProgramLibraryIndex.SafeCombine(folder,item.RelativePath);if(file is null)continue;
                var tags=TagRules.Effective(manifest.Tags,item.Tags??[],item.RemovedTags??[]);
                result[file]=new(item.Title,Category(tags,item.Kind==ProgramItemKind.Movie)){Series=manifest.Title};
            }
        }
        return result;
    }
    internal static string Category(IEnumerable<string> tags,bool movie)
    {
        // Kid-safe is a parental flag, not an instruction to recolor the viewer guide.
        var colors=TagRules.Visible(tags.Where(t=>!t.Equals("kid-safe",StringComparison.OrdinalIgnoreCase)),movie);
        return colors.FirstOrDefault(t=>t is "kids" or "sports" or "movies")??"television";
    }
    // Inspect the same playback segments, never the viewer's grouped programme projection.
    public static AdminGuideEntry[] Entries(PlaybackTimeline timeline,JsonObject programs,CommercialLibrary filler,IReadOnlyDictionary<string,SavedMetadata>? metadata=null)
    {
        return Entries(timeline,programs,filler,metadata,null);
    }
    private static AdminGuideEntry[] Entries(PlaybackTimeline timeline,JsonObject programs,CommercialLibrary filler,IReadOnlyDictionary<string,SavedMetadata>? metadata,IReadOnlyDictionary<string,string>? archiveCategories)
    {
        var parents=timeline.Programs.ToDictionary(p=>p.Key);
        return timeline.Segments.Select(segment=>{
            var p=programs[segment.Id]?["program"];
            var item=filler.Items.FirstOrDefault(i=>i.TunarrId==segment.Id);
            var kind=segment.Kind=="commercial"?"Filler / Advertisement":segment.Kind=="bumper"?"Bumper":p?["type"]?.ToString()??segment.Kind;
            var saved=segment.Path is {} path&&metadata is not null&&metadata.TryGetValue(path,out var found)?found:null;
            var category=archiveCategories?.GetValueOrDefault(segment.Id)?.ToLowerInvariant()??saved?.Category??p?["category"]?.ToString()?.ToLowerInvariant()??Category(p?["tags"] is JsonArray tags?tags.Select(t=>t is JsonObject?t["name"]?.ToString()??"":t?.ToString()??""):[],p?["type"]?.ToString()=="movie");
            if(category=="movie")category="movies";
            var title=item?.Title??saved?.Title??p?["title"]?.ToString()??(segment.Kind=="unavailable"?"Off air / unavailable":"Untitled");
            var series=saved?.Series;
            if(string.IsNullOrWhiteSpace(series))series=segment.ParentKey is {} key&&parents.TryGetValue(key,out var parent)?parent.ShowName:p?["show"]?["title"]?.ToString();
            bool seriesSports=archiveCategories is not null && category=="sports" && segment.ParentKey is {} parentKey &&
                parents.TryGetValue(parentKey,out var listing) && !listing.UseItemTitle;
            bool seriesTile=segment.Kind=="program" && (seriesSports || category is not("sports" or "movies")) && !string.IsNullOrWhiteSpace(series);
            return new AdminGuideEntry(seriesTile?series!:title,item?.Path??segment.Path??"",kind,category,segment.Start,segment.Stop){EpisodeTitle=seriesTile?title:""};
        }).ToArray();
    }
    public static async Task<AdminGuideChannel[]> Load(Y2KableRuntimeConfig config,DateTimeOffset from,DateTimeOffset to,CancellationToken token)
    {
        using var http=new HttpClient{BaseAddress=new Uri(config.TunarrBaseUrl),Timeout=TimeSpan.FromSeconds(15)};
        var channels=await http.GetFromJsonAsync<JsonArray>("/api/channels",token)??throw new IOException("Channel list unavailable.");
        var branding=new ChannelBrandingStore();var filler=new CommercialLibraryStore().Load();var metadata=ReadMetadata(config);var result=new List<AdminGuideChannel>();
        foreach(var c in channels.OrderBy(c=>c?["number"]?.GetValue<int>()??0)) {
            token.ThrowIfCancellationRequested();var id=c?["id"]?.ToString()??"";var name=c?["number"]+" · "+c?["name"];
            try {
                var saved=branding.Load(id);
                if(saved?.Iptv is {} iptv){var entries=await InternetGuide.Get(iptv,from,to,token);result.Add(new(name,entries.Select(p=>new AdminGuideEntry(p.Title,"","IPTV","television",p.Start.ToUnixTimeMilliseconds(),p.Stop.ToUnixTimeMilliseconds())).ToArray()));continue;}
                if(saved?.Archive is {} archive){result.Add(new(name,Entries(archive.Timeline(id,from.ToUnixTimeMilliseconds(),to.ToUnixTimeMilliseconds()),archive.Programs,filler,metadata,archive.Videos.ToDictionary(v=>v.Id,v=>v.Category))));continue;}
                var channel=await http.GetFromJsonAsync<JsonObject>("/api/channels/"+id,token)??throw new IOException("Channel unavailable.");
                var programming=await http.GetFromJsonAsync<JsonObject>("/api/channels/"+id+"/programming",token)??throw new IOException("Schedule unavailable.");
                var lineup=programming["lineup"]?.AsArray()??throw new IOException("Schedule unavailable.");
                var clock=ClockScheduleStore.Load(config.ProgramCatalogRoot,id);
                var networks=clock?.LineupHash==ClockScheduleStore.Hash(lineup)?clock.Networks:null;
                var bumpers=(saved?.Scheduled.Select(n=>n.OpeningBumper?.TunarrId).OfType<string>()??[]).ToHashSet();
                // Preserve explicit program-intro annotations where present.
                foreach(var node in lineup)if(node?["_programIntro"]?.GetValue<bool>()==true||node?["_networkBumper"]?.GetValue<bool>()==true)if(node?["id"] is {} bumper)bumpers.Add(bumper.ToString());
                var timeline=PlaybackTimeline.Build(id,"",JsonSerializer.SerializeToElement(channel),JsonSerializer.SerializeToElement(programming),from.ToUnixTimeMilliseconds(),to.ToUnixTimeMilliseconds(),filler.Items.Select(i=>i.TunarrId).OfType<string>().ToHashSet(),bumpers,networks);
                result.Add(new(name,Entries(timeline,programming["programs"]!.AsObject(),filler,metadata)));
            } catch(Exception ex) when(ex is IOException or HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException) {
                token.ThrowIfCancellationRequested();result.Add(new(name,[],"Could not read schedule: "+ex.Message));
            }
        }
        return result.ToArray();
    }
}
