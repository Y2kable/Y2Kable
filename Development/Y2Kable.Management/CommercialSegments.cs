using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal static class CommercialSegments
{
    // A published split is a playback detail. Rebuild from whole files, otherwise
    // each subsequent shuffle would halve their length again.
    internal static JsonArray WholePrograms(JsonArray lineup)
    {
        var lengths=lineup.OfType<JsonObject>().Where(n=>n["type"]?.ToString()=="content"&&n.ContainsKey("startOffsetMs"))
            .GroupBy(n=>n["id"]!.ToString()).ToDictionary(g=>g.Key,g=>g.Max(n=>(n["startOffsetMs"]?.GetValue<double>()??0)+ClockScheduleStore.Duration(n)));
        return new JsonArray(lineup.Select(n=>
        {
            var copy=n!.DeepClone();
            if(copy["type"]?.ToString()=="content"&&copy["id"]?.ToString() is {} id&&lengths.TryGetValue(id,out var length))
            {copy["duration"]=length;copy.AsObject().Remove("startOffsetMs");copy.AsObject().Remove("durationMs");}
            return copy;
        }).ToArray());
    }
}
