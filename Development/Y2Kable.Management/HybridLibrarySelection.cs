using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public sealed partial class ProgramImportService
{
    public async Task<ArchiveVideo[]> SelectLibraryProgramAsync(ProgramInventoryRow selected,CancellationToken token=default)
    {
        var edit=selected.Edit;
        var index=await ReadSavedScheduleIndex(token);
        var manifest=ReadManifest(Path.Combine(edit.LibraryFolder,".y2kable-program.json"));
        var candidates=manifest is null?edit.OriginalPaths.Where(File.Exists).Select(path=>new ProgramCandidate(path,Path.GetFileName(path),Path.GetFileName(path),0,null,null,Path.GetFileNameWithoutExtension(path),false,true){Kind=edit.MediaKind=="movies"?ProgramItemKind.Movie:ProgramItemKind.Episode}).ToArray():SchedulingAnalysis(edit.LibraryFolder,manifest).Files.ToArray();
        var result=LocalItems(candidates,index,edit.Title,edit.Year,edit.ScheduleMode,edit.IncludeOnDemand);
        if(result.Length==0)throw new IOException("No registered files are available for this program. Reconnect its drive or rescan it in Program Manager.");
        return result;
    }
    private static ArchiveVideo[] LocalItems(ProgramCandidate[] candidates,Dictionary<string,LibraryProgramApi> index,string title,int? year,string mode,bool onDemand){
        var ids=candidates.Where(v=>index.ContainsKey(v.FullPath)&&v.ItemId.Length>0).ToDictionary(v=>v.ItemId,v=>index[v.FullPath].Id);
        var result=candidates.Where(v=>index.ContainsKey(v.FullPath)).Select(v=>{
            var registered=index[v.FullPath];
            return new ArchiveVideo(title,v.RelativePath,v.Title,v.Summary??"",registered.Duration,v.Season,v.Episode){
                LibraryFile=v.FullPath,LibraryMediaId=registered.Id,Show=title,Year=year,Mode=mode,IncludeOnDemand=onDemand,
                Category=v.Kind==ProgramItemKind.Movie?"Movie":v.EffectiveTags.Contains("sports")?"Sports":v.EffectiveTags.Contains("kids")?"Kids":"TV",
                Kind=v.Kind.ToString(),Tags=v.Tags,RemovedTags=v.RemovedTags,ProgramTags=v.InheritedTags,
                Placement=v.Placement is {} p&&ids.TryGetValue(p.AnchorId,out var anchor)?new(anchor,p.Relation,p.AnchorLabel):null};
        }).ToArray();
        return result;
    }
    private SavedChannelLineup HybridChange(string channel,ChannelBranding before,ArchiveVideo[] items){
        var archive=before.Archive!;var retained=archive.Videos.All(v=>items.Any(item=>item.Id==v.Id));
        var next=ArchiveScheduling.Build(channel,archive with{Videos=items},before,new CommercialLibraryStore().Load(),DateTimeOffset.Now,preserveCurrent:retained);
        return new(channel,archive.Lineup.ToJsonString(),next.Lineup.ToJsonString()){ArchiveBefore=before,ArchiveAfter=before with{Archive=next,Networks=new NetworkTimeline(next.Origin,next.Lineup.Sum(ClockScheduleStore.Duration),next.Networks??[])},ClockBefore=archive.Clock,ClockAfter=next.Clock};
    }
    private async Task<SavedChannelLineup> AssignHybrid(ProgramAnalysis analysis,ProgramImportRequest request,List<LibraryProgramApi> registered,ChannelBranding before,bool preview,CancellationToken token){
        var id=request.Channel.Id!;var index=registered.Where(p=>p.Program?.ExternalId!=null).DistinctBy(p=>p.Program!.ExternalId,StringComparer.OrdinalIgnoreCase).ToDictionary(p=>p.Program!.ExternalId!,StringComparer.OrdinalIgnoreCase);
        var files=analysis.Files.Where(v=>v.IsIncluded).ToArray();
        var added=LocalItems(files,index,request.ShowTitle,request.Year,request.Schedule.Id,request.IncludeOnDemand);
        if(added.Length!=files.Length)throw new IOException("Some selected files are not registered. No schedule was changed.");
        var paths=added.Select(v=>v.LibraryFile).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old=before.Archive!.Videos;
        var keep=old.Where(v=>!v.IsLibrary||!paths.Contains(v.LibraryFile)).ToArray();
        var assignment=request.EffectiveChannels.FirstOrDefault(c=>c.ChannelId==id)??new ChannelAssignment(id,request.Channel.Number,request.Channel.Name);
        var blocks=assignment.EffectiveTimeBlockFrequencies;
        var key=old.FirstOrDefault(v=>v.IsLibrary&&paths.Contains(v.LibraryFile))?.ProgramKey;
        key=string.IsNullOrEmpty(key)?ArchiveSchedulerLibrary.Key(id,request.ShowTitle).Split('/').Last():key;
        var plan=HybridChange(id,before,keep.Concat(added.Select(v=>v with{ProgramKey=key,Frequency=assignment.Frequency,PreShowBumpers=assignment.PreShowBumpers,DaypartWeights=[blocks.Morning,blocks.Day,blocks.Evening,blocks.Night,blocks.LateNight]})).ToArray());
        if(!preview)await WriteLineupChange(plan,false,token);return plan;
    }
}
