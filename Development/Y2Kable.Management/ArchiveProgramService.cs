using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class ArchiveProgramContext
{
    internal PreferredSources Choices {get;}
    string? initial;
    public void CaptureEditor(ProgramImportRequest request)=>initial=JsonSerializer.Serialize(request);
    internal bool Unedited(ProgramImportRequest request)=>initial!=null && initial==JsonSerializer.Serialize(request);
    public bool? Prefer {get;set;}
    public bool WasPreferred=>Show!=null && Videos.FirstOrDefault(v=>!v.IsLibrary) is {} v && Choices.IsChoice(Channel.ChannelId,v);
    public PreferredProgram? Conflict(string title)=>Choices.Find(title) is {} prior && !(prior.Channel==Channel.ChannelId && WasPreferred && string.Equals(title.Trim(),Show?.Trim(),StringComparison.OrdinalIgnoreCase)) ? prior:null;
    public ChannelAssignment Channel {get;}
    public ChannelBrandingStore Store {get;}
    public string? Show {get;}
    public Dictionary<string,ChannelBranding> Snapshots {get;}=[];
    public bool IsRetained => Show!=null && Snapshots[Channel.ChannelId].LibraryOnly.Any(v=>ArchiveSchedulerLibrary.Show(v)==Show) && Snapshots[Channel.ChannelId].Archive?.Videos.Any(v=>ArchiveSchedulerLibrary.Show(v)==Show)!=true;
    public ArchiveVideo[] Videos => Show is null ? [] : (IsRetained?Snapshots[Channel.ChannelId].LibraryOnly:Snapshots[Channel.ChannelId].Archive!.Videos).Where(v=>ArchiveSchedulerLibrary.Show(v)==Show).ToArray();
    public ArchiveProgramContext(ChannelAssignment channel,ChannelBrandingStore store,string? show=null)
    {
        Channel=channel;Store=store;Show=show;Choices=PreferredSources.Load(store.Root);
        foreach(var file in Directory.EnumerateFiles(store.Root,"*.json"))
        {var id=Path.GetFileNameWithoutExtension(file);if(Guid.TryParse(id,out _)&&store.Load(id) is {} b && (b.Archive!=null || id==channel.ChannelId && b.LibraryOnly.Length>0))Snapshots[id]=b;}
        if(!Snapshots.ContainsKey(channel.ChannelId))throw new IOException("This Archive channel no longer exists. Reopen Edit Programs.");
        if(show is not null&&Videos.Length==0)throw new IOException("This program changed. Reopen Edit Programs.");
    }
    public PlacementAnchor[] Anchors()=>(Snapshots[Channel.ChannelId].Archive?.Videos??[]).Select(v=>new PlacementAnchor(v.Id,ArchiveSchedulerLibrary.Show(v),v.Title,v.Season,v.Episode,v.Url,null)).ToArray();
}

