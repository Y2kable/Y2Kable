using System.Text.Json;

namespace Y2Kable.Core;

public sealed record ContinuityRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string? Program { get; set; }
    public string? Channel { get; set; }
    public int Blocks { get; set; }
    public bool InOrder { get; set; } = true;
    public int Specificity => (Program is null ? 0 : 4) + (Channel is null ? 0 : 2) + (Blocks == 0 ? 0 : 1);
    public bool Matches(string program, string channel, int block) => (Program is null || Program.Equals(program, StringComparison.OrdinalIgnoreCase)) && (Channel is null || Channel == channel) && (Blocks == 0 || (Blocks & block) != 0);
}
public sealed record ScheduleEventRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "New event";
    public bool Automatic { get; set; }
    public string Channel { get; set; } = "";
    public string[] Programs { get; set; } = [];
    public string Type { get; set; } = "mini";
    public DateTime Start { get; set; } = DateTime.Today.AddDays(1).AddHours(21);
    public DateTime Expires { get; set; } = DateTime.Today.AddDays(2);
    public double Hours { get; set; } = 3;
    public bool InOrder { get; set; }
    public int ChancePercent { get; set; } = 15;
    public int Blocks { get; set; }
    public string? MovieItemId { get; set; }
    // Flexible requests are resolved once, before any schedule is written.
    public bool Flexible { get; set; }
    public DateTime? RequestedDate { get; set; }
    public TimeSpan? RequestedTime { get; set; }
    public int Days { get; set; }
    public string[] EpisodeItemIds { get; set; } = [];
    public bool AutomaticOrder { get; set; }
    public bool Resolved { get; set; }
    public string[] ResolvedItemIds { get; set; } = [];
    public double[] ResolvedDurations { get; set; } = [];
}

