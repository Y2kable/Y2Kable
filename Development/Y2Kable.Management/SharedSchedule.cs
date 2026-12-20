using System.Text.Json.Nodes;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
internal static class SharedSchedule{
 internal static (JsonArray Lineup,EventReservation[] Events,DailyPlan? Daily) Generate(string channel,DateTimeOffset origin,DateTimeOffset? clockOrigin,TimeSpan anchor,JsonArray rotation,IReadOnlyList<RotationMember> members,EventMedia[] media,IReadOnlyDictionary<string,string> groups,SchedulerPlaybook? book,AutomaticEventSlot[] slots,DatedSchedule? dated,DailyScheduleState? priorDaily,CommercialBreakPicker picker,ChannelBranding? branding,Random random,bool limited=false,IReadOnlyDictionary<string,double[]>? remoteBreaks=null){
 var byId=media.ToDictionary(m=>m.Id);
 var breaks=picker.UseDetectedBreaks ? media.Where(m=>m.File.Kind==ProgramItemKind.Episode).ToDictionary(m=>m.Id,m=>remoteBreaks?.GetValueOrDefault(m.Id)??NaturalBreakMetadata.Load(m.File.FullPath)?.Suitable()??[]) : new Dictionary<string,double[]>();
 picker.DetectedBreakPositions=id=>breaks.GetValueOrDefault(id)??[];
        var events=book is null||clockOrigin is null?[]:EventReservationPlanner.Build(book,channel,origin,14d*86400000,media,random,dated?.ProtectedUntil??0,rotation,automaticSlots:slots,skipUnavailable:limited);
        events=TimedEventBreakPlanner.Apply(events,media,picker,origin,14d*86400000,branding);
        var daily=book is null||clockOrigin is null?null:DailyReservationPlanner.Build(book,channel,origin,14d*86400000,dated?.ProtectedUntil??0,media,events,dated?.Daily??priorDaily,picker,branding:branding);
        if(daily is not null){events=daily.Events;if(limited&&priorDaily!=null)foreach(var entry in priorDaily.Progress)daily.State.Progress.TryAdd(entry.Key,entry.Value);}
        var lineup=DaypartRotationPlanner.Build(rotation,members.ToDictionary(m=>m.Id,m=>m.TimeOfDay),anchor,
            seasons:new SeasonalCalendarStore().Load(),groupFrequencies:members.GroupBy(m=>m.Group).ToDictionary(g=>g.Key,g=>byId[g.First().Id].Assignment.EffectiveTimeBlockFrequencies),groupWeights:members.GroupBy(m=>m.Group).ToDictionary(g=>g.Key,g=>g.First().Frequency),random:random,
            modes:members.GroupBy(m=>m.Group).ToDictionary(g=>g.Key,g=>g.First().Mode),assignments:members.ToDictionary(m=>m.Id,m=>byId[m.Id].Assignment),commercials:picker,branding:branding,scheduleOrigin:clockOrigin,itemKinds:media.ToDictionary(m=>m.Id,m=>m.File.Kind),seasonalTags:media.ToDictionary(m=>m.Id,m=>m.File.EffectiveTags),prefix:dated?.Prefix,repeatHistory:dated?.RepeatHistory,
            playbook:book,channelId:channel,groupPrograms:groups,reservations:events.Concat(daily?.Reservations??[]).OrderBy(e=>e.Start).ToArray(),
            pastEvents:dated?.RecentEvents.Select(e=>new EventReservation(e.Id,"Recent event",e.Start-origin.ToUnixTimeMilliseconds(),e.End-origin.ToUnixTimeMilliseconds(),[]){SuppressedIds=e.SuppressedIds}).ToArray());
return(lineup,events,daily);
}}
