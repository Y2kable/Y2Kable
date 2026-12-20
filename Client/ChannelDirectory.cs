using System.Text.Json;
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
    public static string PolicyRoot => Path.Combine(PortableDataPaths.LocalData(), "Y2Kable", "AdminTools", "channels");
    public static ChannelDirectoryEntry[] Parse(JsonArray data, string policyRoot)
    {
        RemoteFillerChannels=data.OfType<JsonObject>().Where(n=>n["remoteFiller"]?.GetValue<bool>()==true).Select(n=>n["id"]!.ToString()).ToHashSet();
        ArchiveChannels=data.OfType<JsonObject>().Where(n=>n["archive"]?.GetValue<bool>()==true).Select(n=>n["id"]!.ToString()).ToHashSet();
        WeatherChannels=data.OfType<JsonObject>().Where(n=>n["weather"]?.GetValue<bool>()==true).Select(n=>n["id"]!.ToString()).ToHashSet();
        IptvChannels=data.OfType<JsonObject>().Where(n=>n["iptv"]?.GetValue<bool>()==true).Select(n=>n["id"]!.ToString()).ToHashSet();
        MusicChannels=data.OfType<JsonObject>().Where(n=>n["music"]?.GetValue<bool>()==true).Select(n=>n["id"]!.ToString()).ToHashSet();
        return data.OfType<JsonObject>().OrderBy(n => n["number"]!.GetValue<int>()).Select(n =>
        {
            var id = n["id"]!.GetValue<string>();
            if (!Guid.TryParse(id, out var parsed)) throw new InvalidDataException("Invalid channel ID.");
            var file = Path.Combine(policyRoot, parsed.ToString("D") + ".json");
            var kids = n["hideDuringKidMode"]?.GetValue<bool>() ?? false;
            return new ChannelDirectoryEntry(n["number"]!.ToString(), n["name"]!.GetValue<string>(), id, n["stealth"]?.GetValue<bool>() ?? false, kids) { KidBlocks = n["kidBlocks"]?.Deserialize<Y2Kable.Core.ChannelBranding>(JsonSerializerOptions.Web), Available = ArchiveChannels.Contains(id) || WeatherChannels.Contains(id) || IptvChannels.Contains(id) || n["programCount"]?.GetValue<int>() != 0 };
        }).ToArray();
    }
    public static DateTimeOffset PolicyTime => ClientRuntime.Policy is {} p ? p.ServerTime+(DateTimeOffset.UtcNow-ClientRuntime.LastPolicyAt) : DateTimeOffset.UtcNow;
    public static ChannelDirectoryEntry[] Visible(IEnumerable<ChannelDirectoryEntry> channels, bool kidMode)
    {
        var now=PolicyTime;
        return channels.Where(c=>c.VisibleAt(kidMode,now)).ToArray();
    }
}
