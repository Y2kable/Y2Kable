namespace Y2Kable.Core;

// Presentation only. Collection/file identities still drive favorites and scheduling.
public static class ProgramTitlePresentation
{
    public static string FromVideoFilename(string filename) =>
        StripArchiveSuffix(Path.GetFileNameWithoutExtension(filename));

    public static string StripArchiveSuffix(string title) =>
        title.EndsWith(".ia", StringComparison.OrdinalIgnoreCase) ? title[..^3].TrimEnd() : title;

    public static bool UsesItemTitle(IEnumerable<string> tags, bool movie = false) => movie ||
        tags.Any(tag => tag.Equals("sports", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("movies", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("guide:sports", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("guide:movie", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("genre:Sports", StringComparison.OrdinalIgnoreCase));

    public static string Headline(string? collection, string? title, bool useItemTitle)
    {
        if (useItemTitle && !string.IsNullOrWhiteSpace(title)) return title;
        if (!string.IsNullOrWhiteSpace(collection)) return collection;
        return string.IsNullOrWhiteSpace(title) ? "Program" : title;
    }

    public static string Detail(string? title, bool useItemTitle) => useItemTitle ? "" : title ?? "";
}
