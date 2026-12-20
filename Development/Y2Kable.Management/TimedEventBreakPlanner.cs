using System.Text.Json.Nodes;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
internal static class TimedEventBreakPlanner
{
    internal static EventReservation[] Apply(EventReservation[] events,IReadOnlyList<EventMedia> media,CommercialBreakPicker picker,DateTimeOffset origin,double horizon,ChannelBranding? branding=null)
    {
        if(!picker.Timed.Enabled&&!picker.UseDetectedBreaks&&!media.Any(m=>m.Assignment.PreShowBumpers.Length>0))return events;
        var files=media.ToDictionary(m=>m.Id);var ordered=events.OrderBy(e=>e.Start).ToArray();var seasons=new SeasonalCalendarStore().Load();
        var bumpers = new ProgramBumperPlanner(branding, Random.Shared);
        for(int e=0;e<ordered.Length;e++)
        {
            bumpers.BeginTurn();
            var ev=ordered[e];var limit=e+1<ordered.Length?ordered[e+1].Start:horizon;
            var block=DaypartPolicy.At(origin.AddMilliseconds(ev.Start).LocalDateTime.TimeOfDay);
            picker.AiringNetworkBlocks=branding?.Scheduled.FirstOrDefault(n=>(n.Blocks&block)!=0)?.Blocks??0;
            var result=new List<JsonObject>();double elapsed=ev.Start;
            for(int i=0;i<ev.Content.Length;i++)
            {
                var n=ev.Content[i];var length=ClockScheduleStore.Duration(n);var id=n["id"]?.ToString();
                if(id is null || !files.TryGetValue(id,out var file)){result.Add((JsonObject)n.DeepClone());elapsed+=length;continue;}
                var localStart = origin.AddMilliseconds(elapsed).LocalDateTime;
                var intro = bumpers.Resolve(n,file.Assignment,localStart.TimeOfDay);
                bool Allows(double extra)
                {
                    var episodeStart=origin.AddMilliseconds(elapsed+(intro?.DurationMs??0)).LocalDateTime;
                    if(file.Assignment.FrequencyAt(DaypartPolicy.At(episodeStart.TimeOfDay))<=0 || !seasons.Allows(file.File.EffectiveTags,episodeStart))return false;
                    double at=elapsed+length+extra;
                    foreach(var following in ev.Content.Skip(i+1))
                    {
                        if(files.TryGetValue(following["id"]?.ToString()??"",out var f))
                        {at+=bumpers.Resolve(following,f.Assignment,origin.AddMilliseconds(at).LocalDateTime.TimeOfDay)?.DurationMs??0;var local=origin.AddMilliseconds(at).LocalDateTime;if(f.Assignment.FrequencyAt(DaypartPolicy.At(local.TimeOfDay))<=0 || !seasons.Allows(f.File.EffectiveTags,local))return false;}
                        at+=ClockScheduleStore.Duration(following);
                    }
                    return at<=limit+.001;
                }
                var segments=ProgramBumperPlanner.Build(n,picker,localStart.TimeOfDay,
                    limit-elapsed-ev.Content.Skip(i).Sum(ClockScheduleStore.Duration),file.File.Kind==ProgramItemKind.Movie,file.File.EffectiveTags,Allows,intro,legacyMidroll:false,scheduledStart:localStart);
                result.AddRange(segments);elapsed+=segments.Sum(ClockScheduleStore.Duration);
            }
            ordered[e]=ev with{Content=result.ToArray(),End=elapsed,DisplayDurations=ev.Content.Select(ClockScheduleStore.Duration).ToArray()};
        }
        return ordered;
    }
}