public sealed record AutomaticChannelPreference
{
    public string Channel { get; set; } = "";
    public bool Disabled { get; set; }
    public string? Frequency { get; set; }
    public int Blocks { get; set; }
    public int Days { get; set; }
}
public sealed record AutomaticEventSettings
{
    public bool Enabled { get; set; }
    public string Frequency { get; set; } = "rare";
    public string[] Channels { get; set; } = [];
    public string[] Types { get; set; } = [];
    public int Blocks { get; set; }
    public int Days { get; set; }
    public List<AutomaticChannelPreference> ChannelPreferences { get; set; } = [];
    public Dictionary<string,int> ShowPreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? EpisodeOrder { get; set; }
    public Dictionary<string,string> ShowOrders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool FollowShowEpisodeOrder { get; set; }
    public string ScheduleSeed { get; set; } = "shared-events-v1";
    public int BudgetVersion { get; set; }
    public bool AllowsChannel(string channel) => Enabled && (Channels.Length == 0 || Channels.Contains(channel)) && !ChannelPreferences.Any(c => c.Channel == channel && c.Disabled);
    public AutomaticEventSettings Reset() => new() { Enabled = Enabled, Frequency = Frequency };
    public static string? NormalizeFrequency(string? value)=>value switch{"occasionally"=>"rare","often"=>"normal",_=>value};
    public static bool ValidFrequency(string? value) => NormalizeFrequency(value) is null or "seldom" or "rare" or "normal" or "frequent" or "very-frequent";
    public int EventsPerWeek => NormalizeFrequency(Frequency) switch { "seldom"=>1,"rare"=>2,"normal"=>4,"frequent"=>6,"very-frequent"=>8,_=>2 };
    public double ChannelWeight(string channel)=>NormalizeFrequency(ChannelPreferences.FirstOrDefault(c=>c.Channel==channel)?.Frequency) switch {"seldom"=>1,"rare"=>2,"frequent"=>6,"very-frequent"=>8,_=>4};
    public void Validate()
    {
        if (!ValidFrequency(Frequency) || !DaypartPolicy.Valid(Blocks) || Days is < 0 or > 127 || Channels.Any(c => !Guid.TryParse(c,out _)) ||
            Types.Any(t => t is not ("mini" or "heavy" or "build-to-movie"))) throw new InvalidDataException("Choose valid automatic-event preferences.");
        if (ChannelPreferences.GroupBy(c=>c.Channel).Any(g=>g.Count()>1) || ChannelPreferences.Any(c=>!Guid.TryParse(c.Channel,out _) || !ValidFrequency(c.Frequency) || !DaypartPolicy.Valid(c.Blocks) || c.Days is < 0 or > 127))
            throw new InvalidDataException("Choose valid per-channel event preferences.");
        if (ShowPreferences.Any(p=>string.IsNullOrWhiteSpace(p.Key) || p.Value is not (0 or 10 or 25 or 50 or 75 or 100))) throw new InvalidDataException("Choose a supported event show preference.");
        if(EpisodeOrder is not (null or "random" or "in-order") || ShowOrders.Any(p=>string.IsNullOrWhiteSpace(p.Key) || p.Value is not ("random" or "in-order")))throw new InvalidDataException("Choose Automatic, Random or In order for episodes.");
    }
}
public sealed record RemovedScheduleEvent(string Id,string Channel,long Start,long End);
public sealed record SchedulerPlaybook(long Revision = 0)
{
    public List<DailyScheduleRule> DailyRules { get; init; } = [];
    public bool EventsOverrideDaily { get; set; } = true;
    public List<DailyChannelPreference> DailyChannels { get; init; } = [];
    public AutomaticEventSettings AutomaticEvents { get; set; } = new();
    public bool DefaultContinuity { get; set; }
    public List<ContinuityRule> Continuity { get; init; } = [];
    public List<ScheduleEventRule> Events { get; init; } = [];
    public List<RemovedScheduleEvent> RemovedEvents { get; init; } = [];
    public bool IsEventRemoved(string channel,string id,long start)=>RemovedEvents.Any(e=>e.Channel==channel && e.Id==id && e.Start==start);
    public bool BlocksAutomaticEvent(string channel,long start,long end)=>RemovedEvents.Any(e=>e.Channel==channel && start<e.End && end>e.Start);
    public ContinuityRule? Resolve(string program, string channel, int block) => Continuity.Where(r => r.Matches(program, channel, block)).OrderByDescending(r => r.Specificity).FirstOrDefault();
    public void Validate()
    {
        DailySchedules.Validate(this);
        AutomaticEvents.Validate();
        if(RemovedEvents.Any(e=>string.IsNullOrWhiteSpace(e.Id)||!Guid.TryParse(e.Channel,out _)||e.End<=e.Start))throw new InvalidDataException("A removed event has an invalid channel or time range.");
        if(Events.Select(e=>e.Id).Distinct().Count()!=Events.Count)throw new InvalidDataException("Events must have unique identities.");
        foreach (var r in Continuity)
            if (!DaypartPolicy.Valid(r.Blocks)) throw new InvalidDataException("Choose valid continuity time blocks.");
        if (Continuity.GroupBy(r => $"{r.Program?.ToUpperInvariant()}|{r.Channel}|{r.Blocks}").Any(g => g.Count() > 1)) throw new InvalidDataException("Only one continuity rule can use the same show, channel and time blocks.");
        for(int i=0;i<Continuity.Count;i++)for(int j=i+1;j<Continuity.Count;j++)
        {
            var a=Continuity[i];var b=Continuity[j];
            if(string.Equals(a.Program,b.Program,StringComparison.OrdinalIgnoreCase) && a.Channel==b.Channel && a.Blocks!=0 && b.Blocks!=0 && (a.Blocks & b.Blocks)!=0)
                throw new InvalidDataException("Continuity rules for the same show/channel cannot overlap time blocks.");
        }
        foreach (var e in Events)
        {
            if (!Guid.TryParse(e.Channel, out _) || e.Programs.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("Choose a channel for this custom event.");
            if (!DaypartPolicy.Valid(e.Blocks) || e.Days is < 0 or > 127 || (e.RequestedTime is {} time && (time < TimeSpan.Zero || time >= TimeSpan.FromDays(1)))) throw new InvalidDataException("Choose valid event days and start times.");
            if (e.Type is not ("automatic" or "mini" or "heavy" or "movies" or "movie-night" or "episodes" or "build-to-movie") || !double.IsFinite(e.Hours) || e.Hours < 0 || e.Hours > 24) throw new InvalidDataException("Choose an event duration up to 24 hours, or leave it automatic.");
            if(e.Type=="episodes" && e.EpisodeItemIds.Length==0)throw new InvalidDataException("Select episodes for this event, or use Automatic.");
            if(e.EpisodeItemIds.Distinct().Count()!=e.EpisodeItemIds.Length || (e.EpisodeItemIds.Length>0 && e.MovieItemId is not null))throw new InvalidDataException("Choose an episode sequence or a movie, not both.");
            if(e.Flexible && !e.Resolved)continue;
            if(e.Hours<=0)throw new InvalidDataException("The resolved event must have a positive duration.");
            if(e.Resolved && (e.ResolvedItemIds.Length==0 || e.ResolvedItemIds.Length!=e.ResolvedDurations.Length || e.ResolvedDurations.Any(d=>!double.IsFinite(d)||d<=0) || Math.Abs(e.ResolvedDurations.Sum()-e.Hours*3600000) > 1)) throw new InvalidDataException("The saved event content does not match its duration.");
            if (e.Expires <= e.Start || e.Start.AddHours(e.Hours) > e.Expires || e.ChancePercent is < 1 or > 100 || !DaypartPolicy.Valid(e.Blocks)) throw new InvalidDataException("The event must finish before expiration; automatic chance must be 1–100%.");
            if (TimeZoneInfo.Local.IsInvalidTime(e.Start) || TimeZoneInfo.Local.IsAmbiguousTime(e.Start)) throw new InvalidDataException("This event starts at a missing or repeated daylight-saving time. Choose an unambiguous time.");
        }
        var custom = Events.Where(e => !e.Automatic && (!e.Flexible || e.Resolved)).OrderBy(e => e.Start).ToArray();
        for (int i = 0; i < custom.Length; i++) for (int j = i + 1; j < custom.Length; j++)
            if (custom[i].Channel == custom[j].Channel && custom[j].Start < custom[i].Start.AddHours(custom[i].Hours)) throw new InvalidDataException($"This overlaps with {custom[i].Name} ({custom[i].Start:g}–{custom[i].Start.AddHours(custom[i].Hours):t}) on the same channel. Choose another time or edit that event.");
    }
}
public sealed class SchedulerPlaybookStore
{
    private readonly string _path;
    public SchedulerPlaybookStore(string? path = null) => _path = path ?? Path.Combine(Y2KableRuntimeConfig.Load().LibraryRoot, "Scheduler", "playbook.json");
    public SchedulerPlaybook Load()
    {
        var book=File.Exists(_path) ? JsonSerializer.Deserialize<SchedulerPlaybook>(File.ReadAllText(_path)) ?? throw new IOException("The scheduler playbook is unreadable.") : new();
        var legacy=book.Events.Where(e=>e.Automatic).ToArray();
        if(legacy.Length>0)
        {
            book.AutomaticEvents=new()
            {
                Enabled=true,Channels=legacy.Select(e=>e.Channel).Distinct().ToArray(),
                Types=legacy.Select(e=>e.Type).Where(t=>t is "mini" or "heavy" or "build-to-movie").Distinct().ToArray(),
                ChannelPreferences=legacy.GroupBy(e=>e.Channel).Select(g=>new AutomaticChannelPreference{Channel=g.Key,Frequency=g.Max(e=>e.ChancePercent)>20?"often":g.Max(e=>e.ChancePercent)<10?"seldom":"occasionally",Blocks=g.Aggregate(0,(m,e)=>m|e.Blocks)}).ToList()
            };
            book.Events.RemoveAll(e=>e.Automatic);
        }
        book.AutomaticEvents.Frequency=AutomaticEventSettings.NormalizeFrequency(book.AutomaticEvents.Frequency)!;
        foreach(var preference in book.AutomaticEvents.ChannelPreferences)preference.Frequency=AutomaticEventSettings.NormalizeFrequency(preference.Frequency);
        return book;
    }
    public SchedulerPlaybook Save(SchedulerPlaybook draft, long expectedRevision)
    {
        draft.Validate(); Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var gate = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = Load(); if (current.Revision != expectedRevision) throw new IOException("Scheduler rules changed elsewhere. Reload before saving.");
        var saved = draft with { Revision = current.Revision + 1 };
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true })); if (File.Exists(_path)) File.Replace(temp, _path, _path + ".bak"); else File.Move(temp, _path); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return saved;
    }
}
