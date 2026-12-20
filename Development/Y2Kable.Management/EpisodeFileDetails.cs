using System.Text.RegularExpressions;

namespace Y2Kable.AdminTools;

public sealed record EpisodeFileDetails(int? Season, int? Episode, string? Title, string? Show)
{
    // Four digits are allowed only in explicit episode forms. Unmarked years stay years.
    internal static readonly Regex ExplicitNumber = new(@"(?ix)(?<![\p{L}\d])(?:
        s(?<season>[0-9]{1,3})[\s._-]*e[\s._-]*(?<ep>[0-9]{1,4}) |
        (?<season>[0-9]{1,2})x(?<ep>[0-9]{1,4}) |
        (?:season[\s._-]*(?<season>[0-9]{1,3})[\s._-]*)?(?:episode|ep|e)[\s._-]*(?<ep>[0-9]{1,4})
        )(?!\d)", RegexOptions.CultureInvariant);

    public static int? FolderSeason(string folder)
    {
        var match=Regex.Match(folder,@"(?i)^(?:season[ ._-]*|s)(\d{1,3})(?:\s*[([]\d+\s*[-–]\s*\d+[)\]])?$");
        return match.Success ? int.Parse(match.Groups[1].Value) : null;
    }
    public static EpisodeFileDetails Read(string filename,string show)
    {
        var stem=Y2Kable.Core.ProgramTitlePresentation.FromVideoFilename(filename);
        var clean=Clean(stem);
        var match=ExplicitNumber.Match(clean);
        if(!match.Success)match=Regex.Match(clean,@"(?i)^(?<show>.+?)\s+-\s*(?<ep>\d{1,3})(?=\s|$)");
        if(!match.Success)match=Regex.Match(clean,@"^(?<ep>\d{1,3})(?:\s*[- .]\s*|$)");
        int? season=null,episode=null;string? detectedShow=null;
        string title;
        if(match.Success)
        {
            if(match.Groups["season"].Success)season=int.Parse(match.Groups["season"].Value);
            episode=int.Parse(match.Groups["ep"].Value);
            var prefixText = match.Groups["show"].Success ? match.Groups["show"].Value : clean[..match.Index];
            detectedShow=ProgramImportService.CleanTitleAnnotations(prefixText.Trim(' ','-'));
            title=clean[(match.Index+match.Length)..].Trim(' ','-');
        }
        else
        {
            title=clean;
            var suffix=Regex.Match(title,@"(?<=\p{L})(?<ep>0\d{1,3})$");
            if(suffix.Success){episode=int.Parse(suffix.Groups["ep"].Value);title=title[..suffix.Index];}
        }
        if(episode==0)episode=null;
        var prefix=Clean(show);
        if(prefix.Length>0)
            title=Regex.Replace(title,@"^"+Regex.Escape(prefix)+@"(?:\s*[-:]*\s*)(?=\b|$)","",RegexOptions.IgnoreCase).Trim();
        if (string.Equals(title, prefix, StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(title, @"^\d+$") ||
            (!match.Success && Regex.IsMatch(title, @"^(?:\((?:19|20)\d{2}\)|\[(?:19|20)\d{2}\])$")))
            title = "";
        return new(season,episode,string.IsNullOrWhiteSpace(title)?null:title,string.IsNullOrWhiteSpace(detectedShow)?null:detectedShow);
    }
    public static string Clean(string value)
    {
        value=Regex.Replace(value,@"(?i)(?:https?://|www\.)\S+|\b[\p{L}\d-]+\.(?:com|net|org|tv|to|ru|me|io)\b(?:/\S*)?", " ");
        value=ProgramImportService.CleanEpisodeAnnotations(value);
        value=Regex.Replace(value,@"(?i)(?:^|[_ .-]+)(?:\d+(?:\.\d+)?x[_ .-]+\d{3,4}x\d{3,4}|\d{3,4}x\d{3,4}|(?:480|576|720|1080|2160)[pi]|x26[45]|h[ .]?26[45]|hevc|avc|web[ ._-]?(?:rip|dl)|hdtv|bdrip|blu[ ._-]?ray|dvdrip|aac|flac)(?![\p{L}\d]).*$", " ");
        value=Regex.Replace(value,@"[._]+"," ");
        value=Regex.Replace(value,@"[\p{Cc}]"," ");
        return Regex.Replace(value,@"\s+"," ").Trim(' ','-');
    }
}
