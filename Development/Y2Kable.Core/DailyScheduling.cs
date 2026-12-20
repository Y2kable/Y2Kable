using System.Text.Json;

namespace Y2Kable.Core;

public sealed record DailyScheduleRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Channel { get; set; } = "";
    public string Program { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool Standalone { get; set; }
    public int Days { get; set; } = 127;
    public TimeSpan Time { get; set; } = TimeSpan.FromHours(21);
    public string Mode { get; set; } = "random";
    public string? EpisodeId { get; set; }
    public int Count { get; set; } = 1;
    public DateTime StartsOn { get; set; } = DateTime.Today;
    public DateTime? Until { get; set; }
    public string ProgressKey => Channel + "|" + Program.ToUpperInvariant() + "|" + Mode + "|" + EpisodeId;
    public bool On(DateTime date) => Enabled && date.Date >= StartsOn.Date && (Until is null || date.Date < Until.Value.Date) && (Days & (1 << (int)date.DayOfWeek)) != 0;
    public void Validate()
    {
        var archive=Uri.TryCreate(Program,UriKind.Absolute,out var uri)&&uri.Scheme=="archive"&&Guid.TryParse(uri.Host,out _)&&System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,"^/[0-9a-f]{64}$");
        if (!Guid.TryParse(Id, out _) || !Guid.TryParse(Channel, out _) || string.IsNullOrWhiteSpace(Program) || !(Path.IsPathFullyQualified(Program)||archive))
            throw new InvalidDataException("Choose a channel and a registered program for each daily rule.");
        if (Days is < 1 or > 127 || Time < TimeSpan.Zero || Time >= TimeSpan.FromDays(1) || Time.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new InvalidDataException("Choose at least one day and a start time in hours and minutes.");
        if (Mode is not ("exact" or "random" or "sequential") || Count is < 1 or > 3 || Mode == "exact" && Count != 1 ||
            Mode != "random" && string.IsNullOrWhiteSpace(EpisodeId)) throw new InvalidDataException("Choose an episode selection method, starting episode, and 1–3 episodes.");
        if (StartsOn != StartsOn.Date || Until is {} end && (end != end.Date || end <= StartsOn) || Standalone && (Mode != "sequential" || Until is not null))
            throw new InvalidDataException("Choose a valid start date. Standalone recurring rules repeat until disabled.");
    }
}
public sealed record DailyChannelPreference(string Channel, bool EventsTakePriority);
public sealed record DailyProgress(string Key, long Through, long Episodes);
public sealed record DailyOccurrence(string RuleId, long Start, long End, int Episodes, string[] ItemIds);
public sealed record DailyScheduleState
{
    public Dictionary<string, DailyProgress> Progress { get; init; } = [];
    public DailyOccurrence[] Occurrences { get; init; } = [];
    public string[] Notices { get; init; } = [];
}

public static class DailySchedules
{
    public static void Validate(SchedulerPlaybook book)
    {
        if (book.DailyRules.Select(r => r.Id).Distinct().Count() != book.DailyRules.Count) throw new InvalidDataException("Daily rules must have unique identities.");
        foreach (var rule in book.DailyRules) rule.Validate();
        if (book.DailyChannels.GroupBy(c => c.Channel).Any(g => g.Count() > 1) || book.DailyChannels.Any(c => !Guid.TryParse(c.Channel, out _)))
            throw new InvalidDataException("Each channel can have only one event-priority override.");
        var active = book.DailyRules.Where(r => r.Enabled).ToArray();
        for (int i = 0; i < active.Length; i++) for (int j = i + 1; j < active.Length; j++)
        {
            var a = active[i]; var b = active[j];
            if (a.Channel == b.Channel && (a.Days & b.Days) != 0 && a.Time == b.Time &&
                a.StartsOn < (b.Until ?? DateTime.MaxValue) && b.StartsOn < (a.Until ?? DateTime.MaxValue))
                throw new InvalidDataException("Two daily/recurring rules start at the same time on this channel. Choose another time or disable one.");
        }
    }
    public static bool EventsFirst(SchedulerPlaybook book, string channel) => book.DailyChannels.FirstOrDefault(c => c.Channel == channel)?.EventsTakePriority ?? book.EventsOverrideDaily;
    // Pasting within a channel shares each source rule's identity, so sequential
    // progression runs across copied weekdays rather than restarting on each day.
    public static void PasteDay(SchedulerPlaybook book, string channel, DailyScheduleRule[] copied, int days)
    {
        if (days is < 1 or > 127 || copied.Any(r => r.Channel != channel || r.Standalone)) throw new InvalidDataException("Copy and paste daily schedules within the same channel.");
        var sources = copied.Where(row => book.DailyRules.Any(current => current.Id == row.Id && JsonSerializer.Serialize(current with { Days = 0 }) == JsonSerializer.Serialize(row with { Days = 0 }))).Select(r => r.Id).ToHashSet();
        foreach (var rule in book.DailyRules.Where(r => r.Channel == channel && !r.Standalone && !sources.Contains(r.Id))) rule.Days &= ~days;
        book.DailyRules.RemoveAll(r => r.Days == 0);
        foreach (var row in copied)
        {
            var current = book.DailyRules.FirstOrDefault(r => r.Id == row.Id);
            // Restore the copied values on target days even if the source was edited
            // after copying; split off source-only days instead of silently editing them.
            if (current is not null && JsonSerializer.Serialize(current with { Days = 0 }) == JsonSerializer.Serialize(row with { Days = 0 })) current.Days |= days;
            else book.DailyRules.Add(row with { Id = Guid.NewGuid().ToString(), Days = days });
        }
    }
}
