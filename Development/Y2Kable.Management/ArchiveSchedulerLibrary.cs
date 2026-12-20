using System.Security.Cryptography;
using System.Text;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

// Saved-library adapters. Remote items never enter local-file scanning or repair.
internal static class ArchiveSchedulerLibrary
{
    internal static string Show(ArchiveVideo video) => string.IsNullOrWhiteSpace(video.Show) ? video.Item : video.Show;
    internal static string Key(string channel, string show) => "archive://" + channel + "/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(show))).ToLowerInvariant();
    internal static string Key(string channel,ArchiveVideo video)=>string.IsNullOrEmpty(video.ProgramKey)?Key(channel,Show(video)):"archive://"+channel+"/"+video.ProgramKey;
    internal static IEnumerable<(string Channel, ArchiveChannel Archive)> Channels(ChannelBrandingStore? supplied=null)
    {
        var store = supplied ?? new ChannelBrandingStore();
        if (!Directory.Exists(store.Root)) yield break;
        foreach (var file in Directory.EnumerateFiles(store.Root, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (Guid.TryParse(id, out _) && store.Load(id)?.Archive is {} archive) yield return (id, archive);
        }
    }
    internal static ProgramInventoryRow[] Inventory(ChannelBrandingStore? store=null)
    {
        store??=new ChannelBrandingStore();
        var result=new List<ProgramInventoryRow>();
        if(!Directory.Exists(store.Root))return [];
        foreach(var path in Directory.EnumerateFiles(store.Root,"*.json")){
            var id=Path.GetFileNameWithoutExtension(path);
            if(!Guid.TryParse(id,out _)||store.Load(id) is not {} branding)continue;
            var assigned=branding.Archive?.Videos??[];
            var assignedKeys=assigned.Select(v=>Key(id,v)).ToHashSet();
            foreach(var group in assigned.Concat(branding.LibraryOnly).GroupBy(v=>Key(id,v))){
                var video=group.FirstOrDefault(v=>!v.IsLibrary)??group.First();
                var key=group.Key;var name=Show(video);var onChannel=assignedKeys.Contains(key);
                result.Add(new(name,group.Count(v=>!v.IsLibrary||File.Exists(v.LibraryFile)),group.Count(v=>v.IsLibrary&&!File.Exists(v.LibraryFile)),video.Enabled,
                    new ProgramEditContext(key,key,key,name,video.Kind=="Movie"?"movies":"shows",video.Year,null,onChannel?id:null,video.Mode,video.IncludeOnDemand,video.Enabled,group.Select(v=>v.Url).ToArray())
                    {HybridLibrarySelection=video.IsLibrary,ArchiveRevision=branding.Revision,Channels=onChannel?[ArchiveProgramService.Assignment(id,video)]:[]}){ImportOrigin=video.ImportOrigin,ArchiveProgramTags=group.First().ProgramTags});
            }
        }
        return result.ToArray();
    }

    internal static ProgramImportService.ProgramManifest? Manifest(ProgramInventoryRow row)
    {
        var key = row.Edit.LibraryFolder;
        if (!key.StartsWith("archive://", StringComparison.Ordinal)) return ProgramImportService.ReadManifest(Path.Combine(key, ".y2kable-program.json"));
        var uri = new Uri(key); var branding = new ChannelBrandingStore().Load(uri.Host);
        var videos = (branding?.Archive?.Videos??[]).Concat(branding?.LibraryOnly??[]).Where(v => Key(uri.Host, v) == key).ToArray();
        return new(1, key, row.Name, null, row.Edit.MediaKind, null, "", row.Edit.ScheduleMode, false, DateTimeOffset.UnixEpoch,
            videos.Select(v => new ProgramImportService.ManifestItem(v.Id, v.Url, v.Season, v.Episode, v.Title, v.Description, v.IsLibrary?"Media Library":"Internet Archive", v.Item)
            { Kind = ArchiveProgramService.Candidate(v).Kind, Tags = Tags(v) }).ToList())
        { Tags = videos.FirstOrDefault()?.ProgramTags ?? [], ChannelId = uri.Host, Channels = row.Edit.EffectiveChannels };
    }
    internal static string[] Tags(ArchiveVideo video) => CandidateTags(video);
    private static string[] CandidateTags(ArchiveVideo video)=>ArchiveProgramService.Candidate(video).EffectiveTags;
    internal static EventMedia[] Media(string channel, ArchiveChannel archive) => archive.Videos.Where(v=>v.Enabled && !v.OutOfRotation).Select(v =>
        new EventMedia(v.Id, Key(channel, v), ArchiveProgramService.Candidate(v), v.DurationMs, AiringFrequency.Resolve(v.ProgramTags,v.Tags,v.Season),
            ArchiveProgramService.Assignment(channel,v)) { ScheduleMode = v.Mode }).ToArray();
}
