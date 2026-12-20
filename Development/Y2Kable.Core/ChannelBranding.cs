using System.Buffers.Binary;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace Y2Kable.Core;

public sealed record ScheduledChannelBug(string? Asset, int Blocks)
{
    public string Name { get; init; } = "";
    public UpNextOptions UpNext { get; init; } = new();
    public string? Id { get; init; }
    public NetworkBumper? OpeningBumper { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideDuringKidMode { get; init; }
    public string Key => Id ?? $"{Blocks}:{Asset}";
}
public sealed record ChannelBranding(string Revision, string TimeZoneId, string? DefaultAsset,
    ScheduledChannelBug[] Scheduled, double Width = 10, double HorizontalMargin = 1,
    double VerticalMargin = 1, string Position = "bottom-right", double Opacity = 100,
    bool HideDuringCommercials = true, CommercialTimeline? Commercials = null)
{
    public NetworkTimeline? Networks { get; init; }
    public MusicBroadcast? Music { get; init; }
    public IptvChannel? Iptv { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RetainedPackage { get; init; }
    public ArchiveVideo[] LibraryOnly {get;init;}=[];
    public ArchiveChannel? Archive {get;init;}
    public WeatherChannel? Weather { get; init; }
    public UpNextOptions UpNext { get; init; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    public string NetworkScheduleSignature => JsonSerializer.Serialize(Scheduled.Select(n=>new{n.Asset,n.Blocks,n.Id,n.Name,n.OpeningBumper}));
    public static readonly string[] BlockLabels = ["Morning · 5–10 a.m.", "Day · 10 a.m.–4 p.m.",
        "Evening · 4–9 p.m.", "Night · 9 p.m.–12 a.m.", "Late night · 12–5 a.m."];
    public static int BlockAt(int hour) => hour switch { < 5 => 16, < 10 => 1, < 16 => 2, < 21 => 4, _ => 8 };
    // Only send the timing and identities needed by a viewer. Keep the full set
    // of blocks so old timelines with shared artwork resolve the same way.
    public ChannelBranding? KidBlockSchedule(string? channel=null,string? catalog=null)
    {
        if(!Scheduled.Any(n=>n.HideDuringKidMode))return null;
        var timeline=Networks;
        if(Archive is {} a)
            timeline=new NetworkTimeline(a.Origin,a.Lineup.Sum(ClockScheduleStore.Duration),a.Networks??[]);
        else if(channel!=null && catalog!=null && ClockScheduleStore.Load(catalog,channel) is {Networks:{Length:>0} spans} clock)
            timeline=new NetworkTimeline(clock.StartTime,spans[^1].EndMs,spans);
        return new ChannelBranding("",TimeZoneId,null,Scheduled.Select(n=>new ScheduledChannelBug(n.Asset,n.Blocks)
            {Id=n.Id,HideDuringKidMode=n.HideDuringKidMode}).ToArray()){Networks=timeline};
    }
    public bool HiddenForKidsAt(DateTimeOffset at) => Scheduled.Any(n=>n.HideDuringKidMode) && NetworkAt(at)?.HideDuringKidMode==true;
    public ScheduledChannelBug? NetworkAt(DateTimeOffset playbackTime)
    {
        var span=Networks?.At(playbackTime);
        if(span is not null)
        {
            if(span.NetworkKey is not null) return Scheduled.FirstOrDefault(n=>n.Key==span.NetworkKey);
            if(span.Asset is null) return null;
            // Older schedules stored the image identity only. Resolve using the saved
            // transition time, not the wall-clock daypart during an overrun.
            var offset=((playbackTime.ToUnixTimeMilliseconds()-Networks!.ChannelStartMs)%Networks.DurationMs+Networks.DurationMs)%Networks.DurationMs;
            var begin=playbackTime.AddMilliseconds(span.StartMs-offset);
            var block=BlockAt(TimeZoneInfo.ConvertTime(begin,TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId)).Hour);
            return Scheduled.FirstOrDefault(n=>n.Asset==span.Asset&&(n.Blocks&block)!=0)
                ?? Scheduled.FirstOrDefault(n=>n.Asset==span.Asset);
        }
        var current=BlockAt(TimeZoneInfo.ConvertTime(playbackTime,TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId)).Hour);
        return Scheduled.FirstOrDefault(n=>(n.Blocks&current)!=0);
    }
    public UpNextOptions BannerAt(DateTimeOffset time) => NetworkAt(time)?.UpNext ?? UpNext;
    public string? AssetAt(DateTimeOffset playbackTime, bool isCommercial = false)
    {
        var network = Networks?.At(playbackTime);
        if (network?.Bumper == true) return null;
        if (isCommercial || Commercials?.Contains(playbackTime)==true) return null;
        if (network is not null) return network.Asset ?? DefaultAsset;
        var block = BlockAt(TimeZoneInfo.ConvertTime(playbackTime, TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId)).Hour);
        return Scheduled.FirstOrDefault(s => (s.Blocks & block) != 0)?.Asset ?? DefaultAsset;
    }
    public IEnumerable<string> Assets => Scheduled.Select(s => s.Asset).Prepend(DefaultAsset).Append(Music?.Appearance.Logo).OfType<string>().Distinct();
    public void Validate()
    {
        _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        foreach(var video in LibraryOnly)video.Validate();
        UpNext.Validate(); Music?.Validate(); Iptv?.Validate(); Weather?.Validate(); Archive?.Validate();
        if(new[]{Music is not null,Iptv is not null,Weather is not null,Archive is not null}.Count(x=>x)>1)throw new ArgumentException("Choose one channel source.");
        if (Scheduled is null || Scheduled.Length > 5) throw new ArgumentException("Use at most five network blocks.");
        if (Scheduled.Select(n=>n.Key).Distinct().Count()!=Scheduled.Length) throw new ArgumentException("Each network block must have its own identity.");
        int used = 0;
        foreach (var entry in Scheduled)
        {
            if (entry.Blocks <= 0 || (entry.Blocks & ~31) != 0) throw new ArgumentException("Select at least one time block for each network.");
            if ((used & entry.Blocks) != 0) throw new ArgumentException("A time block can use only one network. Remove the overlapping selection.");
            if (entry.Name.Length > 120 || entry.Name.Any(char.IsControl)) throw new ArgumentException("Use a network name of at most 120 characters.");
            entry.OpeningBumper?.Validate(); entry.UpNext.Validate();
            used |= entry.Blocks;
        }
        if (Assets.Any(a => !ChannelBugAssets.IsId(a))) throw new ArgumentException("Choose a PNG image for each bug.");
        if (!double.IsFinite(Width) || Width <= 0 || Width > 100 || !double.IsFinite(Opacity) || Opacity < 0 || Opacity > 100 ||
            !double.IsFinite(HorizontalMargin) || HorizontalMargin < 0 || HorizontalMargin > 40 ||
            !double.IsFinite(VerticalMargin) || VerticalMargin < 0 || VerticalMargin > 40 ||
            Position is not ("bottom-right" or "bottom-left" or "top-right" or "top-left")) throw new ArgumentException("Invalid bug size or position.");
    }
}

