using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal static class DaypartRotationPlanner
{
    private const double DayMs=86400000;
    internal const int HorizonDays = 14;
    internal static JsonArray Build(JsonArray rotation, IReadOnlyDictionary<string,int> masks, TimeSpan anchor, int days=HorizonDays,
        IReadOnlyDictionary<string,int>? groupWeights=null, Random? random=null, IReadOnlyDictionary<string,string>? modes=null,
        IReadOnlyDictionary<string,ChannelAssignment>? assignments=null, IReadOnlyDictionary<string,DaypartFrequencies>? groupFrequencies=null,
        CommercialBreakPicker? commercials=null, ChannelBranding? branding=null,
        SchedulerPlaybook? playbook=null, string? channelId=null, IReadOnlyDictionary<string,string>? groupPrograms=null,
        EventReservation[]? reservations=null, JsonArray? prefix=null, DateTimeOffset? scheduleOrigin=null, EventReservation[]? pastEvents=null,
        IReadOnlyDictionary<string,ProgramItemKind>? itemKinds=null, IReadOnlyDictionary<string,double>? repeatHistory=null, IReadOnlyDictionary<string,string[]>? seasonalTags=null, SeasonalCalendar? seasons=null)
    {
        if(days<1 || days>366)throw new ArgumentOutOfRangeException(nameof(days));
        random ??= Random.Shared;
        var bumpers = new ProgramBumperPlanner(branding, random);
        // The ordinary planner stamps each indivisible turn; placement expansion keeps that stamp.
        var turns=rotation.OfType<JsonObject>().GroupBy(n=>n["_turn"]!.GetValue<int>()).Select(g=>g.ToArray()).ToArray();
        var total=days*DayMs;
        var spacing=itemKinds is null ? null : new FileRepeatSpacing(itemKinds,total,repeatHistory);
        var durations=turns.Select(t=>t.Sum(ClockScheduleStore.Duration)).ToArray();
        var allowed=turns.Select(t=>StartIntervals(t,masks,assignments)).ToArray();
        var order=turns.Select(t=>t[0]["_group"]!.GetValue<string>()).ToArray();
        var queues=Enumerable.Range(0,turns.Length).GroupBy(i=>order[i]).ToDictionary(g=>g.Key,g=>g.ToArray());
        var positions=queues.Keys.ToDictionary(k=>k,_=>0);
        var continuityQueues = new Dictionary<string,int[]>();
        var continuityPositions = new Dictionary<string,int>();
        string? ContinuityKey(string group, int block)
        {
            if(playbook is null || channelId is null)return null;
            var rule=playbook.Resolve(groupPrograms?.GetValueOrDefault(group) ?? group,channelId,block);
            return (rule?.InOrder ?? playbook.DefaultContinuity) ? group+"|"+(rule?.Id ?? "default") : null;
        }
        (int[] Queue,int Position,string? Key) QueueAt(string group,int block)
        {
            var key=ContinuityKey(group,block);
            if(key is null)return(queues[group],positions[group],null);
            if(!continuityQueues.TryGetValue(key,out var ordered))
            {
                ordered=queues[group].OrderBy(i=>turns[i].Select(n=>n["_sequence"]?.GetValue<int>()).FirstOrDefault(n=>n.HasValue) ?? i).ToArray();
                continuityQueues[key]=ordered;continuityPositions[key]=random.Next(ordered.Length);
            }
            return(ordered,continuityPositions[key],key);
        }
        var weights=queues.Keys.ToDictionary(k=>k,k=>groupWeights?.GetValueOrDefault(k,50) ?? 50);
        if(weights.Values.Any(w=>!FrequencyChoice.All.Any(c=>c.Value==w)))throw new InvalidDataException("Choose a supported Frequency/priority.");
        if(assignments?.Values.Any(a=>!a.EffectiveTimeBlockFrequencies.Valid)==true || groupFrequencies?.Values.Any(f=>!f.Valid)==true)
            throw new InvalidDataException("Choose a supported time-block frequency.");
        bool FullyExcluded(JsonObject[] turn) => turn.Any(n=>assignments?.GetValueOrDefault(n["id"]!.GetValue<string>()) is {} a &&
            new[]{1,2,4,8,16}.All(flag=>a.FrequencyAt(flag)==0));
        for(var i=0;i<turns.Length;i++)
            if(durations[i]<=0 || durations[i]>total || !double.IsFinite(durations[i]) || (allowed[i].Count==0 && !FullyExcluded(turns[i])))
                throw new InvalidDataException("An episode pair or placed movie has conflicting start-time restrictions. Select more time blocks or change its placement.");
        var result=new JsonArray();double elapsed=0;
        // Event-day repeat avoidance is temporary eligibility, never an edit to saved weights.
        var blackouts=(reservations ?? []).Concat(pastEvents ?? []).Where(e=>e.SuppressedIds.Length>0).Select(e=>
        {
            var dayStart=scheduleOrigin is {} origin ?
                (new DateTimeOffset(origin.AddMilliseconds(e.Start).LocalDateTime.Date,TimeZoneInfo.Local.GetUtcOffset(origin.AddMilliseconds(e.Start).LocalDateTime.Date))-origin).TotalMilliseconds :
                Math.Floor((anchor.TotalMilliseconds+e.Start)/DayMs)*DayMs-anchor.TotalMilliseconds;
            var last=scheduleOrigin is {} origin2 ?
                (new DateTimeOffset(origin2.AddMilliseconds(e.End-.001).LocalDateTime.Date.AddDays(1),TimeZoneInfo.Local.GetUtcOffset(origin2.AddMilliseconds(e.End-.001).LocalDateTime.Date.AddDays(1)))-origin2).TotalMilliseconds :
                (Math.Floor((anchor.TotalMilliseconds+e.End-.001)/DayMs)+1)*DayMs-anchor.TotalMilliseconds;
            return(Start:dayStart,End:last,Ids:e.SuppressedIds.ToHashSet());
        }).ToArray();
        bool SeasonBlocked(int turn) { double offset=elapsed; foreach(var n in turns[turn]) { var at=(scheduleOrigin??DateTimeOffset.Now).AddMilliseconds(offset).LocalDateTime; if(seasons is not null && !seasons.Allows(seasonalTags?.GetValueOrDefault(n["id"]!.GetValue<string>())??[],at))return true;offset+=ClockScheduleStore.Duration(n); }return false;}
        bool EventDayBlocked(int turn) => SeasonBlocked(turn) || blackouts.Any(b=>elapsed<b.End && elapsed+durations[turn]>b.Start && turns[turn].Any(n=>n["id"] is not null && b.Ids.Contains(n["id"]!.GetValue<string>())));
        ScheduledChannelBug? NetworkAt(double position) => branding?.Scheduled.FirstOrDefault(n =>
            (n.Blocks & DaypartPolicy.At(TimeSpan.FromMilliseconds(((anchor.TotalMilliseconds+position)%DayMs+DayMs)%DayMs))) != 0);
        double WithIntros(IEnumerable<JsonObject> nodes, double at, bool checkEligibility=false)
        {
            var start=at;
            foreach(var node in nodes) {
                var id=node["id"]!.GetValue<string>();var assignment=assignments?.GetValueOrDefault(id);
                var clockAt=TimeSpan.FromMilliseconds((anchor.TotalMilliseconds+at)%DayMs);
                var intro=bumpers.Resolve(node,assignment,clockAt);
                at+=intro?.DurationMs??0;
                if(checkEligibility) {
                    var flag=DaypartPolicy.At(TimeSpan.FromMilliseconds((anchor.TotalMilliseconds+at)%DayMs));
                    if(assignment is not null ? assignment.FrequencyAt(flag)<=0 : (DaypartPolicy.Effective(masks[id])&flag)==0)return double.PositiveInfinity;
                    if(seasons is not null&&!seasons.Allows(seasonalTags?.GetValueOrDefault(id)??[],(scheduleOrigin??DateTimeOffset.Now).AddMilliseconds(at).LocalDateTime))return double.PositiveInfinity;
                }
                at+=ClockScheduleStore.Duration(node);
            }
            return at-start;
        }
        var activeNetwork=NetworkAt(-1);
        if(commercials is not null)commercials.AiringNetworkBlocks=activeNetwork?.Blocks??0;
        void Add(JsonObject node, bool bumper=false)
        {
            spacing?.Remember(node,elapsed);
            if(branding is not null && !node.ContainsKey("_networkAsset")) { node["_networkAsset"]=activeNetwork?.Asset; node["_networkBumper"]=bumper || node["_networkBumper"]?.GetValue<bool>()==true; node["_networkKey"]=activeNetwork?.Key; }
            result.Add(node);
        }
        void AddBetweenTurnCommercial(double limit)
        {
            // A takeover's opening bumper occupies the outgoing program's break.
            if(commercials is null || !commercials.UseBetween || NetworkAt(elapsed) is {OpeningBumper:not null} nextNetwork && nextNetwork.Key!=activeNetwork?.Key)return;
            var adverts=commercials.PickBreak((scheduleOrigin??new DateTimeOffset(DateTime.Today.Add(anchor))).AddMilliseconds(elapsed).LocalDateTime,limit-elapsed);
            foreach(var advert in adverts)
            {
                Add(new JsonObject{["type"]="content",["id"]=advert.TunarrId,["duration"]=advert.DurationMs});
                elapsed+=advert.DurationMs;
            }
        }
        if(prefix is not null)foreach(var item in prefix.OfType<JsonObject>()) { Add((JsonObject)item.DeepClone());elapsed+=ClockScheduleStore.Duration(item); }
        if(commercials is not null && prefix?.LastOrDefault() is JsonObject last && last.ContainsKey("_networkKey"))
            commercials.AiringNetworkBlocks=branding?.Scheduled.FirstOrDefault(n=>n.Key==last["_networkKey"]?.ToString())?.Blocks??0;
        // Preserving the current broadcast must preserve its opportunity for a
        // break too. It bypasses the ordinary turn loop below. Do not duplicate an
        // already-playing ad/bumper or shift a fixed event at this boundary.
        if(prefix?.LastOrDefault() is JsonObject tail && tail["type"]?.ToString()=="content" &&
            tail["id"]?.ToString() is {} tailId && commercials is not null && !commercials.IsCommercial(tailId) &&
            tail["_networkBumper"]?.GetValue<bool>()!=true &&
            branding?.Scheduled.Any(n=>n.OpeningBumper?.TunarrId==tailId)!=true &&
            reservations?.Any(e=>Math.Abs(e.Start-elapsed)<.01)!=true)
        {
            var limit=reservations?.Where(e=>e.Start>elapsed+.01).Select(e=>e.Start).DefaultIfEmpty(total).Min() ?? total;
            AddBetweenTurnCommercial(Math.Min(total,limit));
        }
        while(elapsed<total-0.0001)
        {
            var reservation=reservations?.FirstOrDefault(e=>Math.Abs(e.Start-elapsed)<.01);
            var limit=reservations?.Where(e=>e.Start>elapsed+.01).Select(e=>e.Start).DefaultIfEmpty(total).Min() ?? total;
            if(reservation is not null)
            {
                // A fixed event owns its start; a network bumper cannot push it later.
                activeNetwork=NetworkAt(elapsed);
                if(commercials is not null)commercials.AiringNetworkBlocks=activeNetwork?.Blocks??0;
                foreach(var item in reservation.Content) { Add((JsonObject)item.DeepClone()); elapsed+=ClockScheduleStore.Duration(item); }
                if(Math.Abs(elapsed-reservation.End)>.1)throw new InvalidDataException("Event duration does not match its reservation.");
                if(reservation.Type=="daily")AddBetweenTurnCommercial(Math.Min(total,limit));
                continue;
            }
            // Commit branding only between whole turns, never in an outgoing episode/pair.
            var wantedNetwork=NetworkAt(elapsed);
            if(commercials is not null)commercials.AiringNetworkBlocks=wantedNetwork?.Blocks??0;
            if(wantedNetwork?.Key!=activeNetwork?.Key)
            {
                activeNetwork=wantedNetwork;
                if(activeNetwork?.OpeningBumper is {} intro && intro.DurationMs<=limit-elapsed)
                {
                    Add(new JsonObject{["type"]="content",["id"]=intro.TunarrId,["duration"]=intro.DurationMs},true);
                    elapsed+=intro.DurationMs;
                    // A very long bumper may cross another boundary; evaluate eligibility again.
                    continue;
                }
            }
            var clock=(anchor.TotalMilliseconds+elapsed)%DayMs;
            var block=DaypartPolicy.At(TimeSpan.FromMilliseconds(clock));
            int Weight(string group) => groupFrequencies?.GetValueOrDefault(group)?.At(block) ?? weights[group];
            bumpers.BeginTurn();
            var candidates=new List<(string Group,int Turn,int Skip,int Pick,int Rank)>();
            // Eligibility is checked before the weighted draw. Ineligible queues do not advance.
            // There are no daily resets, coverage minima, or mandatory alternation of shows.
            foreach(var (group,queue) in queues)
            {
                var selectedQueue=QueueAt(group,block);
                var skip=0;
                var i=selectedQueue.Queue[selectedQueue.Position%selectedQueue.Queue.Length];
                while(skip<selectedQueue.Queue.Length && EventDayBlocked(i)) {skip++;i=selectedQueue.Queue[(selectedQueue.Position+skip)%selectedQueue.Queue.Length];}
                if(skip>=selectedQueue.Queue.Length || Weight(group)<=0)continue;
                bool Fits(int turn)
                {
                    if (EventDayBlocked(turn) || !allowed[turn].Any(w=>clock>=w.Start && clock<w.End)) return false;
                    var length = WithIntros(turns[turn],elapsed,true);
                    return length <= limit-elapsed+.0001 && !blackouts.Any(b => elapsed < b.End && elapsed + length > b.Start &&
                        turns[turn].Any(n => b.Ids.Contains(n["id"]!.GetValue<string>())));
                }
                var pick=skip;
                var rank=Fits(i) ? spacing?.Rank(turns[i],elapsed) ?? 0 : int.MaxValue;
                // Random queues can reach a fresh file behind a cooling-down entry.
                // Swap only the chosen turn, retaining deferred files and weighted copies.
                // Sequential/continuity queues and episode pairs never get split/reordered.
                if(spacing is not null && selectedQueue.Key is null && modes?.GetValueOrDefault(group) is "random-single" or "random-pairs")
                    for(var offset=skip+1;offset<selectedQueue.Queue.Length && rank>0;offset++)
                    {
                        var next=selectedQueue.Queue[(selectedQueue.Position+offset)%selectedQueue.Queue.Length];
                        if(!Fits(next))continue;
                        var nextRank=spacing.Rank(turns[next],elapsed);
                        if(nextRank<rank || nextRank==2 && rank==2 && spacing.Latest(turns[next])<spacing.Latest(turns[i]))
                        {i=next;pick=offset;rank=nextRank;}
                    }
                if(rank<int.MaxValue)candidates.Add((group,i,skip,pick,rank));
            }
            // A gap before a fixed event or the end of the schedule can exclude longer episodes. Avoid
            // repeating a short special just to fill it.
            if(spacing is not null && candidates.Count>0 && candidates.All(c=>c.Rank==2) && queues.Keys.Any(group=>
            {
                if(Weight(group)<=0)return false;
                var q=QueueAt(group,block);
                var indices=q.Queue.Skip(q.Position%q.Queue.Length).Concat(q.Queue.Take(q.Position%q.Queue.Length));
                if(q.Key is not null || modes?.GetValueOrDefault(group) is not ("random-single" or "random-pairs"))
                    indices=indices.SkipWhile(EventDayBlocked).Take(1);
                return indices.Any(i=>!EventDayBlocked(i) && allowed[i].Any(w=>clock>=w.Start && clock<w.End) &&
                    turns[i].All(n=>itemKinds!.GetValueOrDefault(n["id"]!.GetValue<string>())==ProgramItemKind.Episode));
            }))candidates.Clear();
            if(candidates.Count>0)
            {
                var bestRank=candidates.Min(c=>c.Rank);
                candidates.RemoveAll(c=>c.Rank!=bestRank);
                // Only a true shortage with no eligible episode permits feature repeats.
                // In that last resort reuse the least recently played feature first.
                if(bestRank==2 && spacing is not null)
                {
                    var oldest=candidates.Min(c=>spacing.Latest(turns[c.Turn]));
                    candidates.RemoveAll(c=>spacing.Latest(turns[c.Turn])>oldest);
                }
                var draw=random.NextDouble()*candidates.Sum(c=>Weight(c.Group));
                var choice=candidates[^1];
                foreach(var candidate in candidates) { draw-=Weight(candidate.Group);if(draw<0){choice=candidate;break;} }
                var selected=choice.Turn;
                var committedQueue=QueueAt(choice.Group,block);
                if(choice.Pick!=choice.Skip)
                {
                    var head=(committedQueue.Position+choice.Skip)%committedQueue.Queue.Length;
                    var picked=(committedQueue.Position+choice.Pick)%committedQueue.Queue.Length;
                    (committedQueue.Queue[head],committedQueue.Queue[picked])=(committedQueue.Queue[picked],committedQueue.Queue[head]);
                }
                var turn=turns[selected];
                for(var part=0;part<turn.Length;part++)
                {
                    var node=turn[part];var length=ClockScheduleStore.Duration(node);
                    var copy=(JsonObject)node.DeepClone();copy.Remove("_turn");copy.Remove("_group");copy.Remove("_sequence");copy.Remove("durationMs");copy["duration"]=length;
                    // Reserve every remaining file before choosing a break. Never let an ad
                    // push a paired/placed file into a forbidden block or a fixed event.
                    bool ShiftAllowed(double breakDuration)
                    {
                        var at=elapsed+length+breakDuration;
                        for(var next=part+1;next<turn.Length;next++)
                        {
                            var id=turn[next]["id"]!.GetValue<string>();
                            var flag=DaypartPolicy.At(TimeSpan.FromMilliseconds((anchor.TotalMilliseconds+at)%DayMs));
                            if(assignments?.GetValueOrDefault(id) is {} a ? a.FrequencyAt(flag)<=0 : (DaypartPolicy.Effective(masks[id])&flag)==0)return false;
                            if(seasons is not null&&!seasons.Allows(seasonalTags?.GetValueOrDefault(id)??[],(scheduleOrigin??DateTimeOffset.Now).AddMilliseconds(at).LocalDateTime))return false;
                            at+=WithIntros(new[]{turn[next]},at,true);
                            if(!double.IsFinite(at))return false;
                        }
                        return at<=limit+.001 && !blackouts.Any(b=>elapsed<b.End&&at>b.Start&&turn.Skip(part).Any(n=>b.Ids.Contains(n["id"]!.GetValue<string>())));
                    }
                    var intro=bumpers.Resolve(node,assignments?.GetValueOrDefault(node["id"]!.GetValue<string>()),TimeSpan.FromMilliseconds((anchor.TotalMilliseconds+elapsed)%DayMs));
                    var future=WithIntros(turn.Skip(part+1),elapsed+length+(intro?.DurationMs??0));
                    var spare=limit-elapsed-length-future;
                    var segments=ProgramBumperPlanner.Build(copy,commercials,TimeSpan.FromMilliseconds((anchor.TotalMilliseconds+elapsed)%DayMs),spare,
                        itemKinds?.GetValueOrDefault(node["id"]!.GetValue<string>())==ProgramItemKind.Movie,
                        seasonalTags?.GetValueOrDefault(node["id"]!.GetValue<string>())??[],ShiftAllowed,intro,scheduledStart:(scheduleOrigin??new DateTimeOffset(DateTime.Today.Add(anchor))).AddMilliseconds(elapsed).LocalDateTime);
                    foreach(var segment in segments){Add(segment);elapsed+=ClockScheduleStore.Duration(segment);}
                }
                if(committedQueue.Key is {} continuityKey)continuityPositions[continuityKey]+=choice.Skip+1;
                else positions[choice.Group]+=choice.Skip+1;
                // Insert only after an indivisible ordered/paired/placed turn. The next draw
                // uses the shifted clock, so programme time-block restrictions still hold.
                AddBetweenTurnCommercial(limit);
                if(committedQueue.Key is null && positions[choice.Group]%queues[choice.Group].Length==0 && modes?.GetValueOrDefault(choice.Group) is "random-single" or "random-pairs")random.Shuffle(queues[choice.Group]);
            }
            else
            {
                var next=allowed.SelectMany(w=>w).Select(w=>w.Start).Where(t=>t>clock+0.0001).Concat(new[]{5d,10d,16d,21d,24d}.Select(h=>h*3600000).Where(t=>t>clock+0.0001)).DefaultIfEmpty(DayMs).Min();
                var gap=Math.Min(next-clock,limit-elapsed);
                Add(new JsonObject{["type"]="flex",["duration"]=gap});elapsed+=gap;
            }
            if(result.Count>50000)throw new InvalidDataException("The timed schedule exceeds 50,000 entries. Use longer program blocks or fewer short clips.");
        }
        return result;
    }
    private sealed record Interval(double Start,double End);
    private static List<Interval> StartIntervals(JsonObject[] turn,IReadOnlyDictionary<string,int> masks, IReadOnlyDictionary<string,ChannelAssignment>? assignments)
    {
        var result=new List<Interval>{new(0,DayMs)};double offset=0;
        foreach(var node in turn)
        {
            var ranges=new List<Interval>();
            foreach(var (start,end,flag) in new[]{(0d,5d,16),(5d,10d,1),(10d,16d,2),(16d,21d,4),(21d,24d,8)})
            {
                var id=node["id"]!.GetValue<string>();
                var eligible=assignments?.GetValueOrDefault(id) is {} assignment
                    ? assignment.FrequencyAt(flag)>0 : (DaypartPolicy.Effective(masks[id]) & flag)!=0;
                if(!eligible)continue;
                var shifted=(start*3600000-offset)%DayMs;if(shifted<0)shifted+=DayMs;
                var finish=shifted+(end-start)*3600000;
                ranges.Add(new(shifted,Math.Min(DayMs,finish)));
                if(finish>DayMs)ranges.Add(new(0,finish-DayMs));
            }
            result=result.SelectMany(a=>ranges.Select(b=>new Interval(Math.Max(a.Start,b.Start),Math.Min(a.End,b.End)))).Where(w=>w.End>w.Start).ToList();
            offset+=ClockScheduleStore.Duration(node);
        }
        return result;
    }
}
