using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal sealed record DatedSchedule(long Origin, JsonArray Prefix)
{
    public DailyScheduleState? Daily { get; init; }
    public DatedEventSpan[] ActiveEvents { get; init; } = [];
    public DatedEventSpan[] RecentEvents { get; init; } = [];
    public IReadOnlyDictionary<string,double> RepeatHistory { get; init; } = new Dictionary<string,double>();
    public double ProtectedUntil => Prefix.Sum(ClockScheduleStore.Duration);
    public static DatedSchedule PreserveCurrent(JsonArray lineup, long anchor, long now, ClockScheduleState? clock, bool preserveAutomaticEvents=true, SchedulerPlaybook? book=null)
    {
        // Removing a playing event preserves only the current file/mid-roll group,
        // not the rest of the event. Do not carry its label into the new clock.
        if(clock is not null && book is not null)clock=clock with{Events=clock.Events?.Where(e=>!book.IsEventRemoved(clock.ChannelId,e.Id,e.Start)).ToArray()};
        var cycle = lineup.Sum(ClockScheduleStore.Duration);
        if (!double.IsFinite(cycle) || cycle <= 0) return new(now / 60000 * 60000, []) { Daily = clock?.Daily };
        var phase = ((now - anchor) % cycle + cycle) % cycle;
        double position = 0; var index = 0;
        for (; index < lineup.Count; index++)
        {
            var length = ClockScheduleStore.Duration(lineup[index]);
            if (position + length > phase) break;
            position += length;
        }
        if (index == lineup.Count) throw new IOException("Cannot resolve the current channel position.");
        // Keep the whole mid-roll group in the preserved prefix so its guide anchor
        // remains the episode even when rebuilding during the ad or resumed half.
        while(index>0 && (lineup[index]?["fillerType"]?.ToString()=="mid" || (lineup[index]?["startOffsetMs"]?.GetValue<double>()??0)>0))
        {index--;position-=ClockScheduleStore.Duration(lineup[index]);}
        var programStart = now - (long)(phase - position);
        var origin = programStart / 60000 * 60000; var prefix = new JsonArray();
        if (programStart > origin) prefix.Add(new JsonObject { ["type"] = "flex", ["duration"] = programStart - origin });
        var preserveTo = clock?.Events?.Where(e => e.Start <= now && now < e.End && (!e.Automatic || preserveAutomaticEvents)).Select(e => e.End).DefaultIfEmpty(now).Max() ?? now;
        preserveTo = Math.Max(preserveTo, clock?.Daily?.Occurrences.Where(e => e.Start <= now && now < e.End).Select(e => e.End).DefaultIfEmpty(now).Max() ?? now);
        double end = programStart; bool keepNextEpisode;
        do
        {
            var item = lineup[index++ % lineup.Count]!.DeepClone();
            // Network spans use the original lineup's fractional milliseconds.
            // Sampling inside each entry avoids assigning the following episode
            // to the last bumper when several fractional durations accumulate.
            var duration = ClockScheduleStore.Duration(item);
            var originalPosition = position + duration / 2;
            var network=clock?.Networks?.FirstOrDefault(n=>n.StartMs<=originalPosition && originalPosition<n.EndMs);
            if(item is JsonObject obj && clock?.Networks is not null) { obj["_networkAsset"]=network?.Asset;obj["_networkBumper"]=network?.Bumper ?? false;obj["_networkKey"]=network?.NetworkKey; }
            keepNextEpisode=network?.ProgramIntro==true || item["_programIntro"]?.GetValue<bool>()==true;
            if(item is JsonObject marked && keepNextEpisode)marked["_programIntro"]=true;
            prefix.Add(item); end += duration;
            position = index % lineup.Count == 0 ? 0 : position + duration;
        } while (keepNextEpisode || end < preserveTo || index<lineup.Count &&
            (lineup[index]?["fillerType"]?.ToString()=="mid" || (lineup[index]?["startOffsetMs"]?.GetValue<double>()??0)>0));
        // Carry the most recent preceding occurrence across rebuilds. Do not
        // manufacture history before the old schedule actually began.
        var history=new Dictionary<string,double>();double scanPosition=0;
        foreach(var node in lineup)
        {
            var occurrence=anchor+scanPosition+Math.Floor((origin-1-anchor-scanPosition)/cycle)*cycle;
            if(node?["type"]?.ToString()=="content" && node["id"]?.GetValue<string>() is {} id && occurrence>=anchor && origin-occurrence<=FileRepeatSpacing.FeatureGap)
                history[id]=Math.Max(history.GetValueOrDefault(id,double.NegativeInfinity),occurrence-origin);
            scanPosition+=ClockScheduleStore.Duration(node);
        }
        return new(origin, prefix)
        {
            Daily=clock?.Daily,
            RepeatHistory=history,
            ActiveEvents=clock?.Events?.Where(e=>e.Start<=now && now<e.End && (!e.Automatic || preserveAutomaticEvents)).ToArray() ?? [],
            RecentEvents=clock?.Events?.Where(e=>e.Start<=now && DateTimeOffset.FromUnixTimeMilliseconds(e.End-1).LocalDateTime.Date>=DateTimeOffset.FromUnixTimeMilliseconds(now).LocalDateTime.Date).ToArray() ?? []
        };
    }
}
