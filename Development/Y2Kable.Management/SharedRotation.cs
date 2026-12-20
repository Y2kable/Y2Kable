using System.Text.Json.Nodes;
namespace Y2Kable.AdminTools;
internal static class SharedRotation{
internal static JsonArray Build(IReadOnlyList<RotationMember> members,IReadOnlyList<ProgramCandidate> files,IReadOnlyDictionary<string,string> programIds,IReadOnlyDictionary<string,double> durations,Random? random=null){
        var weights = members.ToDictionary(m => m.Id, m => m.AiringWeight);
        var liveFiles = files.Where(f => weights.GetValueOrDefault(programIds[f.ItemId],50) > 0)
            .Select(f=>f.Placement is {} placement && !programIds.ContainsKey(placement.AnchorId)?f with{Placement=null}:f).ToArray();
        var placedIds = liveFiles.Where(f => f.Placement != null).Select(f => programIds[f.ItemId]).ToHashSet();
        var rotation = ChannelRotationPlanner.Build(members.Where(m => !placedIds.Contains(m.Id)).ToArray(),
            random, forceWeightedCycles: placedIds.Any(id => weights[id] != 50), stampTurns:true);
        return PlacementPlanner.Apply(rotation, liveFiles, programIds, durations, weights);
}
}
