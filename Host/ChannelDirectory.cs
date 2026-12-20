using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Y2Kable;

public sealed record ChannelDirectoryEntry(string Number, string Name, string Id, bool Hidden, bool HideDuringKidMode)
{
    public Y2Kable.Core.ChannelBranding? KidBlocks {get;init;}
    public bool VisibleAt(bool kids,DateTimeOffset now) => !Hidden && (!kids || !HideDuringKidMode && KidBlocks?.HiddenForKidsAt(now)!=true);
    public bool Available { get; init; } = true;
}
public static class ChannelDirectory
{
    public static HashSet<string> RemoteFillerChannels {get;private set;}=[];
    public static HashSet<string> ArchiveChannels {get;private set;}=[];
    public static HashSet<string> WeatherChannels {get;private set;}=[];
    public static HashSet<string> IptvChannels {get;private set;}=[];
    public static HashSet<string> MusicChannels {get;private set;}=[];
    public static string PolicyRoot => Path.Combine(BetaPaths.LocalData(), "Y2Kable", "AdminTools", "channels");
    public static ChannelDirectoryEntry[] Parse(JsonArray data, string policyRoot)
    {
        var fillerLibrary=new Y2Kable.Core.CommercialLibraryStore().Load();var catalog=Y2Kable.Core.Y2KableRuntimeConfig.Load().ProgramCatalogRoot;
        var store=new Y2Kable.Core.ChannelBrandingStore();
        var remoteFiller=new HashSet<string>();
        var blocks=new Dictionary<string,Y2Kable.Core.ChannelBranding?>();
        var archive=new HashSet<string>();
        var weather=new HashSet<string>();
        var iptv=new HashSet<string>();
        var music=new HashSet<string>();
        foreach(var row in data.OfType<JsonObject>())
        {
            var id=row["id"]!.GetValue<string>();
            var branding=store.Load(id);
            blocks[id]=branding?.KidBlockSchedule(id,catalog);
            if(Y2Kable.Core.RemoteFillerSources.ForChannel(id,branding,fillerLibrary,catalog).Count>0)remoteFiller.Add(id);
            if(branding?.Archive!=null)archive.Add(id);
            if(branding?.Weather!=null)weather.Add(id);
            if(branding?.Iptv!=null)iptv.Add(id);
            if(branding?.Music!=null)music.Add(id);
        }
        RemoteFillerChannels=remoteFiller;
        ArchiveChannels=archive;
        WeatherChannels=weather;
        IptvChannels=iptv;
        MusicChannels=music;
        return data.OfType<JsonObject>().OrderBy(n => n["number"]!.GetValue<int>()).Select(n =>
        {
            var id = n["id"]!.GetValue<string>();
            if (!Guid.TryParse(id, out var parsed)) throw new InvalidDataException("Invalid channel ID.");
            var file = Path.Combine(policyRoot, parsed.ToString("D") + ".json");
            var kids = File.Exists(file) && (JsonNode.Parse(File.ReadAllText(file))?["hideDuringKidMode"]?.GetValue<bool>() ?? false);
            return new ChannelDirectoryEntry(n["number"]!.ToString(), n["name"]!.GetValue<string>(), id, n["stealth"]?.GetValue<bool>() ?? false, kids) { KidBlocks = blocks[id], Available = ArchiveChannels.Contains(id) || WeatherChannels.Contains(id) || IptvChannels.Contains(id) || MusicChannels.Contains(id) || n["programCount"]?.GetValue<int>() != 0 };
        }).ToArray();
    }
    public static DateTimeOffset PolicyTime => DateTimeOffset.UtcNow;
    public static ChannelDirectoryEntry[] Visible(IEnumerable<ChannelDirectoryEntry> channels, bool kidMode)
    {
        var now=PolicyTime;
        return channels.Where(c=>c.VisibleAt(kidMode,now)).ToArray();
    }
}
