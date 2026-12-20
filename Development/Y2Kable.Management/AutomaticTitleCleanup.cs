using System.Text.RegularExpressions;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    // Episode titles can legitimately contain "(1)", "(Part 2)" or a full subtitle.
    // Remove only recognized metadata, keeping show/folder year cleanup separate.
    private static readonly Regex ReleaseAnnotation = new(@"(?ix)^(?:
        (?:tvdb|tmdb|imdb|tvmaze|anidb)(?:id)?[\s:#=-]*(?:tt)?[0-9]+|[0-9a-f]{8}|
        (?:
            (?:480|576|720|1080|2160)[ip]|[0-9]{3,4}x[0-9]{3,4}|[48]k|[0-9]{1,2}bit|
            x26[45]|h[. ]?26[45]|hevc|avc|web[ ._-]?(?:rip|dl)|hdtv|bdrip|blu[ ._-]?ray|dvd(?:rip)?|
            aac|flac|ac3|dts|ddp?|[257]\.1|dual[ ._-]?audio|remux|repack|proper|[\s.,+_/-]
        )+
        )$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    internal static string CleanEpisodeAnnotations(string value)
    {
        return Regex.Replace(value, @"\([^()]*\)|\[[^\[\]]*\]", group =>
        {
            var text = group.Value[1..^1].Trim();
            return text.Length == 0 || ReleaseAnnotation.IsMatch(text) ? " " : group.Value;
        });
    }

    internal static string CleanAutomaticEpisodeTitle(string value, string show)
    {
        value = CleanEpisodeAnnotations(value);
        // Remove numbering labels, not meaningful title numbers such as Part 2 or 2001.
        value = Regex.Replace(value, @"(?ix)\([^)]*\)|\[[^\]]*\]|(?<![\p{L}\d])(?:
            s\d{1,3}[\s._-]*e\d{1,4}(?:[\s._-]*e\d{1,4})* |
            \d{1,2}x\d{1,4} |
            season[\s._-]*\d{1,3}[\s._-]*episode[\s._-]*\d{1,4} |
            (?:episode|ep|e)[\s._-]*\d{1,4}
            )(?!\d)", match => match.Value[0] is '(' or '[' ? match.Value : " ");
        value = Regex.Replace(value, @"\s+", " ").Trim(' ', '-', '_', '.', ':');
        var cleanShow = CleanTitleAnnotations(show);
        if (cleanShow.Length > 0)
        {
            // Permit filename separators in a show prefix, without rewriting
            // punctuation elsewhere in a title provided by real metadata.
            var prefix = string.Join(@"[\s._]+", cleanShow.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            value = Regex.Replace(value, "^" + prefix + @"(?=$|[\s._:–—-])[\s._:–—-]*", "", RegexOptions.IgnoreCase);
        }
        value = value.Trim(' ', '-', '_', '.', ':');
        return string.IsNullOrWhiteSpace(value) ? cleanShow : value;
    }
}
