using System.Text.Json;
namespace Y2Kable.Core;

// Guide and Info share presentation ownership. Segment times remain untouched:
// between-show breaks introduce the next show; mid-roll belongs to its episode.
public static class GuideScheduleProjection
{
    public static JsonElement[] Project(JsonElement channel,JsonElement programming,DateTimeOffset from,DateTimeOffset to,IReadOnlySet<string>? hiddenIds=null,NetworkSpan[]? networks=null)
    {
        var timeline=PlaybackTimeline.Build("guide","",channel,programming,from.ToUnixTimeMilliseconds(),to.ToUnixTimeMilliseconds(),hiddenIds??new HashSet<string>(),new HashSet<string>(),networks);
        var raw=programming.GetProperty("programs");
        var result=new List<(long Start,JsonElement Item)>();
        foreach(var parent in timeline.Programs)
        {
            if(!raw.TryGetProperty(parent.Id,out var info)||!info.TryGetProperty("program",out var program))continue;
            result.Add((parent.Start,JsonSerializer.SerializeToElement(new{start=parent.Start,stop=parent.Stop,airtimeStart=parent.AirtimeStart,displayStart=parent.Start,displayStop=parent.Stop,program})));
        }
        if (timeline.Programs.Length == 0 && timeline.Segments.Length > 0)
        {
            var start = timeline.Segments[0].Start;
            var stop = timeline.Segments[^1].Stop;
            result.Add((start, JsonSerializer.SerializeToElement(new { start, stop, placeholder=true,
                program=new { title="No upcoming program scheduled", type="episode", summary="" } })));
        }
        return result.OrderBy(r=>r.Start).Select(r=>r.Item).ToArray();
    }
}
