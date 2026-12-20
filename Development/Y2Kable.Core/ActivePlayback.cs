using System.Text.Json;

namespace Y2Kable.Core;

public sealed record PlaybackProgram(string Key, string Id, string ShowName, string Title,
    string EpisodeCode, string? Description, long Start, long Stop)
{
    // Start includes the lead-in for Guide navigation. Keep the episode airtime for Info.
    public long? AirtimeStart { get; init; }
    public bool CropTo43 { get; init; }
    public bool UseItemTitle { get; init; }
}

public sealed record PlaybackSegment(string Key, string Id, string Kind, long Start, long Stop,
    double SourceOffsetMs, string? Path, string? ParentKey, string? NetworkKey)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FillerTitle { get; init; }
}

// Both identities travel together. A commercial changes Segment, not Parent.
public sealed record ActivePlaybackState(string ChannelId, string Revision, PlaybackSegment Segment,
    PlaybackProgram? Parent, long PresentationTime)
{
    public bool ShowBug => Segment.Kind == "program";
    public double SourcePositionMs => Segment.SourceOffsetMs + Math.Clamp(PresentationTime-Segment.Start,0,Segment.Stop-Segment.Start);
}

public sealed record PlaybackTimeline(string ChannelId, string Revision, long From, long To,
    PlaybackSegment[] Segments, PlaybackProgram[] Programs)
{
    public bool RequiresItemPlayback { get; init; }
    public ActivePlaybackState? At(long time)
    {
        int lo=0,hi=Segments.Length-1;
        while(lo<=hi){var mid=(lo+hi)/2;var s=Segments[mid];if(time<s.Start)hi=mid-1;else if(time>=s.Stop)lo=mid+1;else return new(ChannelId,Revision,s,Programs.FirstOrDefault(p=>p.Key==s.ParentKey),time);}
        return null;
    }

    public static PlaybackTimeline Build(string channelId,string revision,JsonElement channel,JsonElement programming,
        long from,long to,IReadOnlySet<string> commercials,IReadOnlySet<string> bumpers,NetworkSpan[]? networks=null)
    {
        var lineup=programming.GetProperty("lineup").EnumerateArray().ToArray();
        if(programming.TryGetProperty("totalPrograms",out var count)&&count.GetInt32()!=lineup.Length)throw new IOException("Incomplete channel lineup.");
        var duration=lineup.Select(i=>i.TryGetProperty("durationMs",out var d)?d.GetDouble():i.GetProperty("duration").GetDouble()).ToArray();
        if(duration.Any(d=>!double.IsFinite(d)||d<=0))throw new IOException("Invalid segment duration.");
        var total=duration.Sum();var origin=channel.GetProperty("startTime").GetDouble();
        if(total<=0)return new(channelId,revision,from,to,[],[]);
        var first=Math.Max(0,Math.Floor((from-origin)/total)-1);var segments=new List<PlaybackSegment>();var parents=new List<PlaybackProgram>();
        var raw=programming.GetProperty("programs");
        var firstCycle=origin+first*total;
        var cycle=firstCycle;
        for(;cycle<to;cycle+=total)
        {
            double relative=0,endOffset=0;PlaybackProgram? anchor=null;bool mayResume=false;int leading=segments.Count;
            for(int i=0;i<lineup.Length;i++)
            {
                var item=lineup[i];var start=(long)Math.Round(cycle+relative);var stop=(long)Math.Round(cycle+relative+duration[i]);
                var id=Text(item,"id")??"";var type=Text(item,"type");var net=networks?.FirstOrDefault(n=>relative>=n.StartMs&&relative<n.EndMs);
                var bumper=bumpers.Contains(id)||net?.Bumper==true;
                var filler=item.TryGetProperty("fillerConfig",out var fc);var mid=Text(item,"fillerType")=="mid"||(filler&&Text(fc,"fillerType")=="mid");
                var ad=!bumper&&(commercials.Contains(id)||type=="filler"||filler);
                var info=raw.TryGetProperty(id,out var record)&&record.TryGetProperty("program",out var p)?p:default;
                var offset=item.TryGetProperty("startOffsetMs",out var off)?off.GetDouble():0;
                var kind=bumper?"bumper":ad?"commercial":type=="content"&&info.ValueKind==JsonValueKind.Object?"program":"unavailable";
                if(kind=="program")
                {
                    if(anchor is not null&&mayResume&&id==anchor.Id&&offset>0&&Math.Abs(offset-endOffset)<1)
                    {
                        anchor=anchor with{Stop=stop};parents[^1]=anchor;
                    }
                    else
                    {
                        var title=Text(info,"title")??"";var show=info.TryGetProperty("show",out var sh)?Text(sh,"title")??title:title;
                        string code="";
                        if(info.TryGetProperty("season",out var sn)&&sn.TryGetProperty("index",out var si)&&info.TryGetProperty("episodeNumber",out var en)&&en.TryGetInt32(out var ep))code=$"S{si.GetInt32():00} E{ep:00}";
                        anchor=new(channelId+":"+start,id,show,title,code,Text(info,"summary"),start,stop);parents.Add(anchor);
                        // At the very beginning of a schedule there is no previous show.
                        // Associate leading interstitials with the first actual program.
                        for(int k=leading;k<segments.Count&&segments[k].ParentKey is null;k++)segments[k]=segments[k] with{ParentKey=anchor.Key};
                    }
                    endOffset=offset+duration[i];mayResume=true;
                }
                // Tunarr normalizes content entries and may omit filler annotations.
                // Matching source ID plus a contiguous, nonzero source offset is
                // the reliable indication that this is the same interrupted episode.
                var key=channelId+":"+start+":"+i;
                segments.Add(new(key,id,kind,start,stop,offset,info.ValueKind==JsonValueKind.Object?Text(info,"externalId"):null,anchor?.Key,net?.NetworkKey){FillerTitle=ad||bumper?Text(info,"title"):null});
                relative+=duration[i];
                // Include the remainder of a parent episode, even if the requested
                // window ends during its mid-roll. Full-cycle scan keeps ownership stable.
            }
        }
        // Presentation ownership follows the next program through a break. For a
        // split episode that next segment already has the same parent, preserving
        // mid-roll identity even when Tunarr strips filler annotations.
        PlaybackProgram? following=null;
        if (segments.Count > 0 && segments[^1].Kind != "program" && parents.Count > 0)
        {
            // The Tunarr lineup repeats. Use the next cycle even for a window wholly in its lead-in.
            var firstProgram = parents[0];
            long NextCycleTime(long time) => (long)Math.Round(cycle + (time - firstCycle));
            var nextStart = NextCycleTime(firstProgram.Start);
            following = firstProgram with { Key = channelId + ":" + nextStart, Start = nextStart, Stop = NextCycleTime(firstProgram.Stop) };
            parents.Add(following);
        }
        var byKey=parents.ToDictionary(p=>p.Key);
        for(int i=segments.Count-1;i>=0;i--)
        {
            var segment=segments[i];
            if(segment.Kind=="program")following=byKey[segment.ParentKey!];
            else segments[i]=segment with{ParentKey=following?.Key};
        }
        var starts=segments.Where(s=>s.ParentKey is not null).GroupBy(s=>s.ParentKey!).ToDictionary(g=>g.Key,g=>g.Min(s=>s.Start));
        parents=parents.Select(p=>starts.TryGetValue(p.Key,out var start)?p with{Start=Math.Min(p.Start,start), AirtimeStart=p.Start}:p).ToList();
        var visible=segments.Where(s=>s.Stop>from&&s.Start<to).ToArray();
        var keys=visible.Select(s=>s.ParentKey).ToHashSet();
        return new(channelId,revision,from,to,visible,parents.Where(p=>keys.Contains(p.Key)).ToArray());
    }
    private static string? Text(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
}