public sealed class ChannelBugAssets(string root)
{
    public string Root => root;
    public static bool IsId(string id) => id.Length == 68 && id.EndsWith(".png", StringComparison.Ordinal) && id[..64].All(Uri.IsHexDigit);
    public string PathFor(string id) => IsId(id) ? Path.Combine(root, id) : throw new ArgumentException("Invalid bug image identity.");
    public string Import(byte[] bytes)
    {
        if (bytes.Length < 24 || bytes.Length > 8 * 1024 * 1024 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}))
            throw new ArgumentException("Choose a PNG image smaller than 8 MB.");
        var w = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)); var h = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        if (w < 1 || h < 1 || w > 8192 || h > 8192) throw new ArgumentException("The bug image must be between 1 and 8192 pixels on each side.");
        var id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + ".png";
        Directory.CreateDirectory(root);
        var target = PathFor(id);
        if (!File.Exists(target))
        {
            var tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(tmp, bytes); File.Move(tmp, target, true); }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        return id;
    }
}

public sealed class ChannelBrandingStore
{
    public string Root { get; }
    public ChannelBugAssets Images { get; }
    public NetworkBumperAssets Bumpers { get; }
    public ChannelBrandingStore(string? root = null)
    {
        Root = root ?? Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!, "Channel Branding");
        Images = new(Path.Combine(Root, "Images"));
        Bumpers = new(Path.Combine(Root, "Bumpers"));
    }
    public string PathFor(string channel) => Path.Combine(Root, Guid.Parse(channel).ToString("D") + ".json");
    public ChannelBranding? Load(string channel)
    {
        var path = PathFor(channel);
        if (!File.Exists(path)) return null;
        var result = JsonSerializer.Deserialize<ChannelBranding>(File.ReadAllText(path)) ?? throw new IOException("Channel bug settings are unreadable.");
        result.Validate(); return result;
    }
    public ChannelBranding Save(string channel, ChannelBranding value, string? expectedRevision)
    {
        value.Validate(); Directory.CreateDirectory(Root);
        using var gate = new FileStream(Path.Combine(Root, "settings.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Load(channel)?.Revision != expectedRevision) throw new IOException("Channel bug settings changed elsewhere. Reopen this channel before saving.");
        if (value.Assets.Any(a => !File.Exists(Images.PathFor(a)))) throw new IOException("A selected bug image is missing. Choose it again.");
        var result = value with { Revision = Guid.NewGuid().ToString("N") };
        var path = PathFor(channel); var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(path)) File.Replace(tmp, path, path + ".bak"); else File.Move(tmp, path);
        return result;
    }
}

// Shared by players. The server publishes immutable image identities; clients never receive a server filesystem path.
public sealed class ChannelBrandingClient(HttpClient http, string serverUrl, string? cacheRoot = null)
{
    public ChannelBugAssets Images { get; } = new(cacheRoot ?? Path.Combine(BetaPaths.LocalData(), "Y2Kable", "Channel Bug Cache"));
    public async Task<ChannelBranding?> LoadAsync(string channel, CancellationToken token = default)
    {
        using var response = await http.GetAsync(serverUrl.TrimEnd('/') + "/api/v1/channels/" + Guid.Parse(channel).ToString("D") + "/branding", token).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var value = await response.Content.ReadFromJsonAsync<ChannelBranding>(cancellationToken: token).ConfigureAwait(false);
        if (value is null) return null;
        value.Validate();
        foreach (var id in value.Assets)
        {
            if (File.Exists(Images.PathFor(id))) continue;
            var bytes = await http.GetByteArrayAsync(serverUrl.TrimEnd('/') + "/api/v1/branding/images/" + id, token).ConfigureAwait(false);
            if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + ".png" != id) throw new IOException("The channel bug download was incomplete.");
            Images.Import(bytes);
        }
        return value;
    }
}
