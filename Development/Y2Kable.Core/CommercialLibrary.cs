using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Y2Kable.Core;

public sealed record CommercialRule(bool AllChannels, string[] Channels, int Blocks)
{
    public bool Allows(string channel, TimeSpan clock) => Blocks != 0 &&
        (AllChannels || Channels.Contains(channel, StringComparer.Ordinal)) && (Blocks & DaypartPolicy.At(clock)) != 0;
    public void Validate()
    {
        if (!DaypartPolicy.Valid(Blocks) || Blocks == 0 || (!AllChannels && Channels.Length == 0) ||
            Channels.Any(c => !Guid.TryParse(c, out _)) || (AllChannels && Channels.Length != 0))
            throw new ArgumentException("Choose channels and time blocks, or explicitly choose All for each.");
    }
}
public sealed record CommercialItem(string Id, string Path, string Title, long Size, long ModifiedTicks,
    double DurationMs, string VideoCodec, string AudioCodec, string Status, CommercialRule[] Rules, string? TunarrId = null)
{
    public ChannelImportOrigin? ImportOrigin { get; init; }
    public bool HasValidArchiveIdentity() => ArchiveSource is { } source && source.Url == Path &&
        (ImportOrigin is null ? Id == source.Id : Guid.TryParseExact(Id, "N", out _));
    public ArchiveMedia? ArchiveSource { get; init; }
    // The native media index uses a generated reassurance clip, not a media download.
    public string? RegistrationFile { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string RegistrationPath => ArchiveSource is null ? Path : RegistrationFile ?? throw new IOException("Archive filler has not been prepared for scheduling.");
    public string[] SeasonalTags { get; init; } = [];
    public Dictionary<string,string[]> ChannelSeasons {get;init;}=[];
    public bool SeasonAllows(DateTime start, SeasonalCalendar calendar) => calendar.Allows(SeasonalTags,start) && calendar.Allows(SeasonalTags,start.AddMilliseconds(Math.Max(0,DurationMs-.001)));
    public bool Ready => Status == "Ready" && DurationMs > 0 && double.IsFinite(DurationMs);
    public bool CopyCandidate => VideoCodec is "h264" or "hevc" && AudioCodec is "aac" or "ac3" or "eac3" or "mp3" or "mp2" or "none";
    public bool Eligible(string channel, TimeSpan clock, double remaining)
    {
        if (!Ready || string.IsNullOrEmpty(TunarrId) || DurationMs > remaining || Rules.Length == 0) return false;
        // Every instant of the ad must be permitted. Adjacent allowed blocks may be crossed.
        double left = DurationMs, time = clock.TotalMilliseconds;
        while (left > 0.001)
        {
            time %= 86400000;
            if (!Rules.Any(r => r.Allows(channel, TimeSpan.FromMilliseconds(time)))) return false;
            double end = new[] { 5d,10d,16d,21d,24d }.Select(h=>h*3600000).First(t=>t>time);
            double step = Math.Min(left,end-time); left -= step;time += step;
        }
        return true;
    }
}
public sealed record CommercialLibrary(string Revision, string[] Folders, CommercialItem[] Items)
{
    public ChannelCommercials General { get; init; } = new(CommercialSelections.GeneralId,new("manual"),[]);
    public string? MidrollFillerId { get; init; }
    public CommercialPlaylist[] Playlists { get; init; } = [];
    public ChannelCommercials[] Channels { get; init; } = [];
    public string[] PendingChannels { get; init; } = [];
}
public sealed class CommercialLibraryStore(string? root = null)
{
    public string Root { get; } = root ?? Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!, "Commercials");
    public string FilePath => Path.Combine(Root,"commercials.json");
    public CommercialLibrary Load() => File.Exists(FilePath)
        ? JsonSerializer.Deserialize<CommercialLibrary>(File.ReadAllText(FilePath)) ?? throw new IOException("Commercial library could not be read.")
        : new("",[],[]);
    public static string IdFor(string path) => ArchiveMedia.TryFrom(path,out var remote) ? remote!.Id : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).ToLowerInvariant();
    public CommercialLibrary Save(CommercialLibrary value, string expected)
    {
        if(value.Items.Select(i=>i.Id).Distinct().Count()!=value.Items.Length)throw new ArgumentException("Duplicate commercial file.");
        foreach(var item in value.Items)
        {
            if(item.ArchiveSource is null)
            {
                if(item.Id!=IdFor(item.Path))throw new ArgumentException("Invalid commercial identity.");
                if(item.ImportOrigin is {} origin)
                {
                    var folder=Path.GetFullPath(Path.Combine(Root,"Shared Channel Filler",origin.ChannelId.ToString("D")))+Path.DirectorySeparatorChar;
                    if(origin.ChannelId==Guid.Empty || !Path.GetFullPath(item.Path).StartsWith(folder,StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Invalid imported commercial location.");
                }
            }
            if(item.ArchiveSource is {} remote){remote.Validate();if(!item.HasValidArchiveIdentity())throw new ArgumentException("Invalid Archive filler reference.");}
            if(item.SeasonalTags is null || item.SeasonalTags.Any(t=>!SeasonalCalendar.IsTag(t) || (t[9..]!="all"&&!Guid.TryParse(t[9..],out _))))throw new ArgumentException("Invalid filler season.");
            if(item.ChannelSeasons.Any(p=>!Guid.TryParse(p.Key,out _)||p.Value is null||p.Value.Any(t=>!SeasonalCalendar.IsTag(t)||(t[9..]!="all"&&!Guid.TryParse(t[9..],out _)))))throw new ArgumentException("Invalid channel filler season.");
            foreach(var rule in item.Rules)rule.Validate();
        }
        Directory.CreateDirectory(Root);
        using var gate=new FileStream(Path.Combine(Root,"settings.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var before=Load();
        if(before.Revision!=expected)throw new IOException("Commercials changed in another window. Reload before saving.");
        CommercialSelections.Validate(value);
        var saved=value with{Revision=Guid.NewGuid().ToString("N"),PendingChannels=value.PendingChannels.Union(CommercialSelections.Affected(before,value)).ToArray()};var temp=FilePath+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(saved,new JsonSerializerOptions{WriteIndented=true}));
        if(File.Exists(FilePath))File.Replace(temp,FilePath,FilePath+".bak");else File.Move(temp,FilePath);
        return saved;
    }
}

// Per-build least-used draw: eligible ads rotate without channel/day quotas or frequency percentages.
public sealed class CommercialBreakPicker(CommercialItem[] items, string channel, Random random)
{
    private readonly Dictionary<string,int> uses=[];
    private string? last;
    private SeasonalCalendar? calendar;
    public SeasonalCalendar Calendar { get => calendar ??= new SeasonalCalendarStore().Load(); init => calendar=value; }
    public bool Midroll { get; init; }
    public int GeneralExcludedBlocks { get; init; }
    public int AiringNetworkBlocks { get; set; }
    public bool? BetweenShows { get; init; }
    public bool UseBetween=>BetweenShows??!Midroll;
    public bool UseDetectedBreaks { get; init; }
    public Func<string,double[]>? DetectedBreakPositions { get; set; }
    public TimedCommercialBreaks Timed { get; init; } = new();
    public int CommercialsPerBreak { get; init; } = 1;
    // Recheck eligibility at each ad's actual start, and reserve cumulative time
    // when the planner needs to protect a paired file or a fixed event.
    public CommercialItem[] PickBreak(TimeSpan clock,double remaining,Func<double,bool>? acceptDuration=null)
        => PickBreakCore(clock,null,remaining,acceptDuration);
    public CommercialItem[] PickBreak(DateTime start,double remaining,Func<double,bool>? acceptDuration=null)
        => PickBreakCore(start.TimeOfDay,start,remaining,acceptDuration);
    private CommercialItem[] PickBreakCore(TimeSpan clock,DateTime? start,double remaining,Func<double,bool>? acceptDuration)
    {
        var result=new List<CommercialItem>();var seen=new HashSet<string>();double duration=0;
        for(var i=0;i<Math.Clamp(CommercialsPerBreak,1,CommercialSelections.MaxCommercialsPerBreak);i++)
        {
            var at=TimeSpan.FromMilliseconds((clock.TotalMilliseconds+duration)%86400000);
            bool Fits(CommercialItem item)=>acceptDuration?.Invoke(duration+item.DurationMs)??true;
            var selected=PickCore(at,start?.AddMilliseconds(duration),remaining-duration,item=>!seen.Contains(item.Id)&&Fits(item))
                ?? PickCore(at,start?.AddMilliseconds(duration),remaining-duration,Fits);
            if(selected is null)break;
            result.Add(selected);seen.Add(selected.Id);duration+=selected.DurationMs;
        }
        return result.ToArray();
    }
    // Native Tunarr grouping identity for guide merging and playback history.
    public string? NativeGroupId { get; init; }
    public string GroupId => NativeGroupId ?? channel;
    public IReadOnlySet<string>? KnownCommercialIds { get; init; }
    public bool IsCommercial(string? programId) => programId is not null &&
        (KnownCommercialIds?.Contains(programId)==true || items.Any(i=>i.TunarrId==programId));
    public CommercialItem? Pick(TimeSpan clock, double remaining) => Pick(clock,remaining,null);
    public CommercialItem? Pick(TimeSpan clock, double remaining, Func<CommercialItem,bool>? accept)
        => PickCore(clock,null,remaining,accept);
    private CommercialItem? PickCore(TimeSpan clock,DateTime? start,double remaining,Func<CommercialItem,bool>? accept)
    {
        // Branding stays with a whole turn. If that turn runs past a protected
        // daypart, require eligibility in the outgoing block as well as the actual break.
        var block=DaypartPolicy.At(clock);
        var held=0;
        if((AiringNetworkBlocks & GeneralExcludedBlocks & DaypartPolicy.All)!=0 && (AiringNetworkBlocks & block)==0)
        {
            var previous=block;
            do { previous=previous==DaypartPolicy.Morning ? DaypartPolicy.LateNight : previous>>1; }
            while((AiringNetworkBlocks & previous)==0);
            held=GeneralExcludedBlocks & previous;
        }
        var eligible=items.Where(i=>i.Eligible(channel,clock,remaining) &&
            (held==0 || i.Rules.Any(r=>(r.Blocks&held)!=0 && (r.AllChannels||r.Channels.Contains(channel)))) &&
            (start is {} date ? i.SeasonAllows(date,Calendar) : i.SeasonalTags.Length==0 || i.SeasonalTags.Contains("seasonal:all")) && (accept?.Invoke(i)??true)).ToArray();
        if(eligible.Length==0)return null;
        var alternatives=eligible.Where(i=>i.Id!=last).ToArray();
        if(alternatives.Length>0)eligible=alternatives;
        var minimum=eligible.Min(i=>uses.GetValueOrDefault(i.Id));
        var pool=eligible.Where(i=>uses.GetValueOrDefault(i.Id)==minimum).ToArray();
        var selected=pool[random.Next(pool.Length)];last=selected.Id;uses[selected.Id]=minimum+1;return selected;
    }
}
