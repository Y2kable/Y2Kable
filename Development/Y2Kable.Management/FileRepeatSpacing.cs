using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

// Channel-local, rolling elapsed time. Weights remain weights; this is temporary
// eligibility. The cyclic end check also protects unattended repeating lineups.
internal sealed class FileRepeatSpacing(IReadOnlyDictionary<string, ProgramItemKind> kinds,
    double horizon, IReadOnlyDictionary<string, double>? history)
{
    internal const double EpisodeGap = 24 * 3600000d;
    internal const double FeatureGap = 5 * EpisodeGap;
    private readonly Dictionary<string, double> last = history?.ToDictionary(p => p.Key, p => p.Value) ?? [];
    private readonly Dictionary<string, double> first = [];
    private bool Feature(string id) => kinds.GetValueOrDefault(id) is ProgramItemKind.Movie or ProgramItemKind.Special;

    internal int Rank(JsonObject[] turn, double start)
    {
        var rank = 0;
        foreach (var node in turn)
        {
            if (node["id"]?.GetValue<string>() is {} id && kinds.ContainsKey(id))
            {
                var gap = Feature(id) ? FeatureGap : EpisodeGap;
                var repeated = last.TryGetValue(id, out var previous) && start - previous < gap - .01;
                var seam = first.TryGetValue(id, out var earliest) && horizon + earliest - start < gap - .01;
                if (repeated || seam) rank = Math.Max(rank, Feature(id) ? 2 : 1);
            }
            start += ClockScheduleStore.Duration(node);
        }
        return rank;
    }

    internal void Remember(JsonObject node, double start)
    {
        if (node["id"]?.GetValue<string>() is not {} id || !kinds.ContainsKey(id)) return;
        last[id] = start;
        first.TryAdd(id, start);
    }

    internal double Latest(JsonObject[] turn) => turn.Select(n => n["id"]?.GetValue<string>())
        .OfType<string>().Where(kinds.ContainsKey).Select(id => last.GetValueOrDefault(id, double.NegativeInfinity))
        .DefaultIfEmpty(double.NegativeInfinity).Max();
}
