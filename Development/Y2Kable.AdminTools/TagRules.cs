namespace Y2Kable.AdminTools;

public static class TagRules
{
    public static readonly string[] Defaults = ["kids", "movies", "sports", "adult"];
    public static string[] Clean(IEnumerable<string> tags) => tags.Select(t => t.Trim()).Where(t => t.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public static string[] Effective(IEnumerable<string> inherited, IEnumerable<string> own, IEnumerable<string> removed)
    {
        var local = own.ToArray();
        var parent = local.Any(IsColor) ? inherited.Where(t => !IsColor(t)) : inherited;
        if(local.Any(Y2Kable.Core.SeasonalCalendar.IsTag))parent=parent.Where(t=>!Y2Kable.Core.SeasonalCalendar.IsTag(t));
        return Clean(parent.Concat(local).Except(removed, StringComparer.OrdinalIgnoreCase));
    }
    private static bool IsColor(string tag) => tag.ToLowerInvariant() is "kids" or "sports" or "movies" or "kid-safe"
        || tag.StartsWith("guide:", StringComparison.OrdinalIgnoreCase);
    public static string? Validate(IEnumerable<string> tags)
    {
        var colors = tags.Where(t => t is "kids" or "sports" or "movies").Distinct().ToArray();
        return colors.Length > 1 ? "Choose one guide category: Kids, Movies, or Sports." : null;
    }
    private static bool Functional(string tag) => Defaults.Contains(tag, StringComparer.OrdinalIgnoreCase)
        || tag.StartsWith("guide:", StringComparison.OrdinalIgnoreCase) || tag.Equals("kid-safe", StringComparison.OrdinalIgnoreCase);
    public static string[] Visible(IEnumerable<string> tags, bool movie = false)
    {
        var set = tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        if (set.Contains("kids") || set.Contains("guide:kids") || set.Contains("kid-safe")) result.Add("kids");
        else if (set.Contains("sports") || set.Contains("guide:sports")) result.Add("sports");
        else if (movie || set.Contains("movies") || set.Contains("guide:movie")) result.Add("movies");
        else if (!set.Contains("guide:television"))
        {
            if (set.Contains("genre:Sports")) result.Add("sports");
            else if (set.Contains("genre:Children") || set.Contains("genre:Kids")) result.Add("kids");
        }
        if (set.Contains("adult")) result.Add("adult");
        return result.ToArray();
    }
    public static string Preview(IEnumerable<string> tags, bool movie = false)
    {
        var visible = Visible(tags, movie);
        return visible.Length == 0 ? "Standard" : string.Join(", ", visible.Select(t => char.ToUpperInvariant(t[0]) + t[1..]));
    }
    public static string[] ReplaceFunctional(IEnumerable<string> original, IEnumerable<string> selected)
    {
        var chosen = Clean(selected).Where(t => Defaults.Contains(t, StringComparer.OrdinalIgnoreCase)).ToArray();
        // An internal standard override keeps background genres from undoing a deliberate removal.
        return Clean(original.Where(t => !Functional(t)).Concat(chosen)
            .Concat(chosen.Any(t => t is "kids" or "sports" or "movies") ? [] : new[] { "guide:television" }));
    }
    public static string[] ForStorage(IEnumerable<string> tags, bool movie = false)
    {
        var source = Clean(tags);
        var visible = Visible(source, movie);
        var metadata = source.Where(t => !Functional(t) && !Retired(t));
        return Clean(metadata.Concat(visible).Concat(source.Contains("guide:television") && !visible.Any(t => t is "kids" or "movies" or "sports")
            ? new[] { "guide:television" } : []));
    }
    private static bool Retired(string tag) => tag.ToLowerInvariant() is
        "marathon-eligible" or "sequential-playback" or "cartoon" or "cartoon-commercial" or "sports-commercial"
        or "movie-promo" or "2000s-general" or "late-night" ||
        new[] { "custom:", "block-size:", "audio-language-preference:", "scheduling-mode:", "channel:", "playback-mode:" }
            .Any(prefix => tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
