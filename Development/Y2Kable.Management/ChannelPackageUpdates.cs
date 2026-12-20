using System.Security.Cryptography;
using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record InstalledChannelEdition(string Id,string Name,int Number,int Full,int Programming);
public sealed partial class ChannelManagerService
{
    public const string ProgrammingWarning="Programming-only updates preserve existing scheduling settings where possible. Programs removed or recreated by the channel author may require manual scheduling adjustments.";
    sealed record Edition(Guid Vin,int Version,string Digest,string[]? PublishedPrograms=null,string[]? PublishedSongs=null);
    ChannelBranding? ClassifyAuthorPrograms(string id,string channelName,ChannelBranding? branding)
    {
        if(branding is null || ReadPolicy(id)?["importedChannel"]?.GetValue<bool>()==true)return branding;
        var path=EditionPath(id);
        if(!File.Exists(path))return branding;
        var edition=JsonSerializer.Deserialize<Edition>(File.ReadAllText(path));
        if(branding.Music is {} music && edition?.PublishedSongs is {} songs){
            var shared=songs.ToHashSet();
            return branding with{Music=music with{Tracks=music.Tracks.Select(t=>t.Archive is not null&&shared.Contains(t.Id)?t with{FromPackage=true}:t).ToArray()}};
        }
        if(branding.Archive is not {} archive||edition?.PublishedPrograms is not {} keys)return branding;
        var published=keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var origin=new ChannelImportOrigin(Guid.Parse(id),channelName);
        return branding with{Archive=archive with{Videos=archive.Videos.Select(v=>
            !v.IsLibrary && published.Contains(ArchiveSchedulerLibrary.Key(id,v))?v with{ImportOrigin=origin}:v).ToArray()}};
    }
    string EditionPath(string id)=>Path.Combine(_root,"export-versions",Guid.Parse(id)+".json");
    FileStream LockChannelExports(string id)
    {
        var path=EditionPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    (CustomChannelPackage Package,Edition Version) StampExport(string id,CustomChannelPackage package)
    {
        var path=EditionPath(id);
        var previous=File.Exists(path)?JsonSerializer.Deserialize<Edition>(File.ReadAllText(path)):null;
        var policy=ReadPolicy(id);
        var vin=Guid.TryParse(policy?["channelVin"]?.ToString(),out var installed)?installed:Guid.Parse(id);
        var version=Math.Max(previous?.Version??0,policy?["highestChannelVersion"]?.GetValue<int>()??policy?["programmingVersion"]?.GetValue<int>()??0);
        // An author may export on a Host that already ships a first edition of this VIN.
        // Read only the packaged identity; never infer an installed channel from its name.
        var shipped=Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.Load().HouseholdServerExecutable)!,"Starter Channels");
        if(previous is null && Directory.Exists(shipped))
            foreach(var folder in Directory.EnumerateDirectories(shipped)){
                var manifest=Path.Combine(folder,"channel.json");
                if(!File.Exists(manifest))continue;
                using var doc=JsonDocument.Parse(File.ReadAllText(manifest));
                if(doc.RootElement.TryGetProperty("ChannelVin",out var key)&&Guid.TryParse(key.GetString(),out var official)&&official==vin)
                    version=Math.Max(version,doc.RootElement.GetProperty("ChannelVersion").GetInt32());
            }
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(package)));
        if(previous?.Digest!=digest || previous.Version<version || version==0)version=checked(version+1);
        var programs=policy?["importedChannel"]?.GetValue<bool>()==true?null:
            package.Branding.Archive?.Videos.Select(v=>ArchiveSchedulerLibrary.Key(id,v)).Distinct().ToArray();
        return (package with{ChannelVin=vin,ChannelVersion=version},new(vin,version,digest,programs,package.MusicPlaylist?.Songs.Select(t=>new ArchiveMedia(t.Item,t.File).Id).ToArray()));
    }
    void SaveExportVersion(string id,Edition edition)
    {
        var path=EditionPath(id);
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(edition));
        File.Move(path+".tmp",path,true);
    }
    public async Task<InstalledChannelEdition[]> InstalledChannelsAsync(CustomChannelPackage package)
    {
        if(package.ChannelVin is not {} vin)return [];
        var matches=new List<InstalledChannelEdition>();
        foreach(var channel in await CloneChoicesAsync())
        {
            if(channel.Id is null)continue;
            var policy=ReadPolicy(channel.Id);
            if(Guid.TryParse(policy?["channelVin"]?.ToString(),out var found)&&vin==found)
                matches.Add(new(channel.Id,channel.Name,channel.Number!.Value,policy!["fullVersion"]!.GetValue<int>(),policy["programmingVersion"]!.GetValue<int>()));
        }
        return matches.ToArray();
    }
    void CheckUpdate(string id,CustomChannelPackage package,bool programming,bool allowEarlier)
    {
        var p=ReadPolicy(id);
        if(!Guid.TryParse(p?["channelVin"]?.ToString(),out var vin)||vin!=package.ChannelVin)
            throw new IOException("Choose a package with the same channel VIN.");
        var latest=p!["programmingVersion"]!.GetValue<int>();
        var full=p["fullVersion"]!.GetValue<int>();
        if((!allowEarlier && package.ChannelVersion<Math.Max(latest,full)) || (package.ChannelVersion==latest && (programming||package.ChannelVersion==full)))
            throw new IOException("This version is already applied, or an earlier version must be selected through Admin Tools.");
    }
    public async Task<string> ApplyChannelEditionAsync(string folder,string action,string? target=null,bool allowEarlier=false)
    {
        var selection=await PrepareCustomChannelAsync(folder);
        var p=selection.Package;
        if(p.ChannelVin is null)throw new IOException("This package predates channel versioning. Use Import New Channel.");
        if(action=="install-if-missing"){
            var installed=await InstalledChannelsAsync(p);
            if(installed.Length>0)return installed[0].Id;
            action="install";
        }
        if(action=="install")
            return await ImportPackageAsync(selection,new(p.Name,selection.SuggestedNumber,"",p.Hidden,p.HideDuringKidMode),null,null,true,uniqueInstall:true);
        if(action is not ("full" or "programming")||target is null)throw new ArgumentException("Choose an installed channel and update option.");
        bool programming=action=="programming";
        CheckUpdate(target,p,programming,allowEarlier);
        var channel=await GetAsync(target)??throw new IOException("Channel is unavailable.");
        return await ImportPackageAsync(selection,new(programming?channel["name"]!.ToString():p.Name,channel["number"]!.GetValue<int>(),"",channel["stealth"]?.GetValue<bool>()??false,HideDuringKidMode(target)),target,null,true,target,programming,allowEarlier:allowEarlier);
    }
    static ChannelBranding MergeProgramming(ChannelBranding current,ChannelBranding incoming,string id,string name)
    {
        // A programming upgrade can bring a protection for a matching block.
        // Never clear a household restriction or replace its local schedule.
        var protectedKeys=incoming.Scheduled.Where(b=>b.HideDuringKidMode).Select(b=>b.Key).ToHashSet();
        if(protectedKeys.Count!=0)
            current=current with{Scheduled=current.Scheduled.Select(b=>protectedKeys.Contains(b.Key)
                ? b with{HideDuringKidMode=true} : b).ToArray()};
        if(incoming.Music is {} incomingMusic){
            if(current.Archive is not null||current.Weather is not null||current.Iptv is not null)throw new IOException("Use Full Update to change the channel source to music.");
            return current with{Music=current.Music is {} saved?SharedMusicPlaylist.Merge(saved,incomingMusic):incomingMusic};
        }
        if(current.Music is not null)throw new IOException("Use Full Update to change the music channel source.");
        var origin=Guid.Parse(id);
        var old=current.Archive?.Videos??[];
        var byProgram=old.Where(v=>v.ImportOrigin?.ChannelId==origin).ToLookup(v=>ArchiveSchedulerLibrary.Key(id,v));
        var updated=new List<ArchiveVideo>(old.Where(v=>v.ImportOrigin?.ChannelId!=origin));
        var label=old.Select(v=>v.ImportOrigin).FirstOrDefault(o=>o?.ChannelId==origin)
            ??new ChannelImportOrigin(origin,name);
        foreach(var video in incoming.Archive?.Videos??[])
        {
            var group=byProgram[ArchiveSchedulerLibrary.Key(id,video)];
            var episode=group.FirstOrDefault(v=>v.Id==video.Id);
            var settings=episode??group.FirstOrDefault();
            var next=video with{ImportOrigin=label,Placement=episode?.Placement,PreShowBumpers=[]};
            if(settings is not null)next=next with{
                Mode=settings.Mode,Frequency=settings.Frequency,Blocks=settings.Blocks,Enabled=settings.Enabled,OutOfRotation=episode?.OutOfRotation??next.OutOfRotation,
                DaypartWeights=settings.DaypartWeights,IncludeOnDemand=settings.IncludeOnDemand,PreShowBumpers=settings.PreShowBumpers};
            updated.Add(next);
        }
        if(updated.Select(v=>v.Id).Distinct().Count()!=updated.Count)
            throw new IOException("A personally added episode uses the same media as an incoming episode. Resolve that assignment before updating.");
        var ids=updated.Select(v=>v.Id).ToHashSet();
        return current with{Archive=current.Archive is null && incoming.Archive is null?null:new(updated.Select(v=>v.Placement is {} p&&!ids.Contains(p.AnchorId)?v with{Placement=null}:v).ToArray()){
            AtlasRarity=current.Archive?.AtlasRarity??incoming.Archive?.AtlasRarity,
            ClubhouseLinks=incoming.Archive?.ClubhouseLinks==true,KidsLinks=incoming.Archive?.KidsLinks==true,LinkedBumpers=current.Archive?.LinkedBumpers}};
    }
    static void RemoveOrphanedProgramRules(SchedulerPlaybook book,string id,ChannelBranding before,ChannelBranding after)
    {
        var old=before.Archive?.Videos??[];
        var current=after.Archive?.Videos??[];
        var removed=old.Select(v=>ArchiveSchedulerLibrary.Key(id,v)).Except(current.Select(v=>ArchiveSchedulerLibrary.Key(id,v))).ToHashSet();
        var media=old.Select(v=>v.Id).Except(current.Select(v=>v.Id)).ToHashSet();
        book.DailyRules.RemoveAll(r=>r.Channel==id && (removed.Contains(r.Program)||r.EpisodeId is {} ep && media.Contains(ep)));
        book.Continuity.RemoveAll(r=>r.Channel==id && r.Program is {} p && removed.Contains(p));
        book.Events.RemoveAll(e=>e.Channel==id && (e.Programs.Any(removed.Contains)||e.EpisodeItemIds.Any(media.Contains)||e.ResolvedItemIds.Any(media.Contains)||e.MovieItemId is {} m && media.Contains(m)));
        foreach(var key in removed){book.AutomaticEvents.ShowPreferences.Remove(key);book.AutomaticEvents.ShowOrders.Remove(key);}
    }
    static SchedulerPlaybook WithoutChannelRules(SchedulerPlaybook saved,string id)
    {
        var book=Copy(saved);
        book.DailyChannels.RemoveAll(r=>r.Channel==id);
        book.DailyRules.RemoveAll(r=>r.Channel==id);
        book.Continuity.RemoveAll(r=>r.Channel==id);
        book.Events.RemoveAll(r=>r.Channel==id);
        book.AutomaticEvents.ChannelPreferences.RemoveAll(r=>r.Channel==id);
        foreach(var key in book.AutomaticEvents.ShowOrders.Keys.Where(k=>k.StartsWith("archive://"+id+"/")).ToArray())book.AutomaticEvents.ShowOrders.Remove(key);
        foreach(var key in book.AutomaticEvents.ShowPreferences.Keys.Where(k=>k.StartsWith("archive://"+id+"/")).ToArray())book.AutomaticEvents.ShowPreferences.Remove(key);
        return book;
    }
    static CommercialLibrary DetachChannelFiller(CommercialLibrary library,string id,bool removeExclusive=true,bool deleting=false)
    {
        var channels=library.Channels.Where(c=>c.ChannelId!=id).ToArray();
        var referenced=new HashSet<string>(library.Playlists.SelectMany(p=>p.Items));
        foreach(var channel in channels.Append(library.General)){
            referenced.UnionWith(channel.ExportFiller);
            referenced.UnionWith(channel.GeneralFileExclusions.Keys);
            foreach(var selection in channel.Blocks.Values.Append(channel.Overall)){referenced.UnionWith(selection.Added);referenced.UnionWith(selection.Excluded);}
        }
        var assigned=library.Channels.Where(c=>c.ChannelId==id).SelectMany(c=>c.ExportFiller.Concat(c.Blocks.Values.Append(c.Overall).SelectMany(s=>s.Added))).ToHashSet();
        var items=new List<CommercialItem>();
        foreach(var item in library.Items){
            var rules=item.Rules.Select(r=>r with{Channels=r.Channels.Where(c=>c!=id).ToArray()}).Where(r=>r.AllChannels||r.Channels.Length>0).ToArray();
            var owned=item.ImportOrigin?.ChannelId==Guid.Parse(id) || deleting && item.ImportOrigin is null && (assigned.Contains(item.Id)||item.Rules.Any(r=>r.Channels.Contains(id)));
            if(removeExclusive && owned && rules.Length==0 && !referenced.Contains(item.Id))continue;
            var seasons=new Dictionary<string,string[]>(item.ChannelSeasons); seasons.Remove(id);
            items.Add(item with{Rules=rules,ChannelSeasons=seasons});
        }
        return library with{Channels=channels,Items=items.ToArray(),PendingChannels=library.PendingChannels.Where(c=>c!=id).ToArray()};
    }
    void DetachLibraryAssignments(string id,CloneFileJournal journal)
    {
        foreach(var program in ClonePrograms(id))
        {
            var remaining=program.Manifest.EffectiveChannels.Where(c=>c.ChannelId!=id).ToArray();
            var first=remaining.FirstOrDefault();
            var updated=program.Manifest with{Channels=remaining,ChannelId=first?.ChannelId,ChannelNumber=first?.Number,ChannelName=first?.Name??"",UpdatedAt=DateTimeOffset.UtcNow,SuspendedChannels=program.Manifest.SuspendedChannels.Where(c=>c.ChannelId!=id).ToList()};
            var json=JsonSerializer.Serialize(updated,ProgramImportService.MetadataJson);
            journal.Write(program.Local,json);
            journal.Write(program.Global,json);
        }
    }
}
