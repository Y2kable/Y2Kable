namespace Y2Kable.Core;

// Playback hints are independent of guide classification and parental permissions.
public static class PlaybackCrop
{
    public const string Prefix = "crop:";
    public static bool IsTag(string tag) => tag.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
    private static string Scope(int? season) => season.HasValue ? $"crop:season:{season.Value}:" : Prefix;
    public static bool? Read(IEnumerable<string> tags, int? season = null)
    {
        var set = tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope = Scope(season);
        if (set.Contains(scope + "none")) return false;
        return set.Contains(scope + "4:3") ? true : null;
    }
    public static string[] Set(IEnumerable<string> tags, bool? enabled, int? season = null)
    {
        var scope = Scope(season);
        return tags.Where(t => !t.Equals(scope + "none", StringComparison.OrdinalIgnoreCase) && !t.Equals(scope + "4:3", StringComparison.OrdinalIgnoreCase))
            .Concat(enabled.HasValue ? new[] { scope + (enabled.Value ? "4:3" : "none") } : [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static bool Resolve(IEnumerable<string> series, IEnumerable<string> file, int? season)
        => Read(file) ?? (season.HasValue ? Read(series, season) : null) ?? Read(series) ?? false;
    public static string Geometry(bool enabled, double displayAspect)
        => enabled && displayAspect > 4d / 3d + .02 ? "4:3" : "";
}
