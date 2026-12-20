using System.Globalization;
using System.Text.Json;
namespace Y2Kable.Streaming;
internal static class ProducerPresentation
{
    private sealed record Transition(int Sequence,long ScheduledStart,long ScheduledEnd,string ProgramId);
    public static string Annotate(string playlist,string sidecar)
    {
        if(!File.Exists(sidecar))return playlist;
        Transition[] transitions;
        try{transitions=JsonSerializer.Deserialize<Transition[]>(File.ReadAllText(sidecar),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??[];}
        catch(Exception ex) when(ex is IOException or JsonException){return playlist;}
        var lines=playlist.Split('\n');double offset=0,duration=0;var offsets=new Dictionary<int,double>();
        foreach(var line in lines){if(line.StartsWith("#EXTINF:"))duration=double.Parse(line[8..].Split(',')[0],CultureInfo.InvariantCulture)*1000;else if(System.Text.RegularExpressions.Regex.Match(line,@"data(\d+)\.ts\s*$") is {Success:true} m){offsets[int.Parse(m.Groups[1].Value)]=offset;offset+=duration;}}
        var epochLine=lines.FirstOrDefault(l=>l.StartsWith("#EXT-X-PROGRAM-DATE-TIME:"));
        DateTimeOffset? epoch=epochLine is not null&&DateTimeOffset.TryParse(epochLine[25..],out var e)?e:null;
        var output=new List<string>();offset=0;
        foreach(var line in lines)
        {
            if(line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:")&&epoch is {} start){output.Add("#EXT-X-PROGRAM-DATE-TIME:"+start.AddMilliseconds(offset).ToString("O"));continue;}
            if(line.StartsWith("#EXTINF:"))duration=double.Parse(line[8..].Split(',')[0],CultureInfo.InvariantCulture)*1000;
            if(System.Text.RegularExpressions.Regex.Match(line,@"data(\d+)\.ts\s*$") is {Success:true} m)
            {
                var seq=int.Parse(m.Groups[1].Value);var transition=transitions.LastOrDefault(t=>t.Sequence<=seq);
                if(transition is not null&&offsets.TryGetValue(transition.Sequence,out var first))output.Add($"#Y2KABLE-PRESENTATION:{(long)Math.Round(transition.ScheduledStart+offset-first)},{transition.ScheduledEnd},{transition.ProgramId}");
                offset+=duration;
            }
            output.Add(line);
        }
        return string.Join('\n',output);
    }
}
