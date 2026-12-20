using System.Text.Json.Nodes;

namespace Y2Kable.Core;

public sealed record CommercialInterval(double StartMs,double EndMs);
public sealed record CommercialTimeline(long ChannelStartMs,double DurationMs,CommercialInterval[] Breaks)
{
    public bool Contains(DateTimeOffset playback)
    {
        if(DurationMs<=0||Breaks.Length==0)return false;
        var offset=(playback.ToUnixTimeMilliseconds()-ChannelStartMs)%DurationMs;if(offset<0)offset+=DurationMs;
        return Breaks.Any(b=>offset>=b.StartMs&&offset<b.EndMs);
    }
    public static CommercialTimeline Build(long start,JsonArray lineup,IReadOnlySet<string> ids)
    {
        var result=new List<CommercialInterval>();double elapsed=0;
        foreach(var slot in lineup)
        {
            var duration=ClockScheduleStore.Duration(slot);
            if(duration<=0||!double.IsFinite(duration))throw new InvalidDataException("Invalid channel duration.");
            if(slot?["id"]?.ToString() is {} id && (ids.Contains(id) || slot?["type"]?.ToString()=="filler" || slot?["fillerConfig"] is not null))result.Add(new(elapsed,elapsed+duration));
            elapsed+=duration;
        }
        return new(start,elapsed,result.ToArray());
    }
}
