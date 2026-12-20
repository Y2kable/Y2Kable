using System.Text.Json.Nodes;
namespace Y2Kable.Core;

public sealed record TimedCommercialBreaks(int? SportsMinutes = null, int? MovieMinutes = null)
{
    public bool Enabled => SportsMinutes is not null || MovieMinutes is not null;
    public static readonly int[] Intervals = [15,20,30,45,60];
    public void Validate() { if(new[]{SportsMinutes,MovieMinutes}.Any(n=>n is not null && !Intervals.Contains(n.Value)))throw new ArgumentException("Choose a supported timed-break interval."); }
    public double? Interval(bool movie,IEnumerable<string> tags)
    {
        var all=tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var minutes=movie || all.Contains("movies") || all.Contains("guide:movie") ? MovieMinutes :
            all.Contains("sports") || all.Contains("guide:sports") || all.Contains("genre:Sports") ? SportsMinutes : null;
        return minutes*60000d;
    }
}

// One schedule representation for ordinary, daily and event programming. Every
// content segment carries an exact source offset; clients never run private ad timers.
public static class ProgramBreakSegments
{
    public static JsonObject[] Build(JsonObject source, CommercialBreakPicker? picker, TimeSpan start,
        double spare, bool movie, IEnumerable<string> tags, Func<double,bool>? acceptExtra=null, bool legacyMidroll=true, DateTime? scheduledStart=null)
    {
        var duration=ClockScheduleStore.Duration(source);
        if(picker is null || source["type"]?.ToString()!="content" || source.ContainsKey("startOffsetMs") || !double.IsFinite(duration) || duration<=0)
            return [(JsonObject)source.DeepClone()];
        var interval=picker.Timed.Interval(movie,tags);
        var regularCuts=interval is >0 ? Enumerable.Range(1,(int)Math.Min(10000,Math.Floor(duration/interval.Value))).Select(i=>i*interval.Value).Where(t=>t<duration-60000).ToArray() :
            legacyMidroll && picker.Midroll ? new[]{duration/2} : [];
        var selected=new List<double>();
        var edge=Math.Min(60000,duration*.1);
        if(picker.UseDetectedBreaks && source["id"]?.ToString() is {} id)
            foreach(var cut in (picker.DetectedBreakPositions?.Invoke(id)??[]).Order())
                if(double.IsFinite(cut)&&cut>=edge&&cut<=duration-edge&&selected.All(t=>Math.Abs(t-cut)>=30000)&&selected.Count<32)selected.Add(cut);
        foreach(var cut in regularCuts)if(selected.All(t=>Math.Abs(t-cut)>=30000))selected.Add(cut);
        var cuts=selected.Order().ToArray();
        var nodes=new List<JsonObject>();double offset=0,extra=0;
        foreach(var cut in cuts)
        {
            var ads=scheduledStart is {} date ? picker.PickBreak(date.AddMilliseconds(cut+extra),Math.Max(0,spare-extra),n=>acceptExtra?.Invoke(extra+n)??true) : picker.PickBreak(TimeSpan.FromMilliseconds((start.TotalMilliseconds+cut+extra)%86400000),Math.Max(0,spare-extra),n=>acceptExtra?.Invoke(extra+n)??true);
            if(ads.Length==0)continue;
            AddContent(cut-offset,offset);
            foreach(var ad in ads){nodes.Add(new(){["type"]="filler",["id"]=ad.TunarrId,["duration"]=ad.DurationMs,["fillerListId"]=picker.GroupId,["fillerType"]="mid"});extra+=ad.DurationMs;}
            offset=cut;
        }
        if(nodes.Count==0)return [(JsonObject)source.DeepClone()];
        AddContent(duration-offset,offset);return nodes.ToArray();
        void AddContent(double length,double position){var n=(JsonObject)source.DeepClone();n.Remove("durationMs");n["duration"]=length;n["startOffsetMs"]=position;nodes.Add(n);}
    }
}
