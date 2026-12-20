using System.Globalization;
namespace Y2Kable.Core;

// VLC's HLS time is relative to the first playlist it opens. Preserve that
// origin across sliding-window refreshes; pause and rewind use player time.
public static class HlsProgramClock
{
    public static DateTimeOffset? Origin(string playlist)
    {
        double elapsed=0;
        double? duration=null;
        foreach(var line in playlist.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            if(line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:") && DateTimeOffset.TryParse(line[25..],CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                return time.AddSeconds(-elapsed);
            if(line.StartsWith("#EXTINF:") && double.TryParse(line[8..].Split(',')[0],CultureInfo.InvariantCulture,out var value)) duration=value;
            else if(!line.StartsWith('#') && duration is {} d){elapsed+=d;duration=null;}
        }
        return null;
    }
}
