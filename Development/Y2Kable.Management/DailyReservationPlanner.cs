using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal sealed record DailyPlan(EventReservation[] Reservations, EventReservation[] Events, DailyScheduleState State);
internal static class DailyReservationPlanner
{
    internal static DailyPlan Build(SchedulerPlaybook book, string channel, DateTimeOffset origin, double horizon,
        double protectedUntil, IReadOnlyList<EventMedia> media, EventReservation[] events, DailyScheduleState? previous,
        CommercialBreakPicker? commercials = null, SeasonalCalendar? seasons = null, ChannelBranding? branding = null)
    {
        DailySchedules.Validate(book);
        var bumpers = new ProgramBumperPlanner(branding, Random.Shared);
        seasons ??= new SeasonalCalendarStore().Load();
        var rules = book.DailyRules.Where(r => r.Channel == channel).ToArray();
        var boundary = origin.ToUnixTimeMilliseconds() + (long)protectedUntil;
        var progress = new Dictionary<string, DailyProgress>();
        foreach (var rule in rules)
        {
            var old = previous?.Progress.GetValueOrDefault(rule.Id);
            var count = old?.Key == rule.ProgressKey ? old.Episodes : 0;
            var through = old?.Key == rule.ProgressKey ? old.Through : long.MinValue;
            if (rule.Mode == "sequential" && old?.Key == rule.ProgressKey)
                count += (previous?.Occurrences ?? []).Where(o => o.RuleId == rule.Id && o.End > through && o.End <= boundary).Sum(o => (long)o.Episodes);
            progress[rule.Id] = new(rule.ProgressKey, Math.Max(through, boundary), count);
        }
        // The progress checkpoint only covers committed appearances already behind
        // the preserved broadcast boundary. Planning future weeks never spends episodes.
        var next = progress.ToDictionary(p => p.Key, p => p.Value.Episodes);
        var occurrences = (previous?.Occurrences ?? []).Where(o => o.Start < boundary && o.End > origin.ToUnixTimeMilliseconds() && rules.Any(r => r.Id == o.RuleId)).ToList();
        var appointments = new List<(DailyScheduleRule Rule, DateTime Local, double At)>();
        var notices = new List<string>();
        foreach (var rule in rules.Where(r => r.Enabled))
            for (var date = origin.LocalDateTime.Date; date <= origin.AddMilliseconds(horizon).LocalDateTime.Date; date = date.AddDays(1))
            {
                if (!rule.On(date)) continue;
                var local = DateTime.SpecifyKind(date + rule.Time, DateTimeKind.Unspecified);
                if (TimeZoneInfo.Local.IsInvalidTime(local)) { notices.Add($"{local:ddd MMM d HH:mm}: skipped the missing daylight-saving time."); continue; }
                // A repeated wall-clock time airs once, at its first occurrence.
                var offset = TimeZoneInfo.Local.IsAmbiguousTime(local) ? TimeZoneInfo.Local.GetAmbiguousTimeOffsets(local).Max() : TimeZoneInfo.Local.GetUtcOffset(local);
                var at = (new DateTimeOffset(local, offset) - origin).TotalMilliseconds;
                if (at >= protectedUntil && at < horizon) appointments.Add((rule, local, at));
            }
        appointments = appointments.OrderBy(a => a.At).ThenBy(a => a.Rule.Id).ToList();
        var retainedEvents = events.ToList(); var reservations = new List<EventReservation>();
        for (int appearance = 0; appearance < appointments.Count; appearance++)
        {
            var (rule, local, at) = appointments[appearance];
            var block=DaypartPolicy.At(local.TimeOfDay);
            if(commercials is not null)commercials.AiringNetworkBlocks=branding?.Scheduled.FirstOrDefault(n=>(n.Blocks&block)!=0)?.Blocks??0;
            var pool = media.Where(m => m.Program.Equals(rule.Program, StringComparison.OrdinalIgnoreCase) && m.File.IsIncluded && m.Duration > 0 && double.IsFinite(m.Duration))
                .DistinctBy(m => m.File.ItemId).OrderBy(m => m.File.Season).ThenBy(m => m.File.Episode).ThenBy(m => m.File.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
            if (rule.Mode != "exact") pool = pool.Where(m => m.File.Kind == ProgramItemKind.Episode && m.File.Season > 0 && m.File.Episode > 0).ToArray();
            if (pool.Length == 0) throw new IOException($"Daily schedule {local:g}: its show has no available registered episodes on this channel. Review or disable the rule.");
            EventMedia[] selected;
            if (rule.Mode == "random")
            {
                var eligible = pool.Where(m => Allows(m, local, seasons)).ToArray();
                if (eligible.Length == 0) throw new IOException($"Daily schedule {local:g}: no episode is allowed at this time or season.");
                var rng = new Random(BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(rule.Id + local.ToString("O"))), 0));
                rng.Shuffle(eligible);
                selected = Enumerable.Range(0, rule.Count).Select(i => eligible[i % eligible.Length]).ToArray();
            }
            else
            {
                var first = Array.FindIndex(pool, m => m.File.ItemId == rule.EpisodeId);
                if (first < 0) throw new IOException($"Daily schedule {local:g}: the selected starting episode is missing or excluded. Choose it again or disable the rule.");
                selected = Enumerable.Range(0, rule.Count).Select(i => pool[(int)((first + (rule.Mode == "sequential" ? next[rule.Id] : 0) + i) % pool.Length)]).ToArray();
            }
            var duration = selected.Sum(m => m.Duration);
            if (at + duration > horizon) continue; // Refreshed before the two-week boundary.
            var clashes = retainedEvents.Where(e => at < e.End && at + duration > e.Start).ToArray();
            if (clashes.Length > 0 && DailySchedules.EventsFirst(book, channel))
            { notices.Add($"{local:ddd MMM d HH:mm}: event takes priority; recurring episode progression is unchanged."); continue; }
            if (reservations.Any(r => at < r.End && at + duration > r.Start))
                throw new IOException($"Daily schedules overlap at {local:g}. Allow the previous episode/group to finish or choose fewer episodes.");
            foreach (var clash in clashes) { retainedEvents.Remove(clash); notices.Add($"{local:ddd MMM d HH:mm}: daily programming replaces the overlapping event in this schedule."); }
            var limit = Math.Min(horizon, appointments.Skip(appearance + 1).Select(a => a.At).Concat(retainedEvents.Where(e => e.Start > at).Select(e => e.Start)).DefaultIfEmpty(horizon).Min());
            if (at + duration > limit) throw new IOException($"Daily schedule {local:g} runs into the next fixed start. Move that start or choose fewer episodes.");
            var nodes = new List<JsonObject>(); double elapsed = at;
            bumpers.BeginTurn();
            var entries = selected.Select(m => Node(m,m.Duration)).ToArray();
            for (int i = 0; i < selected.Length; i++)
            {
                var item = selected[i]; var localStart = origin.AddMilliseconds(elapsed).LocalDateTime;
                if (!Allows(item, localStart, seasons)) throw new IOException($"Daily schedule {localStart:g}: {item.File.Title} is excluded at this time or season. Adjust the rule or the program's restrictions.");
                var spare = limit - elapsed - selected.Skip(i).Sum(m => m.Duration);
                var followingStart = elapsed + item.Duration;
                var intro = bumpers.Resolve(entries[i],item.Assignment,localStart.TimeOfDay);
                bool FollowingAllowed(double extra)
                {
                    if(!Allows(item,localStart.AddMilliseconds(intro?.DurationMs??0),seasons))return false;
                    var time = followingStart + extra;
                    for (var j=i+1;j<selected.Length;j++)
                    {
                        var following = selected[j];
                        time += bumpers.Resolve(entries[j],following.Assignment,origin.AddMilliseconds(time).LocalDateTime.TimeOfDay)?.DurationMs??0;
                        if (!Allows(following, origin.AddMilliseconds(time).LocalDateTime, seasons)) return false;
                        time += following.Duration;
                    }
                    return time<=limit+.001;
                }
                var segments=ProgramBumperPlanner.Build(entries[i],commercials,localStart.TimeOfDay,spare,item.File.Kind==ProgramItemKind.Movie,item.File.EffectiveTags,FollowingAllowed,intro,scheduledStart:localStart);
                foreach(var segment in segments){nodes.Add(segment);elapsed+=ClockScheduleStore.Duration(segment);}
                if (i + 1 < selected.Length && commercials is { UseBetween: true })
                    foreach (var ad in commercials.PickBreak(origin.AddMilliseconds(elapsed).LocalDateTime, limit - elapsed - selected.Skip(i + 1).Sum(m => m.Duration), extra=>FollowingAllowed(elapsed-followingStart+extra)))
                    { nodes.Add(new() { ["type"] = "content", ["id"] = ad.TunarrId, ["duration"] = ad.DurationMs }); elapsed += ad.DurationMs; }
            }
            reservations.Add(new("daily-" + rule.Id, Path.GetFileName(rule.Program), at, elapsed, nodes.ToArray()) { Type = "daily", ItemIds = selected.Select(m => m.File.ItemId).ToArray() });
            occurrences.Add(new(rule.Id, origin.ToUnixTimeMilliseconds() + (long)at, origin.ToUnixTimeMilliseconds() + (long)elapsed, rule.Mode == "sequential" ? selected.Length : 0, selected.Select(m => m.File.ItemId).ToArray()));
            if (rule.Mode == "sequential") next[rule.Id] += selected.Length;
        }
        return new(reservations.ToArray(), retainedEvents.ToArray(), new() { Progress = progress, Occurrences = occurrences.OrderBy(o => o.Start).ToArray(), Notices = notices.Distinct().ToArray() });
    }
    private static bool Allows(EventMedia item, DateTime time, SeasonalCalendar seasons) => item.Weight > 0 && item.Assignment.FrequencyAt(DaypartPolicy.At(time.TimeOfDay)) > 0 && seasons.Allows(item.File.EffectiveTags, time);
    private static JsonObject Node(EventMedia item, double duration, double? offset = null)
    { var node = new JsonObject { ["type"] = "content", ["id"] = item.Id, ["duration"] = duration }; if (offset is not null) node["startOffsetMs"] = offset; return node; }
}
