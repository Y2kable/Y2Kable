using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal sealed record AutomaticEventSlot(string Id,string Channel,DateTime Start);

// A slot belongs to exactly one channel. Calendar-week identities keep partial
// channel rebuilds from drawing another independent event budget.
internal static class SharedAutomaticEvents
{
    internal static int Seed(string value)=>BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(value)),0);
    internal static AutomaticEventSlot[] Allocate(AutomaticEventSettings settings,IEnumerable<string> channels,DateTime first,DateTime last,IEnumerable<AutomaticEventSlot>? existing=null)
    {
        if(!settings.Enabled)return [];
        var roster=channels.Distinct().Where(settings.AllowsChannel).Order(StringComparer.Ordinal).ToArray();
        if(roster.Length==0)return [];
        var known=(existing??[]).GroupBy(s=>s.Id).ToDictionary(g=>g.Key,g=>g.First());
        var result=new List<AutomaticEventSlot>();
        var week=first.Date.AddDays(-((int)first.DayOfWeek+6)%7);
        var seedTag=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.ScheduleSeed)))[..16];
        for(;week<last;week=week.AddDays(7))
        {
            var weekKey=week.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
            string Id(int i)=>$"auto-shared-{seedTag}-{weekKey}-{i}";
            var retained=Enumerable.Range(0,settings.EventsPerWeek).Select(i=>known.GetValueOrDefault(Id(i))).OfType<AutomaticEventSlot>().ToArray();
            var assigned=new List<AutomaticEventSlot>(retained);
            for(int i=0;i<settings.EventsPerWeek;i++)
            {
                if(known.ContainsKey(Id(i)))continue;
                var options=roster.Select(channel=>
                {
                    var pref=settings.ChannelPreferences.FirstOrDefault(p=>p.Channel==channel);
                    var blocks=pref?.Blocks>0?pref.Blocks:settings.Blocks;
                    var days=pref?.Days>0?pref.Days:settings.Days;
                    var starts=EventReservationPlanner.StartChoices(new(){Flexible=true,Blocks=blocks,Days=days},week,week.AddDays(7))
                        .Where(t=>!TimeZoneInfo.Local.IsInvalidTime(t)&&!TimeZoneInfo.Local.IsAmbiguousTime(t)&&assigned.All(s=>Math.Abs((s.Start-t).TotalHours)>=6)).ToArray();
                    return (Channel:channel,Weight:settings.ChannelWeight(channel),Starts:starts);
                }).Where(o=>o.Starts.Length>0).ToArray();
                if(options.Length==0)break;
                // Spread highlights across the week before giving a date a second
                // event. Very frequent may need two on one day, subject to spacing.
                var freshDays=options.Select(o=>(o.Channel,o.Weight,Starts:o.Starts.Where(t=>assigned.All(s=>s.Start.Date!=t.Date)).ToArray())).Where(o=>o.Starts.Length>0).ToArray();
                if(freshDays.Length>0)options=freshDays;
                var random=new Random(Seed(Id(i)));var draw=random.NextDouble()*options.Sum(o=>o.Weight);var chosen=options[^1];
                foreach(var option in options){draw-=option.Weight;if(draw<0){chosen=option;break;}}
                assigned.Add(new(Id(i),chosen.Channel,chosen.Starts[random.Next(chosen.Starts.Length)]));
            }
            result.AddRange(assigned.Where(s=>s.Start>=first&&s.Start<last));
        }
        return result.OrderBy(s=>s.Start).ToArray();
    }
}
