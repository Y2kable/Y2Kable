using System.IO;
using System.Text.Json.Nodes;

namespace Y2Kable.AdminTools;

internal sealed record RotationMember(string Id, string Group, int Frequency, string Mode, int? Season, int? Episode, JsonNode Slot)
{
    public int AiringWeight { get; init; } = 50;
    public int TimeOfDay { get; init; }
    public ChannelAssignment? Assignment { get; init; }
}

internal static class ChannelRotationPlanner
{
    // Prepare episode queues, not a broadcast lineup. No program receives a coverage quota.
    // DaypartRotationPlanner chooses program turns by relative weight over the horizon.
    internal static JsonArray Build(IReadOnlyList<RotationMember> entries, Random? random = null, bool forceWeightedCycles = false, bool stampTurns = false)
    {
        random ??= Random.Shared;
        if (entries.Any(e => !Y2Kable.Core.AiringFrequency.Choices.Any(c => c.Weight == e.AiringWeight))) throw new InvalidDataException("Choose a supported airing frequency.");
        entries = entries.Where(e => e.AiringWeight > 0).ToArray();
        if (entries.Count == 0) return [];
        var groups = entries.GroupBy(e => e.Group, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var first = g.First();
            var ordered = g.DistinctBy(e => e.Id).OrderBy(e => e.Season).ThenBy(e => e.Episode).ThenBy(e => e.Id).ToArray();
            var units = first.Mode == "random-pairs"
                ? ordered.GroupBy(e => e.Season).SelectMany(s => s.Chunk(2)).ToArray()
                : ordered.Select(e => new[] { e }).ToArray();
            // Paired turns stay together and use their less-frequent member's priority.
            var weights = units.Select(u => u.Min(e => e.AiringWeight)).ToArray();
            if (forceWeightedCycles || weights.Distinct().Count() > 1)
            {
                var divisor = weights.Aggregate(forceWeightedCycles ? 5 : weights[0], Gcd);
                var counts = weights.Select(w => w / divisor).ToArray();
                var maximum = (forceWeightedCycles ? 100 : weights.Max()) / divisor;
                // In-order mode retains ascending order within each pass. Rarer files occur in fewer passes.
                units = Enumerable.Range(0, maximum).SelectMany(round => units.Where((u,index) => (round * counts[index]) % maximum < counts[index])).ToArray();
            }
            return new Pool(first.Group, first.Frequency, first.Mode, units.Select(u => u.ToArray()).ToArray());
        }).ToArray();
        if (groups.Any(g => !FrequencyChoice.All.Any(f => f.Value == g.Weight))) throw new InvalidDataException("Choose a supported Frequency/priority.");
        foreach (var group in groups) Refill(group, random);
        var output = new JsonArray();
        var turnNumber = 0;
        foreach (var next in groups)
        {
            foreach (var unit in next.Cycle)
            {
                foreach (var item in unit)
                {
                    var copy=item.Slot.DeepClone();
                    if(stampTurns) { copy["_turn"]=turnNumber;copy["_group"]=item.Group;copy["_sequence"]=Array.IndexOf(next.Units,unit); }
                    output.Add(copy);
                }
                turnNumber++;
            }
        }
        return output;
    }
    private static void Refill(Pool pool, Random random)
    {
        pool.Cycle = pool.Units.ToArray(); pool.Cursor = 0;
        if (pool.Mode == "sequential") return;
        random.Shuffle(pool.Cycle);
    }
    private static int Gcd(int a, int b) { while (b != 0) (a,b) = (b,a % b); return a; }
    private sealed class Pool(string key, int weight, string mode, RotationMember[][] units)
    {
        public string Key { get; } = key;
        public int Weight { get; } = weight;
        public string Mode { get; } = mode;
        public RotationMember[][] Units { get; } = units;
        public RotationMember[][] Cycle { get; set; } = [];
        public int Cursor;
    }
}
