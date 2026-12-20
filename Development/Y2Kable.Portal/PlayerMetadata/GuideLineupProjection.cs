using System.Text.Json;
using System.IO;

namespace Y2Kable;

// Reads the actual saved sequence when Tunarr's published EPG ends before the requested page.
public static class GuideLineupProjection
{
    public static JsonElement[] Project(JsonElement channel, JsonElement programming, DateTimeOffset from, DateTimeOffset to)
    {
        var lineup = programming.GetProperty("lineup").EnumerateArray().ToArray();
        if (programming.TryGetProperty("totalPrograms", out var count) && count.GetInt32() != lineup.Length)
            throw new InvalidDataException("Tunarr returned an incomplete channel lineup.");
        if (lineup.Length == 0) return [];
        var durations = lineup.Select(n => n.TryGetProperty("durationMs", out var d) ? d.GetDouble() : n.GetProperty("duration").GetDouble()).ToArray();
        if (durations.Any(d => d <= 0 || !double.IsFinite(d))) throw new InvalidDataException("Invalid lineup duration.");
        var duration = durations.Sum();
        var origin = channel.GetProperty("startTime").GetDouble();
        var fromMs = from.ToUnixTimeMilliseconds();
        var toMs = to.ToUnixTimeMilliseconds();
        var cycle = Math.Max(0, Math.Floor((fromMs - origin) / duration));
        var programs = programming.GetProperty("programs");
        var result = new List<JsonElement>();
        for (var start = origin + cycle * duration; start < toMs; start += duration)
        {
            var offset = start;
            for (var i = 0; i < lineup.Length && offset < toMs; i++)
            {
                var stop = offset + durations[i];
                if (stop > fromMs)
                {
                    var item = lineup[i];
                    var type = item.GetProperty("type").GetString();
                    if (type == "content" && item.TryGetProperty("id", out var id) &&
                        programs.TryGetProperty(id.GetString()!, out var info) && info.TryGetProperty("program", out var program))
                        result.Add(JsonSerializer.SerializeToElement(new { start = offset, stop, program }));
                    else
                    {
                        // Never invent a title for a flex slot or an unsupported redirect.
                        var title = type == "flex" || type == "offline" ? "Off air / filler" : "Schedule unavailable";
                        result.Add(JsonSerializer.SerializeToElement(new { start = offset, stop, placeholder = true,
                            program = new { title, type = "episode", summary = "" } }));
                    }
                }
                offset = stop;
            }
        }
        return result.ToArray();
    }
}
