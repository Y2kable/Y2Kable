using System.Text.Json.Nodes;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

// One instance per schedule build. A node is an occurrence, not a media ID:
// paired episodes or repeat airings of the same file each get their own choice.
internal sealed class ProgramBumperPlanner(ChannelBranding? branding, Random random)
{
    internal sealed record Intro(ProgramBumper[] Clips)
    {
        internal double DurationMs { get; } = Clips.Sum(c => c.Video.DurationMs);
    }

    private readonly Dictionary<ProgramBumper[], Dictionary<string, Intro>> lists = [];
    private readonly Dictionary<(JsonObject Node, Intro List), Intro> choices = [];

    // Rotation reuses its source nodes on the next draw. Keep choices only through
    // this turn, including candidate checks, ad fit callbacks and final emission.
    internal void BeginTurn() => choices.Clear();

    internal Intro? Resolve(JsonObject node, ChannelAssignment? assignment, TimeSpan time)
    {
        if (assignment?.PreShowBumpers is not { Length: > 0 } values ||
            node.ContainsKey("startOffsetMs") || node["type"]?.ToString() != "content") return null;
        if (!lists.TryGetValue(values, out var byScope))
            lists[values] = byScope = values.GroupBy(b => b.NetworkKey ?? "", StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => new Intro(g.ToArray()), StringComparer.Ordinal);
        Intro Choose(Intro list)
        {
            if (list.Clips.Length == 1 || list.Clips[0].PlayAll) return list;
            // A preceding break can move an airing into a different scope. Recheck
            // inheritance at the new start but never redraw within the same list.
            if (!choices.TryGetValue((node, list), out var chosen))
                choices[(node, list)] = chosen = new Intro([list.Clips[random.Next(list.Clips.Length)]]);
            return chosen;
        }

        var start = (time.TotalMilliseconds % 86400000 + 86400000) % 86400000;
        if (ScopeAt(start) is {} key && byScope.TryGetValue(key, out var scoped))
        {
            var intro = Choose(scoped);
            if (StaysInBlock(key, start, intro.DurationMs)) return intro;
        }
        return byScope.TryGetValue("", out var fallback) ? Choose(fallback) : null;
    }

    private string? ScopeAt(double ms)
    {
        var flag = DaypartPolicy.At(TimeSpan.FromMilliseconds(ms));
        return branding?.Scheduled.FirstOrDefault(n => (n.Blocks & flag) != 0)?.Key;
    }

    // A long chain can leave and re-enter the same block. Check each crossed
    // boundary, including the episode start, before accepting the whole override.
    private bool StaysInBlock(string key, double start, double duration)
    {
        var end = start + Math.Min(86400000, duration);
        ReadOnlySpan<int> boundaries = [5, 10, 16, 21, 24];
        for (int day = 0; day <= 1; day++)
            foreach (var hour in boundaries)
            {
                var at = (hour + 24 * day) * 3600000d;
                if (at > end) return true;
                if (at > start && ScopeAt(at % 86400000) != key) return false;
            }
        return true;
    }

    internal static JsonObject[] Build(JsonObject source, CommercialBreakPicker? picker, TimeSpan start, double spare,
        bool movie, IEnumerable<string> tags, Func<double,bool>? acceptExtra, Intro? intro, bool legacyMidroll = true, DateTime? scheduledStart=null)
    {
        // Existing source-offset entries are already airing/resuming. Never add an intro there.
        if (intro is null || source.ContainsKey("startOffsetMs") || source["type"]?.ToString() != "content")
            return ProgramBreakSegments.Build(source,picker,start,spare,movie,tags,acceptExtra,legacyMidroll,scheduledStart);
        var duration = intro.DurationMs;
        foreach (var clip in intro.Clips) clip.Video.Validate();
        if (spare + .001 < duration || acceptExtra?.Invoke(duration) == false)
            throw new InvalidDataException("The pre-show bumpers do not fit before the next fixed start or program restriction. Shorten the introduction or adjust the schedule.");
        var segments = ProgramBreakSegments.Build(source,picker,TimeSpan.FromMilliseconds((start.TotalMilliseconds+duration)%86400000),
            spare-duration,movie,tags,n=>acceptExtra?.Invoke(n+duration)??true,legacyMidroll,scheduledStart?.AddMilliseconds(duration));
        return [..intro.Clips.Select(clip => new JsonObject {
            ["type"]="content", ["id"]=clip.Video.TunarrId, ["duration"]=clip.Video.DurationMs,
            ["_networkBumper"]=true, ["_programIntro"]=true
        }), ..segments];
    }
}