public static class ArchiveProgramService
{
    public static string Sources(IEnumerable<ArchiveVideo> items){var kinds=items.Select(v=>v.IsLibrary).Distinct().ToArray();return kinds.Length>1?"Media Library + Internet Archive":kinds.FirstOrDefault()?"Media Library":"Internet Archive";}
    public static ChannelAssignment Assignment(string channel,ArchiveVideo v)=>new(channel,null,channel,v.Frequency){TimeOfDay=v.Blocks,PreShowBumpers=v.PreShowBumpers,
        TimeBlockFrequencies=v.DaypartWeights is {Length:5} w ? new(w[0],w[1],w[2],w[3],w[4]) : null};
    public static ProgramCandidate Candidate(ArchiveVideo v)=>new(v.Url,v.File,v.File,0,v.Season,v.Episode,v.Title,false,true,v.Description,v.IsLibrary?"Media Library":"Internet Archive",v.Item)
    {ItemId=v.Id,IsIncluded=!v.OutOfRotation,Kind=v.Category=="Movie"?ProgramItemKind.Movie:Enum.TryParse<ProgramItemKind>(v.Kind,out var kind)?kind:ProgramItemKind.Episode,
     Tags=v.Tags.Length>0?v.Tags:v.Category switch{"Sports"=>["sports"],"Kids"=>["kids"],"Movie"=>["movies"],_=>[]},InheritedTags=v.ProgramTags,RemovedTags=v.RemovedTags,
     Placement=v.Placement is {} p?new(p.AnchorId,p.Relation,p.AnchorLabel):null};
    public static IReadOnlyList<ChannelProgramRow> Programs(ChannelBrandingStore store,string channel)
    {
        var original=store.Load(channel)?.Archive;
        var assigned=original?.Videos??[];
        var ownedKeys=assigned.Select(v=>v.ProgramKey).ToHashSet();
        var linked=original?.AtlasRarity==null?[]:AtlasLinks.Expand(original,store).Videos.Skip(assigned.Length)
            .Where(v=>!original.KidsLinks||!ownedKeys.Contains(v.ProgramKey))
            .GroupBy(v=>v.ProgramKey).Select(g=>new ChannelProgramRow(ArchiveSchedulerLibrary.Show(g.First()),
                FrequencyChoice.All.Single(f=>f.Value==g.First().Frequency).Name,
                $"{g.Count()} videos · linked from {string.Join(" / ",g.Select(v=>v.ImportOrigin?.Name).Distinct())}",null){LinkedProgram=g.Key}).ToArray();
        return assigned
        .GroupBy(ArchiveSchedulerLibrary.Show).Select(g=>new ChannelProgramRow(g.Key,FrequencyChoice.All.Single(f=>f.Value==g.First().Frequency).Name,
            $"{g.Count()} videos · {g.Select(v=>v.Season).Where(s=>s.HasValue).Distinct().Count()} seasons · {Sources(g)}",null) { DisplayName = g.First().ImportOrigin is {} origin ? $"{g.Key} (Internet Archive) ({origin.Name})" : g.Key }).Concat(linked).OrderBy(row=>row.Name).ToArray();
    }
    public static void SaveLinkedFrequency(ChannelBrandingStore store,string id,string key,int frequency,string revision)
    {
        var b=store.Load(id)??throw new IOException("Channel removed.");
        if(b.Revision!=revision||b.Archive?.AtlasRarity is not {} weights)throw new IOException("Reopen the channel before saving.");
        if(frequency==50)weights.Remove(key);else weights[key]=frequency;
        var plan=ArchiveScheduling.Build(id,b.Archive,b,new CommercialLibraryStore().Load(),DateTimeOffset.Now);
        store.Save(id,b with{Archive=plan,Networks=new NetworkTimeline(plan.Origin,plan.Lineup.Sum(ClockScheduleStore.Duration),plan.Networks??[])},revision);
    }
    public static ArchiveVideo[] Review(ProgramImportRequest request,IReadOnlyList<ArchiveVideo> sources)
    {
        if(string.IsNullOrWhiteSpace(request.ShowTitle))throw new ArgumentException("Enter a program title.");
        var lookup=sources.ToDictionary(v=>v.Id);
        return (request.ReviewedFiles??[]).Select(f=>
        {
            if(!lookup.TryGetValue(f.ItemId,out var source))throw new IOException("A selected video is no longer in this import.");
            if(!new ProgramCandidateRowValidator(f).Valid)throw new ArgumentException("Check the title, numbers or tags on "+f.Title+".");
            var effective=TagRules.Effective(request.ShowTags??[],f.Tags,f.RemovedTags);
            return source with{OutOfRotation=!f.IsIncluded,Show=request.ShowTitle.Trim(),Title=f.Title,Description=f.Summary??"",Season=f.Season,Episode=f.Episode,Year=request.Year,
                Kind=f.Kind.ToString(),Category=TagRules.Visible(effective,f.Kind==ProgramItemKind.Movie) is var categories && categories.Contains("kids")?"Kids":categories.Contains("sports")?"Sports":categories.Contains("movies")?"Movie":"TV",
                IncludeOnDemand=request.IncludeOnDemand,Mode=request.Schedule.Id,ProgramTags=request.ShowTags??[],Tags=f.Tags,RemovedTags=f.RemovedTags,
                Placement=f.Placement is {} p?new(p.AnchorId,p.Relation,p.AnchorLabel):null};
        }).ToArray();
    }
    // Uses the same planner and optimistic channel revision check as other channel changes.
    public static async Task SaveAsync(ArchiveProgramContext context,ProgramImportRequest request,IReadOnlyList<ArchiveVideo> sources,CommercialLibrary? commercials=null,CancellationToken token=default)
    {
        // Source-only and preference-only edits must not normalize a series through
        // the first episode's year, default category, dayparts or metadata.
        var same=context.Unedited(request);
        var videos=same?sources.ToArray():Review(request,sources);foreach(var v in videos)v.Validate();
        if(videos.Select(v=>v.Url).Distinct().Count()!=videos.Length)throw new IOException("Duplicate video link in this Program.");
        var identity=context.Videos.FirstOrDefault()?.ProgramKey;
        if(string.IsNullOrEmpty(identity))identity=context.Show is null ? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant() : ArchiveSchedulerLibrary.Key(context.Channel.ChannelId,context.Show).Split('/').Last();
        var origin=context.Videos.Select(v=>v.ImportOrigin).FirstOrDefault(o=>o is not null);
        if(!same)videos=videos.Select(v=>v with{ProgramKey=identity,ImportOrigin=v.IsLibrary?null:v.ImportOrigin??origin}).ToArray();
        ProgramImportService.ValidateChannels(request.EffectiveChannels);
        var assignments=request.EffectiveChannels.ToDictionary(c=>c.ChannelId);
        var affected=assignments.Keys.Append(context.Channel.ChannelId).Distinct().ToArray();
        if(affected.Any(id=>!context.Snapshots.ContainsKey(id)))throw new IOException("Choose an Internet Archive channel. Reopen the editor for newly created channels.");
        await ProgramImportService.MutationGate.WaitAsync(token);
        var saved=new List<(string Id,ChannelBranding Before,ChannelBranding After)>();
        try
        {
            var plans=new List<(string Id,ChannelBranding Before,ChannelBranding After)>();
            foreach(var id in affected)
            {
                token.ThrowIfCancellationRequested();
                var before=context.Snapshots[id];
                if(context.Store.Load(id)?.Revision!=before.Revision)throw new IOException("This channel changed while you were editing. Reopen Edit Programs before saving.");
                if(same && id==context.Channel.ChannelId){
                    var edited=videos.ToDictionary(v=>v.Id);
                    ArchiveVideo Update(ArchiveVideo v)=>ArchiveSchedulerLibrary.Show(v)==context.Show && edited.TryGetValue(v.Id,out var changed)?changed:v;
                    if(context.IsRetained){
                        var shelf=before.LibraryOnly.Select(Update).ToArray();
                        if(!shelf.SequenceEqual(before.LibraryOnly))plans.Add((id,before,before with{LibraryOnly=shelf}));
                    }else{
                        var archive=before.Archive!;
                        var items=archive.Videos.Select(Update).ToArray();
                        if(items.SequenceEqual(archive.Videos))continue;
                        if(items.Where(v=>!v.IsLibrary).GroupBy(v=>v.Url).Any(g=>g.Count()>1))
                            throw new IOException("One of these recordings is already registered on this channel.");
                        var rebuilt=ArchiveScheduling.Build(id,archive with{Videos=items},before,commercials??new CommercialLibraryStore().Load(),DateTimeOffset.Now);
                        plans.Add((id,before,before with{Archive=rebuilt,Networks=new NetworkTimeline(rebuilt.Origin,rebuilt.Lineup.Sum(ClockScheduleStore.Duration),rebuilt.Networks??[])}));
                    }
                    continue;
                }
                if(context.IsRetained && id==context.Channel.ChannelId){
                    var shelf=before.LibraryOnly.Where(v=>ArchiveSchedulerLibrary.Show(v)!=context.Show).ToArray();
                    if(assignments.Count==0)shelf=shelf.Concat(videos).ToArray();
                    plans.Add((id,before,before with{LibraryOnly=shelf}));continue;
                }
                var retained=before.Archive!.Videos.Where(v=>!(id==context.Channel.ChannelId&&context.Show is not null&&ArchiveSchedulerLibrary.Show(v)==context.Show)).ToArray();
                ArchiveVideo[] added=[];
                if(assignments.TryGetValue(id,out var assignment))
                {
                    if(retained.Any(v=>videos.Any(n=>n.Id==v.Id || n.Url==v.Url)))throw new IOException("One of these videos is already in "+assignment.Name+". Edit its existing program instead.");
                    var existing=retained.Where(v=>string.Equals(ArchiveSchedulerLibrary.Show(v),request.ShowTitle,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(existing.Any(v=>videos.Any(n=>n.IsLibrary==v.IsLibrary)))throw new IOException("A program with that title already exists in "+assignment.Name+". Edit that program or choose another title.");
                    var blocks=assignment.EffectiveTimeBlockFrequencies;
                    if(!blocks.Valid)throw new ArgumentException("Choose valid time-block frequencies.");
                    added=videos.Select(v=>v with{ImportOrigin=context.IsRetained&&!v.IsLibrary?new ChannelImportOrigin(Guid.Parse(id),assignment.Name):v.ImportOrigin,Show=existing.FirstOrDefault()?.Show??v.Show,ProgramKey=existing.FirstOrDefault()?.ProgramKey is {Length:>0} key?key:v.ProgramKey,Frequency=assignment.Frequency,PreShowBumpers=assignment.PreShowBumpers,Blocks=0,DaypartWeights=[blocks.Morning,blocks.Day,blocks.Evening,blocks.Night,blocks.LateNight]}).ToArray();
                }
                var rows=retained.Concat(added).ToArray();
                var deletedIds=before.Archive.Videos.Select(v=>v.Id).Except(rows.Select(v=>v.Id)).ToHashSet();
                var next=before.Archive with{Videos=rows.Select(v=>v.Placement is {} p && deletedIds.Contains(p.AnchorId)?v with{Placement=null}:v).ToArray()};
                if(JsonSerializer.Serialize(next.Videos)==JsonSerializer.Serialize(before.Archive.Videos))continue;
                var candidates=next.Videos.Select(Candidate).ToArray();
                var placementError=ProgramImportService.ValidatePlacements(candidates,[]);if(placementError is not null)throw new ArgumentException(placementError);
                // A removed source must not survive in a protected prefix: viewers can no longer open it.
                var keepCurrent=next.Lineup.Count>0&&before.Archive.Videos.All(old=>next.Videos.Any(v=>v.Id==old.Id && v.Url==old.Url && v.DurationMs==old.DurationMs));
                var planned=ArchiveScheduling.Build(id,next,before,commercials??new CommercialLibraryStore().Load(),DateTimeOffset.Now,preserveCurrent:keepCurrent);
                plans.Add((id,before,before with{Archive=planned,Networks=new NetworkTimeline(planned.Origin,planned.Lineup.Sum(ClockScheduleStore.Duration),planned.Networks??[])}));
            }
            token.ThrowIfCancellationRequested();
            // No cancellation between writes: either all plans commit or completed writes are rolled back.
            foreach(var plan in plans){var committed=context.Store.Save(plan.Id,plan.After,plan.Before.Revision);saved.Add((plan.Id,plan.Before,committed));}
            if(context.Show!=null && (context.Prefer.HasValue||context.WasPreferred)){
                var owner=context.Channel.ChannelId;
                var selected=assignments.ContainsKey(owner)?videos.FirstOrDefault(v=>!v.IsLibrary):null;
                context.Choices.Set(owner,context.Channel.Name,context.Show,identity,selected,context.Prefer??context.WasPreferred);
            }
        }
        catch
        {
            foreach(var entry in saved.AsEnumerable().Reverse())context.Store.Save(entry.Id,entry.Before,entry.After.Revision);
            throw;
        }
        finally{ProgramImportService.MutationGate.Release();}
        if(same && saved.Count==0)return;
        // Import is committed. Queue I/O cannot roll it back or delay registration
        // for a network scan; the host also discovers pending episodes on restart.
        try { var breaks=new ArchiveBreakStore(context.Store.Root); foreach(var v in videos.Where(v=>v.Enabled&&!v.IsLibrary&&v.Kind=="Episode"))breaks.Ensure(v); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("Archive gap queue will be reconciled by the host: {0}",ex.GetType().Name); }
    }
    public static async Task SetVisibilityAsync(ProgramEditContext edit,bool? enabled,bool? included,IEnumerable<string>? tags,CancellationToken token,ChannelBrandingStore? supplied=null)
    {
        await ProgramImportService.MutationGate.WaitAsync(token);
        try
        {
            var uri=new Uri(edit.ProgramId);var store=supplied??new ChannelBrandingStore();
            var before=store.Load(uri.Host)??throw new IOException("This Archive channel no longer exists.");
            if(before.Revision!=edit.ArchiveRevision)throw new IOException("This program changed. Refresh before saving.");
            var selected=tags?.ToArray();
            if(selected is not null&&TagRules.Validate(selected) is {} error)throw new ArgumentException(error);
            if(before.LibraryOnly.Any(v=>ArchiveSchedulerLibrary.Key(uri.Host,v)==edit.ProgramId) && before.Archive?.Videos.Any(v=>ArchiveSchedulerLibrary.Key(uri.Host,v)==edit.ProgramId)!=true){
                var retained=before.LibraryOnly.Select(v=>ArchiveSchedulerLibrary.Key(uri.Host,v)!=edit.ProgramId?v:v with{Enabled=enabled??v.Enabled,IncludeOnDemand=included??v.IncludeOnDemand,ProgramTags=selected is null?v.ProgramTags:TagRules.ReplaceFunctional(v.ProgramTags,selected)}).ToArray();
                store.Save(uri.Host,before with{LibraryOnly=retained},before.Revision);return;
            }
            if(before.Archive is null)throw new IOException("Program is no longer assigned.");
            var videos=before.Archive.Videos.Select(v=>ArchiveSchedulerLibrary.Key(uri.Host,v)!=edit.ProgramId?v:v with{
                Enabled=enabled??v.Enabled,IncludeOnDemand=included??v.IncludeOnDemand,
                ProgramTags=selected is null?v.ProgramTags:TagRules.ReplaceFunctional(v.ProgramTags,selected)}).ToArray();
            if(selected is not null) videos=videos.Select(v=>ArchiveSchedulerLibrary.Key(uri.Host,v)!=edit.ProgramId?v:v with{
                Category=TagRules.Visible(Candidate(v).EffectiveTags,v.Kind=="Movie") is var visible && visible.Contains("kids")?"Kids":visible.Contains("sports")?"Sports":visible.Contains("movies")?"Movie":"TV"}).ToArray();
            var archive=before.Archive with{Videos=videos};
            if(enabled.HasValue)archive=ArchiveScheduling.Build(uri.Host,archive,before,new CommercialLibraryStore().Load(),DateTimeOffset.Now);
            store.Save(uri.Host,before with{Archive=archive,Networks=enabled.HasValue?new NetworkTimeline(archive.Origin,archive.Lineup.Sum(ClockScheduleStore.Duration),archive.Networks??[]):before.Networks},before.Revision);
        }
        finally{ProgramImportService.MutationGate.Release();}
    }
    private sealed record ProgramCandidateRowValidator(ProgramCandidate File)
    {public bool Valid=>!string.IsNullOrWhiteSpace(File.Title)&&(File.Season is null or >=0 and <=999)&&(File.Episode is null or >=1 and <=9999)&&TagRules.Validate(File.EffectiveTags) is null;}
}
