using System.Text.Json;
namespace Y2Kable.Core;

// Resolve the existing assignments; source identity remains in the commercial or
// bumper record, not in a separate remote-media database.
public static class RemoteFillerSources
{
    static readonly JsonSerializerOptions Json = new(){PropertyNameCaseInsensitive=true};
    public static Dictionary<string,string> ForChannel(string channel,ChannelBranding? branding,CommercialLibrary library,string programs)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        if(branding?.Music is not null || branding?.Weather is not null)return result;
        foreach(var item in CommercialSelections.ForChannel(library,channel,false))
            if(item.ArchiveSource is {} source && item.TunarrId is {} id)result[id]=source.Url;
        void Add(NetworkBumper? bumper){if(bumper?.ArchiveSource is {} source)result[bumper.TunarrId]=source.Url;}
        if(branding?.Archive?.LinkedBumpers is {} linked)foreach(var spot in linked.Values)Add(spot);
        foreach(var block in branding?.Scheduled??[])Add(block.OpeningBumper);
        foreach(var video in branding?.Archive?.Videos??[])foreach(var bumper in video.PreShowBumpers)Add(bumper.Video);
        foreach(var bumper in ProgramBumpers(programs).GetValueOrDefault(channel,[]))Add(bumper);
        return result;
    }
    static readonly object Gate=new();
    static readonly Dictionary<string,(DateTime At,Dictionary<string,NetworkBumper[]> Items)> Cached=new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string,NetworkBumper[]> ProgramBumpers(string programs)
    {
        lock(Gate){
            if(Cached.TryGetValue(programs,out var cached)&&DateTime.UtcNow-cached.At<TimeSpan.FromSeconds(5))return cached.Items;
            var result=new Dictionary<string,List<NetworkBumper>>();
            if(Directory.Exists(programs))foreach(var path in Directory.EnumerateFiles(programs,"*.json"))try{
                using var doc=JsonDocument.Parse(File.ReadAllText(path));var root=doc.RootElement;
                if(root.TryGetProperty("Enabled",out var enabled)&&enabled.ValueKind==JsonValueKind.False)continue;
                if(!root.TryGetProperty("Channels",out var assignments)||assignments.ValueKind!=JsonValueKind.Array)continue;
                foreach(var assignment in assignments.EnumerateArray())if(assignment.TryGetProperty("ChannelId",out var id)&&id.GetString() is {} channel&&assignment.TryGetProperty("PreShowBumpers",out var bumpers)){
                    if(!result.TryGetValue(channel,out var list))result[channel]=list=[];
                    list.AddRange((bumpers.Deserialize<ProgramBumper[]>(Json)??[]).Select(b=>b.Video).Where(b=>b.ArchiveSource is not null));
                }
            }catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine("Bumper metadata unavailable: "+ex.Message);}
            var items=result.ToDictionary(p=>p.Key,p=>p.Value.ToArray());Cached[programs]=(DateTime.UtcNow,items);return items;
        }
    }
    public static PlaybackTimeline Apply(PlaybackTimeline timeline,IReadOnlyDictionary<string,string> sources)
    {
        if(!timeline.Segments.Any(s=>sources.ContainsKey(s.Id)))return timeline;
        return timeline with{RequiresItemPlayback=true,Segments=timeline.Segments.Select(s=>s with{Path=sources.TryGetValue(s.Id,out var url)?url:s.Path is null?null:"/api/v1/archive/"+timeline.ChannelId+"/"+s.Id}).ToArray()};
    }
}
