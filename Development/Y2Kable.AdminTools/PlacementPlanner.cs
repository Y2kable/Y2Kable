using System.IO;
using System.Text.Json.Nodes;

namespace Y2Kable.AdminTools;

public static class PlacementPlanner
{
    // Expand placement groups after randomization, so a random shuffle never separates an insert from its anchor.
    public static JsonArray Apply(JsonArray baseline, IReadOnlyList<ProgramCandidate> files, IReadOnlyDictionary<string, string> programIds, IReadOnlyDictionary<string, double> durations,
        IReadOnlyDictionary<string,int>? airingWeights = null)
    {
        var placed = files.Where(f => f.Placement is not null).ToArray();
        var byAnchor = placed.GroupBy(f => f.Placement!.AnchorId).ToDictionary(g => g.Key, g => g.ToArray());
        var placedProgramIds = placed.Select(f => programIds[f.ItemId]).ToHashSet();
        var roots = baseline.Where(n => n is not null && !placedProgramIds.Contains(n["id"]?.GetValue<string>() ?? "")).ToArray();
        var idToItem = programIds.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);
        var visited = new HashSet<string>();
        var credits = new Dictionary<string,int>();
        var result = new JsonArray();
        void Expand(JsonNode node, HashSet<string> chain)
        {
            var id = node["id"]?.GetValue<string>();
            if (id is null || !idToItem.TryGetValue(id, out var itemId)) { result.Add(node.DeepClone()); return; }
            if (!chain.Add(itemId)) throw new InvalidDataException("Placement loop detected.");
            var children = byAnchor.GetValueOrDefault(itemId) ?? [];
            void Insert(ProgramCandidate file)
            {
                visited.Add(file.ItemId);
                if (airingWeights is not null)
                {
                    var parentWeight = Math.Max(1,airingWeights.GetValueOrDefault(id,50));
                    var weight = airingWeights.GetValueOrDefault(programIds[file.ItemId],50);
                    var credit = credits.GetValueOrDefault(file.ItemId) + Math.Min(weight,parentWeight);
                    if (credit < parentWeight) { credits[file.ItemId] = credit; return; }
                    credits[file.ItemId] = credit - parentWeight;
                }
                var insert=new JsonObject { ["type"] = "content", ["id"] = programIds[file.ItemId], ["duration"] = durations[programIds[file.ItemId]] };
                if(node["_turn"] is not null) { insert["_turn"]=node["_turn"]!.DeepClone();insert["_group"]=node["_group"]?.DeepClone(); }
                Expand(insert, new HashSet<string>(chain));
            }
            foreach (var child in children.Where(c => c.Placement!.Relation == "Before")) Insert(child);
            result.Add(node.DeepClone());
            foreach (var child in children.Where(c => c.Placement!.Relation == "After")) Insert(child);
        }
        foreach (var root in roots) Expand(root!, []);
        if (placed.Any(f => !visited.Contains(f.ItemId))) throw new InvalidDataException("A placement anchor is not in this channel's lineup. Add that episode to the channel, or change/clear Place.");
        return result;
    }
}
