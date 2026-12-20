using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal sealed record EventMedia(string Id, string Program, ProgramCandidate File, double Duration, int Weight, ChannelAssignment Assignment)
{
    public string ScheduleMode { get; init; } = "random-single";
}
internal sealed record EventReservation(string Id, string Name, double Start, double End, JsonObject[] Content)
{
    public bool Automatic { get; init; }
    public string[] SuppressedIds { get; init; } = [];
    public string Type { get; init; } = "";
    public string[] ItemIds { get; init; } = [];
    public double[]? DisplayDurations { get; init; }
}
internal static class EventReservationPlanner
{
    internal static EventReservation[] Build(SchedulerPlaybook book, string channel, DateTimeOffset origin, double horizon,
        IReadOnlyList<EventMedia> media, Random random, double protectedUntil = 0, JsonArray? turns = null, int channelCount = 1, IReadOnlyList<AutomaticEventSlot>? automaticSlots=null,bool skipUnavailable=false)
    {
        book.Validate();
        var seasons=new SeasonalCalendarStore().Load();
        bool SeasonalContent(JsonObject[] nodes,DateTime start){foreach(var n in nodes){var file=media.First(m=>m.Id==n["id"]!.GetValue<string>());if(!seasons.Allows(file.File.EffectiveTags,start))return false;start=start.AddMilliseconds(ClockScheduleStore.Duration(n));}return true;}
        var result = new List<EventReservation>();
        var occupied = new List<(DateTime Start, DateTime End, string Name)>();
        var available = media.Where(m => m.File.IsIncluded && m.Duration > 0).DistinctBy(m => m.Id).ToArray();
        var eligible = available.Where(m => m.Weight > 0).ToArray();
        var custom = book.Events.Where(e => !e.Automatic && e.Channel == channel).ToArray();
        foreach(var e in custom.Where(e => !e.Flexible || e.Resolved)) occupied.Add((e.Start,e.Start.AddHours(e.Hours),e.Name));
        foreach(var rule in custom.OrderBy(e => e.Flexible && !e.Resolved).ThenBy(e => e.RequestedTime is null).ThenBy(e => e.Start))
        {
            try{
            // An unspecified custom Movie Night draws once per movie, independent of
            // ordinary airing frequency (including Never Air). Keep this exception
            // on rebuilds too, when the selected movie is pinned in ResolvedItemIds.
            var pool = Pool(rule, rule.Type == "movie-night" && rule.MovieItemId is null
                ? available.Where(m => m.File.Kind == ProgramItemKind.Movie).ToArray()
                : eligible);
            if(rule.Flexible && !rule.Resolved)
            {
                var seed = StableSeed(rule.Id);
                var rng = new Random(seed);
                string failure = "No eligible complete content fits.";
                var candidates = StartChoices(rule,origin.AddMilliseconds(protectedUntil).LocalDateTime,origin.AddMilliseconds(horizon).LocalDateTime).ToArray();
                // Broad requests choose among available openings; exact requests retain their clock time.
                if(rule.RequestedTime is null) rng.Shuffle(candidates);
                bool placed = false;
                foreach(var start in candidates)
                {
                    if(start < origin.AddMilliseconds(protectedUntil).LocalDateTime)continue;
                    if(TimeZoneInfo.Local.IsInvalidTime(start)||TimeZoneInfo.Local.IsAmbiguousTime(start))continue;
                    try
                    {
                        var resolved = ResolveContent(rule,pool,start,new Random(seed),turns);
                        var length = resolved.Content.Sum(ClockScheduleStore.Duration);
                        var end = start.AddMilliseconds(length);
                        if(rule.RequestedDate is null && Local(end)>origin.AddMilliseconds(horizon))continue;
                        var clash = occupied.FirstOrDefault(o=>start<o.End && end>o.Start);
                        if(clash != default){failure=$"Overlaps with {clash.Name} ({clash.Start:g}–{clash.End:t}).";continue;}
                        rule.Type=resolved.Type;rule.Start=start;rule.Hours=length/3600000;rule.Expires=end;
                        rule.ResolvedItemIds=resolved.Content.Select(n=>pool.Single(m=>m.Id==n["id"]!.GetValue<string>()).File.ItemId).ToArray();
                        rule.ResolvedDurations=resolved.Content.Select(ClockScheduleStore.Duration).ToArray();rule.Resolved=true;
                        occupied.Add((start,end,rule.Name));placed=true;break;
                    }
                    catch(IOException ex){failure=ex.Message;}
                }
                if(!placed)throw new IOException($"{rule.Name}: no opening could be reserved. {failure} Choose another day/time, duration or content. Existing schedules were not changed.");
            }
            var at=(Local(rule.Start)-origin).TotalMilliseconds;
            if(at<0 || at>=horizon)continue;
            if(at<protectedUntil)
            {
                if(Local(rule.Start)>DateTimeOffset.UtcNow)throw new IOException(rule.Name+": starts before current playback finishes. Choose a later time.");
                continue;
            }
            JsonObject[] content;
            if(rule.Resolved)
            {
                content=rule.ResolvedItemIds.Select((id,i)=>
                {
                    var item=pool.SingleOrDefault(m=>m.File.ItemId==id) ?? throw new IOException(rule.Name+": a reserved file is missing, excluded or Never Air. Edit this event before rebuilding.");
                    if(Math.Abs(item.Duration-rule.ResolvedDurations[i])>1)throw new IOException(rule.Name+": a reserved file changed duration. Edit this event before rebuilding.");
                    return Node(item);
                }).ToArray();
                ValidateStarts(rule,pool,content);
            }
            else content=Content(rule,pool,rule.Start,new Random(StableSeed(rule.Id+rule.Start.ToString("O"))),turns);
            if(content.Length==0)throw new IOException(rule.Name+": no eligible complete content fits this event.");
            var endAt=at+content.Sum(ClockScheduleStore.Duration);
            // The dated-channel refresh occurs before day 14, so a boundary-spanning future
            // event is retained in the playbook and included in the next full horizon.
            if(endAt>horizon)continue;
            result.Add(Reservation(rule,at,content,available));
            }catch(IOException)when(skipUnavailable){continue;}
        }
        // Older playbooks can still contain per-channel automatic events.
        foreach(var rule in book.Events.Where(e=>e.Automatic && e.Channel==channel))
        {
            for(var day=origin.LocalDateTime.Date;day<=rule.Expires.Date && Local(day)<origin.AddMilliseconds(horizon);day=day.AddDays(1))
            {
                var start=day+rule.Start.TimeOfDay;var at=(Local(start)-origin).TotalMilliseconds;
                if(start<rule.Start || start.AddHours(rule.Hours)>rule.Expires || at<protectedUntil || at+rule.Hours*3600000>horizon || random.Next(100)>=rule.ChancePercent || !DaypartPolicy.Allows(rule.Blocks,start.TimeOfDay))continue;
                if(result.Any(r=>at<r.End && at+rule.Hours*3600000>r.Start))continue;
                try{var content=Content(rule,Pool(rule,eligible.Where(m=>seasons.Allows(m.File.EffectiveTags,start)).ToArray()),start,random,turns);if(content.Length>0&&SeasonalContent(content,start))result.Add(Reservation(rule,at,content,eligible));}catch(IOException){}
            }
        }
        var settings=book.AutomaticEvents;
        if(settings.AllowsChannel(channel))
        {
            var automaticPool=eligible.Where(m=>settings.ShowPreferences.FirstOrDefault(p=>p.Key.Equals(m.Program,StringComparison.OrdinalIgnoreCase)).Value != 0 || !settings.ShowPreferences.Keys.Any(p=>p.Equals(m.Program,StringComparison.OrdinalIgnoreCase))).ToArray();
            // Production callers supply the same shared slots to every channel,
            // including single-channel refreshes. The fallback is a one-channel lineup.
            var slots=automaticSlots ?? SharedAutomaticEvents.Allocate(settings,[channel],origin.LocalDateTime,origin.AddMilliseconds(horizon).LocalDateTime);
            foreach(var slot in slots.Where(s=>s.Channel==channel))
            {
                var start=slot.Start;
                if(TimeZoneInfo.Local.IsInvalidTime(start)||TimeZoneInfo.Local.IsAmbiguousTime(start))continue;
                var at=(Local(start)-origin).TotalMilliseconds;
                if(at<protectedUntil || at>=horizon || book.IsEventRemoved(channel,slot.Id,Local(start).ToUnixTimeMilliseconds()))continue;
                var eventRandom=new Random(SharedAutomaticEvents.Seed(slot.Id));
                var availableTypes=settings.Types.Length==0?new[]{"mini","mini","mini","heavy","build-to-movie"}:settings.Types;
                var types=availableTypes.ToArray();eventRandom.Shuffle(types);
                foreach(var type in types.Distinct())
                {
                    var sameDayIds=result.Where(r=>LocalDate(origin,r.Start)==start.Date).SelectMany(r=>r.SuppressedIds).ToHashSet();
                    var pool=automaticPool.Where(m=>!sameDayIds.Contains(m.Id)&&seasons.Allows(m.File.EffectiveTags,start)).ToArray();
                    // Choosing a favored show does not create additional event opportunities.
                    var groups=pool.GroupBy(m=>m.Program,StringComparer.OrdinalIgnoreCase).ToArray();
                    if(groups.Length==0)break;
                    var remaining=groups.ToList();
                    while(remaining.Count>0)
                    {
                    var weighted=remaining.Select(g=>(Group:g,Weight:settings.ShowPreferences.FirstOrDefault(p=>p.Key.Equals(g.Key,StringComparison.OrdinalIgnoreCase)).Value is >0 and var w?w:50)).ToArray();
                    var draw=eventRandom.NextDouble()*weighted.Sum(g=>g.Weight);var picked=weighted[^1].Group;
                    foreach(var g in weighted){draw-=g.Weight;if(draw<0){picked=g.Group;break;}}
                    remaining.Remove(picked);
                    var inOrder=settings.FollowShowEpisodeOrder && picked.First().ScheduleMode is "sequential" or "random-pairs";
                    var rule=new ScheduleEventRule{Id=slot.Id,Name="Automatic event",Automatic=true,Flexible=true,Type=type,Hours=type=="heavy"?5.5:3,AutomaticOrder=false,InOrder=inOrder,Channel=channel};
                    try
                    {
                        var built=ResolveContent(rule,picked.ToArray(),start,eventRandom,turns);
                        if(!SeasonalContent(built.Content,start))continue;
                        var duration=built.Content.Sum(ClockScheduleStore.Duration);
                        if(duration<rule.Hours*3600000*.7 || at+duration>horizon)continue;
                        if(book.BlocksAutomaticEvent(channel,Local(start).ToUnixTimeMilliseconds(),Local(start).AddMilliseconds(duration).ToUnixTimeMilliseconds()))continue;
                        if(occupied.Any(o=>start<o.End && start.AddMilliseconds(duration)>o.Start) || result.Any(r=>at<r.End && at+duration>r.Start))continue;
                        result.Add(Reservation(rule,at,built.Content,eligible));break;
                    }
                    catch(IOException) { /* No complete eligible event fits this opportunity. */ }
                    }
                    if(result.Any(e=>e.Id==slot.Id))break;
                }
            }
        }
        book.Validate();
        return result.OrderBy(r=>r.Start).ToArray();
    }
    private static DateTime LocalDate(DateTimeOffset origin,double milliseconds)=>origin.AddMilliseconds(milliseconds).LocalDateTime.Date;
    private static DateTimeOffset Local(DateTime time)=>new(DateTime.SpecifyKind(time,DateTimeKind.Unspecified),TimeZoneInfo.Local.GetUtcOffset(time));
    private static int StableSeed(string id)=>BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(id)),0);
    private static EventMedia[] Pool(ScheduleEventRule rule,EventMedia[] media)=>media.Where(m=>rule.Programs.Length==0 || rule.Programs.Contains(m.Program,StringComparer.OrdinalIgnoreCase)).ToArray();
    private static JsonObject Node(EventMedia item)=>new(){["type"]="content",["id"]=item.Id,["duration"]=item.Duration};
    private static EventReservation Reservation(ScheduleEventRule rule,double start,JsonObject[] content,EventMedia[] pool)
    {
        var used=content.Where(n=>n["id"] is not null).Select(n=>n["id"]!.GetValue<string>()).ToHashSet();
        var shows=pool.Where(m=>used.Contains(m.Id) && m.File.Kind==ProgramItemKind.Episode).Select(m=>m.Program).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(rule.Id,rule.Name,start,start+content.Sum(ClockScheduleStore.Duration),content){Automatic=rule.Automatic,Type=rule.Type,
            ItemIds=content.Select(n=>pool.First(m=>m.Id==n["id"]!.GetValue<string>()).File.ItemId).ToArray(),
            SuppressedIds=pool.Where(m=>shows.Contains(m.Program) || used.Contains(m.Id)).Select(m=>m.Id).ToArray()};
    }
    internal static IEnumerable<DateTime> StartChoices(ScheduleEventRule rule,DateTime earliest,DateTime latest)
    {
        var first=rule.RequestedDate?.Date ?? earliest.Date;
        var last=rule.RequestedDate?.Date ?? latest.Date;
        for(var day=first;day<=last;day=day.AddDays(1))
        {
            if(rule.Days!=0 && (rule.Days & (1<<(int)day.DayOfWeek))==0)continue;
            if(rule.RequestedTime is {} exact)
            {
                if(day+exact>=earliest && DaypartPolicy.Allows(rule.Blocks,exact))yield return day+exact;
                continue;
            }
            var blocks=rule.Blocks==0 ? DaypartPolicy.Day|DaypartPolicy.Evening : rule.Blocks;
            for(var hour=0;hour<24;hour++)
                for(var minute=0;minute<60;minute+=15)
                {
                    var start=day.AddHours(hour).AddMinutes(minute);
                    if(start>=earliest && (rule.RequestedDate is not null || start<latest) && DaypartPolicy.Allows(blocks,start.TimeOfDay))yield return start;
                }
        }
    }
    private static void ValidateStarts(ScheduleEventRule rule,EventMedia[] pool,JsonObject[] content)
    {
        var time=rule.Start;
        foreach(var n in content)
        {
            var item=pool.Single(m=>m.Id==n["id"]!.GetValue<string>());
            if(item.Assignment.FrequencyAt(DaypartPolicy.At(time.TimeOfDay))<=0)throw new IOException(rule.Name+": reserved content is not eligible in its time block.");
            time=time.AddMilliseconds(item.Duration);
        }
    }
    private static (string Type,JsonObject[] Content) ResolveContent(ScheduleEventRule request,EventMedia[] pool,DateTime start,Random random,JsonArray? turns)
    {
        var rule=request with{};
        if(rule.EpisodeItemIds.Length>0)
        {
            var items=rule.EpisodeItemIds.Select(id=>pool.SingleOrDefault(m=>m.File.ItemId==id && m.File.Kind==ProgramItemKind.Episode) ?? throw new IOException("A selected episode is missing or excluded.")).ToArray();
            var nodes=items.Select(Node).ToArray();
            if(rule.Hours>0 && items.Sum(m=>m.Duration)>rule.Hours*3600000)throw new IOException("The selected episodes exceed the duration.");
            ValidateStarts(rule with{Start=start},pool,nodes);return ("episodes",nodes);
        }
        if(rule.Type=="automatic")
        {
            if(rule.MovieItemId is not null)return ResolveContent(rule with{Type="movie-night"},pool,start,random,turns);
            var types=new List<string>();
            if(pool.Any(m=>m.File.Kind==ProgramItemKind.Episode))types.AddRange(["mini","mini","mini","heavy"]);
            if(pool.Any(m=>m.File.Kind==ProgramItemKind.Movie))types.Add("movie-night");
            if(pool.Any(m=>m.File.Kind==ProgramItemKind.Movie && m.File.Placement is {Relation:"After"}))types.Add("build-to-movie");
            var shuffled=types.ToArray();random.Shuffle(shuffled);
            foreach(var type in shuffled.Distinct())try{return ResolveContent(rule with{Type=type},pool,start,random,turns);}catch(IOException){}
            throw new IOException("No eligible event can be built from this pool.");
        }
        if(rule.Type=="movie-night")
        {
            var choices=pool.Where(m=>m.File.Kind==ProgramItemKind.Movie && (rule.MovieItemId is null || m.File.ItemId==rule.MovieItemId) && m.Assignment.FrequencyAt(DaypartPolicy.At(start.TimeOfDay))>0 && (rule.Hours<=0 || m.Duration<=rule.Hours*3600000)).ToArray();
            if(choices.Length==0)throw new IOException("No eligible movie fits this choice.");
            return(rule.Type,[Node(choices[random.Next(choices.Length)])]);
        }
        if(rule.Type=="build-to-movie" && rule.MovieItemId is null)
        {
            var movies=pool.Where(m=>m.File.Kind==ProgramItemKind.Movie && m.File.Placement is {Relation:"After"}).ToArray();
            if(movies.Length==0)throw new IOException("No eligible movie has an After placement.");
            random.Shuffle(movies);
            foreach(var movie in movies)
            {
                try{return ResolveContent(rule with{MovieItemId=movie.File.ItemId},pool,start,random,turns);}catch(IOException){}
            }
            throw new IOException("No placed movie and preceding episodes fit.");
        }
        if(rule.Hours<=0)rule.Hours=rule.Type=="heavy"?5.5:3;
        if(rule.AutomaticOrder)rule.InOrder=true;
        var content=Content(rule,pool,start,random,turns).Where(n=>n["type"]!.GetValue<string>()=="content").ToArray();
        if(content.Length==0)throw new IOException("No eligible complete files fit this event.");
        return(rule.Type,content);
    }
    private static JsonObject[] Content(ScheduleEventRule rule, EventMedia[] pool, DateTime start, Random random, JsonArray? turns)
    {
        var duration = rule.Hours * 3600000; double elapsed = 0;
        var output = new List<JsonObject>();
        bool Eligible(EventMedia item) => item.Assignment.FrequencyAt(DaypartPolicy.At(start.AddMilliseconds(elapsed).TimeOfDay)) > 0;
        void Add(EventMedia item)
        {
            if (!Eligible(item)) throw new IOException($"{rule.Name}: {item.File.Title} cannot air in that time block.");
            if (elapsed + item.Duration > duration + .001) throw new IOException($"{rule.Name}: complete files do not fit the reserved duration.");
            output.Add(new JsonObject { ["type"] = "content", ["id"] = item.Id, ["duration"] = item.Duration }); elapsed += item.Duration;
        }
        bool IsFinale(EventMedia[] files)=>rule.Type!="movies" && files.Any(f=>f.File.Kind==ProgramItemKind.Movie);
        bool MovieFollowedByEpisode(EventMedia[] files)=>IsFinale(files) && files.SkipWhile(f=>f.File.Kind!=ProgramItemKind.Movie).Any(f=>f.File.Kind==ProgramItemKind.Episode);
        EventMedia[] ForwardRun(EventMedia[][] units)
        {
            // Evaluate complete forward-only runs before picking a start. Never wrap a
            // marathon's ending back to episode one to fill the requested duration.
            var candidates=new List<(EventMedia[] Files,double Duration)>();
            for(int first=0;first<units.Length;first++)
            {
                var files=new List<EventMedia>();var used=new HashSet<string>();double length=0;
                for(int next=first;next<units.Length;next++)
                {
                    var unit=units[next];var offset=length;
                    if(MovieFollowedByEpisode(unit) || unit.Any(f=>used.Contains(f.Id)))break;
                    bool fits=true;
                    foreach(var file in unit)
                    {
                        if(file.Assignment.FrequencyAt(DaypartPolicy.At(start.AddMilliseconds(offset).TimeOfDay))<=0){fits=false;break;}
                        offset+=file.Duration;
                    }
                    if(!fits || offset>duration+.001)break;
                    files.AddRange(unit);foreach(var file in unit)used.Add(file.Id);length=offset;
                    if(IsFinale(unit))break;
                    if(files.Count>50000)throw new IOException("Event contains too many short files.");
                }
                if(files.Count>0)candidates.Add((files.ToArray(),length));
            }
            if(candidates.Count==0)return [];
            // Match the automatic-event minimum fullness check. If nothing can reach
            // it, return a longest run: automatic generation rejects it; a custom
            // event can still use the available complete content without repeats.
            var suitable=candidates.Where(c=>c.Duration>=duration*.7).ToArray();
            if(suitable.Length==0){var longest=candidates.Max(c=>c.Duration);suitable=candidates.Where(c=>Math.Abs(c.Duration-longest)<.001).ToArray();}
            return suitable[random.Next(suitable.Length)].Files;
        }
        if (rule.Type == "build-to-movie")
        {
            var movie = pool.SingleOrDefault(m => m.File.ItemId == rule.MovieItemId && m.File.Kind == ProgramItemKind.Movie)
                ?? throw new IOException(rule.Name + ": the selected movie is unavailable or Never Air.");
            if (movie.File.Placement is not { Relation: "After" } placement) throw new IOException(rule.Name + ": select a movie placed After an episode.");
            var episodes = pool.Where(m => m.Program == movie.Program && m.File.Kind == ProgramItemKind.Episode).OrderBy(m => m.File.Season).ThenBy(m => m.File.Episode).ToArray();
            var index = Array.FindIndex(episodes, m => m.File.ItemId == placement.AnchorId);
            if (index < 0) throw new IOException(rule.Name + ": the movie's anchor is missing or ineligible.");
            var first = index; var used = movie.Duration + episodes[index].Duration;
            while (first > 0 && used + episodes[first - 1].Duration <= duration) used += episodes[--first].Duration;
            if (used > duration) throw new IOException(rule.Name + ": anchor and movie exceed the event duration.");
            for (int i = first; i <= index; i++)
            {
                if (i > first && episodes[i].File.Season == episodes[i-1].File.Season && episodes[i].File.Episode != episodes[i-1].File.Episode + 1)
                    throw new IOException(rule.Name + ": the lead-in contains a missing or excluded episode.");
                Add(episodes[i]);
            }
            Add(movie);
        }
        else if(rule.Type != "movies" && turns is not null)
        {
            var byId=pool.ToDictionary(m=>m.Id);
            var units=turns.OfType<JsonObject>().GroupBy(n=>n["_turn"]!.GetValue<int>())
                .Where(g=>g.All(n=>byId.ContainsKey(n["id"]!.GetValue<string>())))
                .Select(g=>new { Sequence=g.Select(n=>n["_sequence"]?.GetValue<int>()).FirstOrDefault(n=>n.HasValue) ?? 0,
                    Files=g.Select(n=>byId[n["id"]!.GetValue<string>()]).ToArray() }).ToArray();
            var groups=units.Where(u=>u.Files.Any(m=>m.File.Kind==ProgramItemKind.Episode)).GroupBy(u=>u.Files.First(m=>m.File.Kind==ProgramItemKind.Episode).Program).OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase).ToArray();
            if(groups.Length==0)return [];
            var queue=groups[random.Next(groups.Length)].OrderBy(u=>u.Sequence).ToArray();
            if(rule.InOrder)
            {
                queue=queue.DistinctBy(u=>string.Join("|",u.Files.Select(m=>m.Id)))
                    .OrderBy(u=>u.Files.First(m=>m.File.Kind==ProgramItemKind.Episode).File.Season)
                    .ThenBy(u=>u.Files.First(m=>m.File.Kind==ProgramItemKind.Episode).File.Episode).ThenBy(u=>u.Sequence).ToArray();
                foreach(var file in ForwardRun(queue.Select(u=>u.Files).ToArray()))Add(file);
            }
            else
            {
                var usedFiles=new HashSet<string>();
                bool Fits(EventMedia[] files)
                {
                    if(MovieFollowedByEpisode(files))return false;
                    if(rule.Flexible && files.Any(f=>usedFiles.Contains(f.Id)))return false;
                    var offset=elapsed;
                    foreach(var file in files)
                    {
                        if(file.Assignment.FrequencyAt(DaypartPolicy.At(start.AddMilliseconds(offset).TimeOfDay))<=0)return false;
                        offset+=file.Duration;
                    }
                    return offset<=duration+.001;
                }
                while(true)
                {
                    var available=queue.Where(u=>Fits(u.Files)).ToArray();
                    if(available.Length==0)break;
                    var next=available[random.Next(available.Length)];
                    if(!Fits(next.Files))break;
                    foreach(var file in next.Files){Add(file);usedFiles.Add(file.Id);}
                    if(IsFinale(next.Files))break;
                    if(output.Count>50000)throw new IOException("Event contains too many short files.");
                }
            }
        }
        else
        {
            var choices = pool.Where(m => rule.Type == "movies" ? m.File.Kind == ProgramItemKind.Movie : m.File.Kind == ProgramItemKind.Episode).ToArray();
            if (rule.Type != "movies" && choices.Length > 0)
            {
                var groups = choices.GroupBy(m => m.Program).OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase).ToArray(); var group = groups[random.Next(groups.Length)]; choices = group.ToArray();
            }
            choices = choices.OrderBy(m => m.File.Season).ThenBy(m => m.File.Episode).ThenBy(m => m.Id).ToArray();
            if(rule.InOrder)
            {
                foreach(var file in ForwardRun(choices.Select(m=>new[]{m}).ToArray()))Add(file);
            }
            else
            {
                var used = new HashSet<string>();
                while (choices.Length > 0)
                {
                    var available = choices.Where(m => Eligible(m) && elapsed + m.Duration <= duration && (!(rule.Flexible || rule.Type == "movies") || !used.Contains(m.Id))).ToArray();
                    if (available.Length == 0) break;
                    EventMedia choice;
                        var draw = random.NextDouble() * available.Sum(m => m.Weight); choice = available[^1];
                        foreach (var m in available) { draw -= m.Weight; if (draw < 0) { choice = m; break; } }
                    Add(choice); used.Add(choice.Id);
                    if (output.Count > 50000) throw new IOException("Event contains too many short files.");
                }
            }
        }
        if (output.Count > 0 && elapsed < duration) output.Add(new JsonObject { ["type"] = "flex", ["duration"] = duration - elapsed });
        return output.ToArray();
    }
}
