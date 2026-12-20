using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public sealed record CustomChannelPackage(int FormatVersion,string SourceChannel,string Name,int Number,bool Hidden,bool HideDuringKidMode,ChannelBranding Branding)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SharedMusicPlaylist? MusicPlaylist {get;init;}
    public Guid? ChannelVin {get;init;}
    public int ChannelVersion {get;init;}
    public string Description {get;init;}="";
    public CommercialItem[] Filler {get;init;}=[];
    public ChannelCommercials? FillerSettings {get;init;}
    public SchedulerPlaybook Rules {get;init;}=new();
    public SeasonalWindow[] Seasons {get;init;}=[];
    public string[] Notes {get;init;}=[];
    public string? LogoAsset {get;init;}
}
public sealed record CustomChannelSelection(string Folder,CustomChannelPackage Package,int SuggestedNumber);

public sealed partial class ChannelManagerService
{
    static readonly JsonSerializerOptions PackageJson=new(){WriteIndented=true};
    public string SharingRoot=>Path.GetDirectoryName(Branding.Root)!;
    internal string SharingPlaybook=>Path.Combine(Path.GetDirectoryName(CloneCatalog)!,"Scheduler","playbook.json");
    internal string SharingSeasons=>Path.Combine(SharingRoot,"seasonal-calendar.json");
    public void EnsureSharingFolders(){foreach(var name in new[]{"Custom Channels","Exported Channels","Channel Bugs"})Directory.CreateDirectory(Path.Combine(SharingRoot,name));}
    static string SafeName(string name){var safe=string.Concat(name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c)).Trim().TrimEnd('.');return safe.Length==0?"Channel":safe[..Math.Min(90,safe.Length)];}
    static T Copy<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    static ChannelBranding PortableBranding(ChannelBranding original,bool includeFiles=true)
    {
        var videos=(original.Archive?.Videos??[]).Where(v=>!v.IsLibrary).ToArray();var ids=videos.Select(v=>v.Id).ToHashSet();
        ProgramBumper[] Bumpers(ProgramBumper[] b)=>b.Where(x=>includeFiles||x.Video.ArchiveSource is not null).ToArray();
        return original with{Revision="",RetainedPackage=null,LibraryOnly=[],Commercials=null,Networks=null,
            Scheduled=original.Scheduled.Select(b=>b with{OpeningBumper=includeFiles||b.OpeningBumper?.ArchiveSource is not null?b.OpeningBumper:null}).ToArray(),
            Archive=original.Archive is null?null:new(videos.Select(v=>v with{PreShowBumpers=Bumpers(v.PreShowBumpers),Placement=v.Placement is {} placement&&ids.Contains(placement.AnchorId)?placement:null,LibraryFile=null,LibraryMediaId=null}).ToArray()){AtlasRarity=original.Archive.AtlasRarity,
                ClubhouseLinks=original.Archive.ClubhouseLinks,KidsLinks=original.Archive.KidsLinks,LinkedBumpers=original.Archive.LinkedBumpers},
            Music=null,Iptv=null};
    }
    internal static SchedulerPlaybook PortableRules(SchedulerPlaybook saved,string channel,ArchiveVideo[] videos)
    {
        var book=Copy(saved);var programs=videos.Select(v=>ArchiveSchedulerLibrary.Key(channel,v)).ToHashSet(StringComparer.OrdinalIgnoreCase);var ids=videos.Select(v=>v.Id).ToHashSet();
        book.DailyRules.RemoveAll(r=>r.Channel!=channel||!programs.Contains(r.Program)||r.EpisodeId is {} ep&&!ids.Contains(ep));
        book.DailyChannels.RemoveAll(r=>r.Channel!=channel);
        if(book.DailyChannels.Count==0)book.DailyChannels.Add(new(channel,book.EventsOverrideDaily));
        book.Continuity.RemoveAll(r=>r.Channel is not null&&r.Channel!=channel||r.Program is not null&&!programs.Contains(r.Program));
        // Materialize inherited choices on this channel without exporting household rules.
        var inherited=book.Continuity.Where(r=>r.Channel is null).ToArray();
        foreach(var r in inherited)if(!book.Continuity.Any(x=>x.Channel==channel&&x.Program==r.Program&&x.Blocks==r.Blocks))book.Continuity.Add(r with{Channel=channel});
        book.Continuity.RemoveAll(r=>r.Channel is null);
        if(!book.Continuity.Any(r=>r.Program is null&&r.Blocks==0))book.Continuity.Add(new(){Id="portable-default-continuity",Channel=channel,InOrder=book.DefaultContinuity});
        book.Events.RemoveAll(e=>e.Channel!=channel||e.Programs.Any(p=>!programs.Contains(p))||e.EpisodeItemIds.Any(i=>!ids.Contains(i))||e.ResolvedItemIds.Any(i=>!ids.Contains(i))||e.MovieItemId is {} movie&&!ids.Contains(movie));
        book.RemovedEvents.Clear();book.AutomaticEvents.ChannelPreferences.RemoveAll(c=>c.Channel!=channel);
        book.AutomaticEvents.ShowPreferences=book.AutomaticEvents.ShowPreferences.Where(p=>programs.Contains(p.Key)).ToDictionary();
        book.AutomaticEvents.ShowOrders=book.AutomaticEvents.ShowOrders.Where(p=>programs.Contains(p.Key)).ToDictionary();
        book.AutomaticEvents.Channels=[channel];
        return book with{Revision=0};
    }
    static IEnumerable<NetworkBumper> AttachedBumpers(ChannelBranding branding) =>
        branding.Scheduled.Select(b=>b.OpeningBumper).OfType<NetworkBumper>()
            .Concat((branding.Archive?.Videos??[]).SelectMany(v=>v.PreShowBumpers).Select(b=>b.Video));
    static CommercialItem[] SelectedFiller(CommercialLibrary library,string id)
    {
        var selected=CommercialSelections.Channel(library,id).ExportFiller.ToHashSet();
        return CommercialSelections.ForChannel(library,id,false).Where(f=>selected.Contains(f.Id)).ToArray();
    }
    public (int Bumpers,int Filler) ExportCounts(string id)
    {
        var branding=Branding.Load(id);
        return (branding is null?0:AttachedBumpers(PortableBranding(branding)).DistinctBy(b=>b.ArchiveSource?.Id??b.Asset).Count(),
            SelectedFiller(CloneCommercials.Load(),id).Length);
    }

    static string PackageMedia(string folder,string asset)
    {
        var path=new NetworkBumperAssets(Path.Combine(folder,"Media")).PathFor(asset);
        var file=new FileInfo(path);
        if(!file.Exists || (file.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Missing or linked channel media: "+asset);
        for(var dir=file.Directory;dir!=null && !string.Equals(dir.FullName,Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase);dir=dir.Parent)
            if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked channel media folder.");
        return file.FullName;
    }

    public async Task<string> ExportChannelAsync(string id,string? destination=null,string? name=null)
    {
        var channel=await GetAsync(id)??throw new IOException("The selected channel no longer exists.");
        var original=Branding.Load(id)??new("",TimeZoneInfo.Local.Id,null,[]);
        var portable=PortableBranding(original);
        if(portable.Archive is {} inventory)
            portable=portable with{Archive=inventory with{Videos=inventory.Videos.Select(v=>string.IsNullOrEmpty(v.ProgramKey)?v with{ProgramKey=ArchiveSchedulerLibrary.Key(id,v).Split('/')[^1]}:v).ToArray()}};
        var library=CloneCommercials.Load();
        var filler=SelectedFiller(library,id).Select(i=>i with{RegistrationFile=null,TunarrId=null,Size=0,ModifiedTicks=0,ChannelSeasons=[]}).ToArray();
        var settings=CommercialSelections.Channel(library,id) with{ExportFiller=[],Overall=new("legacy"),Blocks=[],GeneralFileExclusions=[],CommercialsPerBreak=CommercialSelections.BreakCount(library,id)};
        var rules=PortableRules(new SchedulerPlaybookStore(SharingPlaybook).Load(),id,portable.Archive?.Videos??[]);
        var tags=(portable.Archive?.Videos??[]).SelectMany(v=>v.Tags.Concat(v.ProgramTags).Concat(v.RemovedTags)).Concat(filler.SelectMany(i=>i.SeasonalTags)).ToHashSet();
        var seasons=new SeasonalCalendarStore(SharingSeasons).Load().Windows.Where(w=>tags.Contains("seasonal:"+w.Id)).ToArray();
        var notes=new List<string>();if(original.Archive?.Videos.Any(v=>v.IsLibrary)==true||original.Music?.Tracks.Any(t=>t.Archive is null)==true)notes.Add("Local programs and music tracks are not included.");
        if(original.Iptv is not null)notes.Add("Private IPTV connection settings are not included; add the source after importing.");
        var package=new CustomChannelPackage(portable.Archive?.ClubhouseLinks==true?6:portable.Archive?.KidsLinks==true?5:portable.Archive?.AtlasRarity!=null?4:original.Music is null?1:3,id,name??channel["name"]!.ToString(),channel["number"]!.GetValue<int>(),channel["stealth"]?.GetValue<bool>()??false,HideDuringKidMode(id),portable){MusicPlaylist=SharedMusicPlaylist.Export(original.Music),Description=ReadPolicy(id)?["channelDescription"]?.ToString()??channel["description"]?.ToString()??"",Filler=filler,FillerSettings=settings,Rules=rules,Seasons=seasons,Notes=notes.ToArray()};
        EnsureSharingFolders();var folder=destination??Path.Combine(SharingRoot,"Exported Channels",SafeName(package.Name));
        if(Directory.Exists(folder)){if(destination is not null)throw new IOException("That export folder already exists.");var basis=folder;int n=2;while(Directory.Exists(folder))folder=basis+" "+n++;}
        var staging=folder+"."+Guid.NewGuid().ToString("N")+".tmp";Directory.CreateDirectory(staging);
        try{
            var media=new NetworkBumperAssets(Path.Combine(staging,"Media"));
            foreach(var b in AttachedBumpers(portable).Where(b=>b.ArchiveSource is null).DistinctBy(b=>b.Asset))
            {
                var asset=await media.ImportAsync(Branding.Bumpers.PathFor(b.Asset),default);
                if(asset!=b.Asset)throw new IOException("The attached bumper file has changed: "+b.Title);
            }
            for(int i=0;i<filler.Length;i++)
                if(filler[i].ArchiveSource is null)
                    filler[i]=filler[i] with{Path=await media.ImportAsync(filler[i].Path,default)};
            if(package.FormatVersion==1&&Directory.Exists(media.Root))package=package with{FormatVersion=2};
            Directory.CreateDirectory(Path.Combine(staging,"Images"));
            if(channel["icon"]?["path"]?.ToString() is {Length:>0} logo){
                try{
                    using var response=await _http.GetAsync(logo,HttpCompletionOption.ResponseHeadersRead);response.EnsureSuccessStatusCode();
                    await response.Content.LoadIntoBufferAsync(8*1024*1024);
                    var logoStore=new ChannelBugAssets(Path.Combine(staging,"Images"));var logoId=logoStore.Import(await response.Content.ReadAsByteArrayAsync());package=package with{LogoAsset=logoId};
                }catch(Exception ex) when(ex is HttpRequestException or IOException or ArgumentException or OperationCanceledException){System.Diagnostics.Trace.WriteLine("Optional logo not available for export: "+ex.Message);}
            }
            foreach(var asset in portable.Assets.Append(package.MusicPlaylist?.Appearance.Logo).OfType<string>().Distinct())if(asset!=package.LogoAsset && File.Exists(Branding.Images.PathFor(asset)))File.Copy(Branding.Images.PathFor(asset),Path.Combine(staging,"Images",asset));
            using var exportLock=LockChannelExports(id);
            var edition=StampExport(id,package);
            package=edition.Package;
            File.WriteAllText(Path.Combine(staging,"channel.json"),JsonSerializer.Serialize(package,PackageJson));
            // Read back through the same validator used by recipients.
            ReadPackage(staging);SaveExportVersion(id,edition.Version);Directory.Move(staging,folder);return folder;
        }finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
    }
    public static CustomChannelPackage ReadPackage(string folder)
    {
        var path=Path.Combine(Path.GetFullPath(folder),"channel.json");if(!File.Exists(path)||new FileInfo(path).Length>32*1024*1024)throw new IOException("Choose a channel folder containing channel.json (up to 32 MB).");
        var p=JsonSerializer.Deserialize<CustomChannelPackage>(File.ReadAllText(path),PackageJson)??throw new IOException("The channel package is empty.");
        if(p.ChannelVin.HasValue ? p.ChannelVin==Guid.Empty || p.ChannelVersion<1 : p.ChannelVersion!=0)throw new IOException("Invalid channel VIN or version.");
        if((p.FormatVersion==6)!=(p.Branding.Archive?.ClubhouseLinks==true) || (p.FormatVersion==6)!=(p.ChannelVin==ClubhouseMax.Vin))
            throw new IOException("Cartoon Clubhouse Max links require the matching starter package.");
        if((p.FormatVersion==5)!=(p.Branding.Archive?.KidsLinks==true) || (p.FormatVersion==5)!=(p.ChannelVin==KidsSources.Vin))
            throw new IOException("Y2K Kids links require the Y2K Kids package and a compatible Host.");
        if((p.FormatVersion is 4 or 5 or 6)!=(p.Branding.Archive?.AtlasRarity!=null) || (p.FormatVersion==4)!=(p.ChannelVin==AtlasLinks.Vin))
            throw new IOException("Atlas links require the Atlas package and a compatible Host.");
        if(p.FormatVersion is not(1 or 2 or 3 or 4 or 5 or 6) || (p.MusicPlaylist is not null)!=(p.FormatVersion==3))throw new IOException("This channel package needs a compatible Y2Kable version.");
        if(p.ChannelVin.HasValue && p.Branding.Archive?.Videos.Any(v=>string.IsNullOrEmpty(v.ProgramKey))==true)throw new IOException("A versioned package must include a persistent identity for each Program.");
        if(!Guid.TryParse(p.SourceChannel,out _)||string.IsNullOrWhiteSpace(p.Name)||p.Name.Length>120||p.Name.Any(char.IsControl)||p.Number is <1 or >9999)throw new IOException("Invalid channel identity.");
        if(p.Branding.Archive?.Videos.Any(v=>v.IsLibrary)==true||p.Branding.Iptv is not null||p.Branding.Music is not null)throw new IOException("Portable channels cannot contain private media paths or IPTV credentials.");
        if(p.LogoAsset is not null&&!ChannelBugAssets.IsId(p.LogoAsset))throw new IOException("Invalid logo reference.");
        p.Branding.Validate();p.Rules.Validate();foreach(var season in p.Seasons)season.Validate();
        if(p.Filler.Length>10000||p.Filler.Select(i=>i.Id).Distinct().Count()!=p.Filler.Length)throw new IOException("Invalid filler list.");
        foreach(var item in p.Filler)
        {
            if(item.ArchiveSource is {} remote){remote.Validate();if(!item.HasValidArchiveIdentity())throw new IOException("Invalid Internet Archive filler.");}
            else if(p.FormatVersion>=2 && NetworkBumperAssets.IsId(item.Path) && item.Id.Length==64 && item.Id.All(Uri.IsHexDigit))
                PackageMedia(folder,item.Path);
            else throw new IOException("Invalid packaged filler.");
            if(!double.IsFinite(item.DurationMs)||item.DurationMs is <1000 or >86400000)throw new IOException("Invalid filler duration.");
            foreach(var rule in item.Rules)rule.Validate();
        }
        if(p.FormatVersion>=2)
            foreach(var asset in AttachedBumpers(p.Branding).Where(b=>b.ArchiveSource is null).Select(b=>b.Asset).Distinct())PackageMedia(folder,asset);
        // Discard derived schedules and local registration data supplied by older exporters.
        var portable=PortableBranding(p.Branding,p.FormatVersion>=2) with{Music=p.MusicPlaylist?.Import()};portable.Validate();
        return p with{Branding=portable,Filler=p.Filler.Select(i=>i with{RegistrationFile=null,TunarrId=null,ChannelSeasons=[]}).ToArray(),Rules=PortableRules(p.Rules,p.SourceChannel,p.Branding.Archive?.Videos??[])};
    }
    public async Task<CustomChannelSelection> PrepareCustomChannelAsync(string folder)
    {
        var package=ReadPackage(folder);var used=(await CloneChoicesAsync()).Select(c=>c.Number!.Value).ToHashSet();
        return new(Path.GetFullPath(folder),package,used.Contains(package.Number)?NearestFreeNumber(package.Number,used):package.Number);
    }
    public Task<string> ImportCustomChannelAsync(CustomChannelSelection selection,ChannelEditDraft draft,string? assignedId=null,Action<string>? registered=null)
        => ImportPackageAsync(selection,draft,assignedId,registered,false);

    private async Task<string> ImportPackageAsync(CustomChannelSelection selection,ChannelEditDraft draft,string? assignedId,Action<string>? registered,bool requirePackagedMedia, string? target=null, bool programmingOnly=false, bool uniqueInstall=false,bool allowEarlier=false)
    {
        // Re-read to detect edits after review. No writes occur in PrepareCustomChannelAsync.
        if(JsonSerializer.Serialize(ReadPackage(selection.Folder))!=JsonSerializer.Serialize(selection.Package))throw new IOException("The package changed. Select it again before importing.");
        if(string.IsNullOrWhiteSpace(draft.Name)||draft.Name.Length>120||draft.Number is <1 or >9999)throw new ArgumentException("Enter a channel name and an available number from 1 to 9999.");
        if(selection.Package.FormatVersion is 4 or 5 or 6){
            var max=selection.Package.FormatVersion==6;
            var kids=selection.Package.FormatVersion==5;
            var missing=new List<string>();
            foreach(var source in max?ClubhouseMax.Required:kids?KidsSources.Required:AtlasLinks.Required){
                var choices=await CloneChoicesAsync();
                var existing=choices.Where(c=>c.Id!=null&&AtlasLinks.Package(c.Id,_root)==source.Vin)
                    .OrderBy(c=>c.Id,StringComparer.Ordinal).FirstOrDefault();
                if(existing?.Id is {} key){
                    if(Branding.Load(key)?.Archive is not {AtlasRarity:null} library ||
                        kids && !KidsSources.HasRequiredPrograms(source.Vin,library) ||
                        max && !library.Videos.Any(v=>v.ImportOrigin?.ChannelId==Guid.Parse(key)&&ClubhouseMax.Eligible(v)))
                        throw new IOException($"Update or restore {source.Name} before adding {selection.Package.Name}. Required Programs are missing.");
                    continue;
                }
                if(max)throw new IOException("Install the Internet Archive Cartoon Clubhouse before Cartoon Clubhouse Max.");
                var folder=Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.Load().HouseholdServerExecutable)!,"Starter Channels",source.Name);
                var starter=ReadPackage(folder);
                if(starter.ChannelVin!=source.Vin || kids && (starter.Branding.Archive is not {} a0 || !KidsSources.HasRequiredPrograms(source.Vin,a0)))
                    throw new IOException($"Restore the {source.Name} starter package before adding {selection.Package.Name}.");
                missing.Add(folder);
            }
            foreach(var folder in missing)await ApplyChannelEditionAsync(folder,"install-if-missing");
            if(missing.Count>0&&target is null&&(uniqueInstall||kids&&(await CloneChoicesAsync()).Any(c=>c.Number==draft.Number)))
                draft=draft with{Number=(await PrepareCustomChannelAsync(selection.Folder)).SuggestedNumber};
        }
        if(selection.Package.ChannelVin.HasValue){
            var retained=Y2Kable.Sharing.ChannelPackageFiles.RetainFolder(SharingRoot,selection.Folder,CancellationToken.None);
            if(JsonSerializer.Serialize(ReadPackage(retained))!=JsonSerializer.Serialize(selection.Package))
                throw new IOException("The package changed. Select it again before importing.");
            selection=selection with{Folder=retained};
        }
        var package=Copy(selection.Package);var channel=target is null?await NewAsync():Editable(await GetAsync(target)??throw new IOException("Channel is unavailable."));var id=target??assignedId??channel["id"]!.ToString();channel["id"]=Guid.Parse(id).ToString();
        var priorChannel=target is null?null:Editable(channel);
        var published=false;
        var map=new Dictionary<string,string>{{package.SourceChannel,id}};
        foreach(var video in package.Branding.Archive?.Videos??[])map[ArchiveSchedulerLibrary.Key(package.SourceChannel,video)]=ArchiveSchedulerLibrary.Key(id,video);
        foreach(var r in package.Rules.DailyRules)map[r.Id]=Guid.NewGuid().ToString();foreach(var r in package.Rules.Events)map[r.Id]=Guid.NewGuid().ToString();foreach(var r in package.Rules.Continuity)map[r.Id]=Guid.NewGuid().ToString();
        var seasons=new SeasonalCalendarStore(SharingSeasons).Load();var added=new List<SeasonalWindow>();
        foreach(var season in package.Seasons){var same=seasons.Windows.FirstOrDefault(w=>w==season);if(same is not null)continue;var key=seasons.Windows.Any(w=>w.Id==season.Id)?Guid.NewGuid().ToString():season.Id;map["seasonal:"+season.Id]="seasonal:"+key;map[season.Id]=key;added.Add(season with{Id=key});}
        package=Remap(package,map);
        var before=target is null?null:ClassifyAuthorPrograms(id,channel["name"]!.ToString(),Branding.Load(id));
        var branding=package.Branding;
        if(programmingOnly)
        {
            branding=MergeProgramming(before??new ChannelBranding("",TimeZoneInfo.Local.Id,null,[]),branding,id,draft.Name);
            package=package with{Filler=[],LogoAsset=null};
        }
        var availableAssets=new Dictionary<string,byte[]>();
        foreach(var asset in branding.Assets.Append(package.LogoAsset).OfType<string>().Distinct()){var path=Path.Combine(selection.Folder,"Images",asset);if(File.Exists(path)&&new FileInfo(path).Length<=8*1024*1024)availableAssets[asset]=File.ReadAllBytes(path);}
        if(!programmingOnly)branding=branding with{DefaultAsset=branding.DefaultAsset is {} primary&&availableAssets.ContainsKey(primary)?primary:null,Scheduled=branding.Scheduled.Select(b=>b.Asset is {} art&&availableAssets.ContainsKey(art)?b:b with{Id=b.Key,Asset=null}).ToArray()};
        var validBlocks=branding.Scheduled.Select(b=>b.Key).ToHashSet();
        if(!programmingOnly && branding.Archive is {} archive)branding=branding with{Archive=archive with{Videos=archive.Videos.Select(v=>v with{PreShowBumpers=v.PreShowBumpers.Where(b=>b.NetworkKey is null||validBlocks.Contains(b.NetworkKey)).ToArray()}).ToArray()}};
        // Optional bumper registration failure must not prevent valid programming.
        var bumperCache=new Dictionary<string,NetworkBumper?>();
        async Task<NetworkBumper?> Bumper(NetworkBumper? b){
            if(b is null)return null;
            if(b.ArchiveSource is null)
            {
                if(!bumperCache.TryGetValue(b.Asset,out var local))
                {
                    var path=PackageMedia(selection.Folder,b.Asset);
                    var asset=await Branding.Bumpers.ImportAsync(path,default);
                    if(asset!=b.Asset)throw new IOException("The packaged bumper does not match its contents: "+b.Title);
                    local=await new NetworkBumperService(Branding).PrepareAsync(Branding.Bumpers.PathFor(asset));
                    bumperCache.Add(asset,local);
                }
                return local! with{Title=b.Title};
            }
            var key=b.ArchiveSource.Id+":"+b.DurationMs.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(bumperCache.TryGetValue(key,out var cached))return cached is null?null:cached with{Title=b.Title};
            try{return bumperCache[key]=await new NetworkBumperService(Branding).PrepareArchiveAsync(b.ArchiveSource,b.Title,b.DurationMs);}
            catch(Exception ex) when(!requirePackagedMedia && ex is (IOException or HttpRequestException or OperationCanceledException)){System.Diagnostics.Trace.WriteLine("Optional imported bumper unavailable: "+ex.Message);bumperCache[key]=null;return null;}
        }
        // Stage the full set before Tunarr begins indexing. An overlapping scan can be dropped.
        if(!programmingOnly && branding.Archive is {KidsLinks:true} kidsArchive){
            var staged=new NetworkBumperService(Branding);
            var spots=kidsArchive.Videos.SelectMany(v=>v.PreShowBumpers).Select(p=>p.Video)
                .Concat(kidsArchive.LinkedBumpers?.Values.AsEnumerable() ?? [])
                .Where(v=>v.ArchiveSource!=null).DistinctBy(v=>(v.ArchiveSource!.Id,v.DurationMs));
            foreach(var spot in spots){
                try{await staged.StageArchiveAsync(spot.ArchiveSource!,spot.Title,spot.DurationMs);}
                catch(Exception ex) when(!requirePackagedMedia && ex is (IOException or HttpRequestException or OperationCanceledException)){
                    System.Diagnostics.Trace.WriteLine("Optional bumper staging failed: "+ex.Message);
                }
            }
        }
        if(!programmingOnly && branding.Archive is {LinkedBumpers: {} promos} linked){
            var prepared=new Dictionary<string,NetworkBumper>();
            foreach(var pair in promos)if(await Bumper(pair.Value) is {} registeredSpot)prepared[pair.Key]=registeredSpot;
            branding=branding with{Archive=linked with{LinkedBumpers=prepared}};
        }
        var blocks=new List<ScheduledChannelBug>();foreach(var b in programmingOnly?Array.Empty<ScheduledChannelBug>():branding.Scheduled)blocks.Add(b with{OpeningBumper=await Bumper(b.OpeningBumper)});if(!programmingOnly)branding=branding with{Scheduled=blocks.ToArray()};
        if(!programmingOnly && branding.Archive is {} a){var videos=new List<ArchiveVideo>();foreach(var v in a.Videos){var bumpers=new List<ProgramBumper>();foreach(var b in v.PreShowBumpers)if(await Bumper(b.Video) is {} ready)bumpers.Add(b with{Video=ready});videos.Add(v with{PreShowBumpers=bumpers.ToArray()});}branding=branding with{Archive=a with{Videos=videos.ToArray()}};}
        await ProgramImportService.MutationGate.WaitAsync();
        var copiedFiller=new List<string>();var created=false;var installedImages=new List<string>();var backup=Path.Combine(_root,"backups","import-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(backup);var journal=new CloneFileJournal(backup);
        try{
            Directory.CreateDirectory(_root);
            using var packageLock=new FileStream(Path.Combine(_root,"channel-package.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            var previous=await CloneChoicesAsync();
            if(uniqueInstall && (await InstalledChannelsAsync(selection.Package)).Length>0)throw new IOException("This channel is already installed.");
            if(target is not null)
            {
                CheckUpdate(target,selection.Package,programmingOnly,allowEarlier);
                if(!JsonNode.DeepEquals(Editable(await GetAsync(target)??throw new IOException("Channel is unavailable.")),priorChannel)||HideDuringKidMode(target)!=draft.HideDuringKidMode)throw new IOException("Channel settings changed. Reopen the update.");
                if(Branding.Load(id)?.Revision!=before?.Revision)throw new IOException("Channel changed. Reopen the update.");
            }
            else if(previous.Any(c=>c.Number==draft.Number))throw new IOException("That channel number is already in use. Choose another number.");
            channel["name"]=draft.Name.Trim();channel["number"]=draft.Number;channel["stealth"]=true;
            if(target is null)using(var response=await _http.PostAsJsonAsync("/api/channels",new{type="new",channel})){
                response.EnsureSuccessStatusCode();var returned=await response.Content.ReadFromJsonAsync<JsonObject>();
                var actual=returned?["id"]?.ToString();
                if(!Guid.TryParse(actual,out _)||previous.Any(c=>c.Id==actual))throw new IOException("The media engine did not confirm a new channel identity.");
                var nativeMap=new Dictionary<string,string>{{id,actual!}};
                foreach(var video in package.Branding.Archive?.Videos??[])nativeMap[ArchiveSchedulerLibrary.Key(id,video)]=ArchiveSchedulerLibrary.Key(actual!,video);
                id=actual!;created=true;channel=Editable(returned!);registered?.Invoke(id);File.WriteAllText(Path.Combine(backup,"created-channel.txt"),id);
                package=Remap(package,nativeMap);branding=Remap(branding,nativeMap);
            }
            var origin = new ChannelImportOrigin(Guid.Parse(id), draft.Name.Trim());
            if (!programmingOnly && branding.Archive is { } importedArchive)
                branding = branding with { Archive = importedArchive with {
                    Videos = importedArchive.Videos.Select(v => v with { ImportOrigin = origin }).ToArray()
                }};
            var library = CloneCommercials.Load();
            // Only reclaim registrations from this package's own retired installation.
            var retired=target is null && package.ChannelVin.HasValue && Directory.Exists(Branding.Root)
                ? Directory.EnumerateFiles(Branding.Root,"*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                    .Where(x=>Guid.TryParse(x,out _) && x!=id && !previous.Any(c=>c.Id==x))
                    .Select(x=>(Id:x,Value:Branding.Load(x))).Where(x=>x.Value?.RetainedPackage==package.ChannelVin && x.Value?.Archive==null).ToArray()
                : [];
            var reclaimed=new HashSet<string>();
            var retiredIds=retired.Select(x=>Guid.Parse(x.Id)).ToHashSet();
            var matches=(branding.Archive?.Videos??[]).Select(v=>(v.ProgramKey,v.Id)).ToHashSet();
            foreach(var (key,shelf) in retired){
                var leftover=shelf!.LibraryOnly.Where(v=>!matches.Contains((v.ProgramKey,v.Id))).ToArray();
                var path=Branding.PathFor(key);
                if(Branding.Load(key)?.Revision!=shelf.Revision)throw new IOException("Retained programming changed. Retry the import.");
                var unusedSpots=library.Items.Any(v=>v.ImportOrigin?.ChannelId==Guid.Parse(key) && v.Rules.Length==0 && !package.Filler.Any(s=>s.Path==v.Path));
                if(leftover.Length>0 || unusedSpots)journal.Write(path,JsonSerializer.Serialize(shelf with{LibraryOnly=leftover,Revision=Guid.NewGuid().ToString("N")}));
                else {journal.Capture(path);File.Delete(path);journal.RecordWritten(path);}
            }
            var importedFiller=new List<CommercialItem>();
            foreach(var item in package.Filler)
            {
                var rules=item.Rules.Select(rule=>new CommercialRule(false,[id],rule.Blocks)).ToArray();
                if(item.ArchiveSource is not null)
                {
                    if(retiredIds.Count!=0 && library.Items.FirstOrDefault(v=>v.ImportOrigin is {} previousOrigin && retiredIds.Contains(previousOrigin.ChannelId) && v.Rules.Length==0 && v.Path==item.Path && !reclaimed.Contains(v.Id)) is {} prior){
                        reclaimed.Add(prior.Id);
                        importedFiller.Add(prior with{ImportOrigin=origin,Rules=rules});continue;
                    }
                    importedFiller.Add(item with{Id=Guid.NewGuid().ToString("N"),ImportOrigin=origin,Rules=rules});
                    continue;
                }
                var mediaFolder=Path.Combine(CloneCommercials.Root,"Shared Channel Filler",id,Path.GetFileName(backup));
                Directory.CreateDirectory(mediaFolder);
                var path=Path.Combine(mediaFolder,item.Id+Path.GetExtension(item.Path));
                using(var input=File.OpenRead(PackageMedia(selection.Folder,item.Path)))
                {
                    using var output=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                    copiedFiller.Add(path);
                    await input.CopyToAsync(output);
                    output.Position=0;
                    var digest=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(output));
                    if(!digest.Equals(item.Path[..64],StringComparison.OrdinalIgnoreCase))throw new IOException("The packaged filler does not match its contents: "+item.Title);
                }
                var inspected=await new CommercialScanner(CommercialScanner.FindProbe()).ScanFilesAsync(new("",[],[]),[path]);
                var local=inspected.Items.Single();
                if(!local.Ready)throw new IOException("The packaged filler could not be played: "+item.Title);
                importedFiller.Add(local with{ImportOrigin=origin,Title=item.Title,Rules=rules,SeasonalTags=item.SeasonalTags});
            }
            var config=(package.FillerSettings??new(id,new("manual"),[])) with{
                ChannelId=id,ExportFiller=importedFiller.Select(i=>i.Id).ToArray(),Overall=new("manual"),
                Blocks=CommercialSelections.Blocks.ToDictionary(bit=>bit,bit=>new CommercialSelection("manual",null,
                    importedFiller.Where(i=>i.Rules.Any(r=>(r.Blocks&bit)!=0)).Select(i=>i.Id).ToArray())),
                GeneralExcludedBlocks=package.FillerSettings?.GeneralExcludedBlocks??31,GeneralFileExclusions=[]};
            var groupId=library.MidrollFillerId;
            if(importedFiller.Count>0)
            {
                using var commercials=new CommercialService(new HttpClient{BaseAddress=_http.BaseAddress,Timeout=TimeSpan.FromSeconds(90)},CloneCommercials);
                var incoming=new CommercialLibrary("",[],importedFiller.ToArray()){Channels=[config],MidrollFillerId=groupId};
                try
                {
                    CommercialLibrary prepared;
                    try{prepared=await commercials.PrepareAsync(incoming,null,CancellationToken.None,new HashSet<string>{id});}
                    catch(IOException) when(requirePackagedMedia){prepared=await commercials.PrepareAsync(incoming,null,CancellationToken.None,new HashSet<string>{id});}
                    importedFiller=prepared.Items.ToList();groupId=prepared.MidrollFillerId;
                }
                catch(Exception ex) when(!requirePackagedMedia && ex is (IOException or HttpRequestException or OperationCanceledException))
                {System.Diagnostics.Trace.WriteLine("Imported filler awaiting recheck: "+ex.Message);}
            }
            if(target is not null && !programmingOnly)library=DetachChannelFiller(library,id);
            var merged=library with{Items=library.Items.Where(i=>!reclaimed.Contains(i.Id)).Concat(importedFiller).ToArray(),Channels=library.Channels.Append(config).ToArray(),MidrollFillerId=groupId};
            var existingBook=new SchedulerPlaybookStore(SharingPlaybook).Load();var book=programmingOnly?Copy(existingBook):MergeRules(target is null?existingBook:WithoutChannelRules(existingBook,id),package.Rules,id);
            if(target is not null && !programmingOnly)
            {
                DetachLibraryAssignments(id,journal);
                branding=branding with{LibraryOnly=(before?.LibraryOnly??[]).Concat((before?.Archive?.Videos??[]).Where(v=>!v.IsLibrary && v.ImportOrigin?.ChannelId!=Guid.Parse(id))).DistinctBy(v=>(v.ProgramKey,v.Id)).ToArray()};
            }
            foreach(var (asset,bytes) in availableAssets){var existed=File.Exists(Branding.Images.PathFor(asset));var actual=Branding.Images.Import(bytes);if(!existed)installedImages.Add(Branding.Images.PathFor(actual));if(actual!=asset)throw new IOException("The channel artwork identity does not match its contents.");}
            if(added.Count>0)journal.Write(SharingSeasons,JsonSerializer.Serialize(new SeasonalCalendar{Windows=seasons.Windows.Concat(added).ToArray()},PackageJson));
            if(programmingOnly && before is not null)RemoveOrphanedProgramRules(book,id,before,branding);
            if(!programmingOnly||JsonSerializer.Serialize(book)!=JsonSerializer.Serialize(existingBook)){journal.Capture(SharingPlaybook);new SchedulerPlaybookStore(SharingPlaybook).Save(book,existingBook.Revision);journal.RecordWritten(SharingPlaybook);}
            var savedLibrary=library;
            if(!programmingOnly){journal.Capture(CloneCommercials.FilePath);savedLibrary=CloneCommercials.Save(merged,library.Revision);journal.RecordWritten(CloneCommercials.FilePath);}
            if(branding.Archive is {} remote)branding=branding with{Archive=ArchiveScheduling.BuildScheduled(id,remote,branding,savedLibrary,DateTimeOffset.Now,null,false,book,[],Branding.Root)};
            channel["name"]=draft.Name.Trim();channel["number"]=draft.Number;channel["stealth"]=true;
            if(package.Description.Length>0)channel["description"]=package.Description;
            if(package.LogoAsset is {} logo&&availableAssets.ContainsKey(logo))channel["icon"]!["path"]=Y2KableRuntimeConfig.Load().HouseholdServerUrl.TrimEnd('/')+"/api/v1/branding/images/"+logo;

            if(branding.Music is {} music)branding=branding with{Music=MusicBroadcast.Stage(before?.Music,music,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())};
            journal.Capture(Branding.PathFor(id));Branding.Save(id,branding,before?.Revision);journal.RecordWritten(Branding.PathFor(id));
            var policy=ReadPolicy(id)??new JsonObject{["id"]=id};
            policy["hideDuringKidMode"]=draft.HideDuringKidMode;
            policy["importedChannel"]=true;
            policy["channelVin"]=selection.Package.ChannelVin?.ToString("D")??id;
            policy["highestChannelVersion"]=Math.Max(policy["highestChannelVersion"]?.GetValue<int>()??Math.Max(policy["fullVersion"]?.GetValue<int>()??0,policy["programmingVersion"]?.GetValue<int>()??0),selection.Package.ChannelVersion);
            policy["programmingVersion"]=selection.Package.ChannelVersion;
            if(!programmingOnly){
                policy["fullVersion"]=selection.Package.ChannelVersion;
                policy["channelDescription"]=package.Description;
            }
            journal.Write(PolicyPath(id),policy.ToJsonString());
            if(!programmingOnly){
                var final=Editable(await GetAsync(id)??throw new IOException("The imported channel could not be verified."));
                final["name"]=draft.Name.Trim();final["stealth"]=draft.Hidden;final["description"]=package.Description;
                final["icon"]=package.LogoAsset is null ? new JsonObject{["path"]="",["width"]=0,["duration"]=0,["position"]="bottom-right"} : channel["icon"]?.DeepClone();
                published=true;
                using var publish=await _http.PutAsJsonAsync("/api/channels/"+id,final);publish.EnsureSuccessStatusCode();
            }
            File.WriteAllText(Path.Combine(backup,"complete.txt"),id);return id;
        }catch(Exception error){var failures=journal.Rollback();if(published && priorChannel is not null)try{using var restore=await _http.PutAsJsonAsync("/api/channels/"+id,priorChannel);restore.EnsureSuccessStatusCode();}catch(Exception ex){failures.Add(ex.Message);}foreach(var file in copiedFiller)try{File.Delete(file);}catch(IOException ex){failures.Add(ex.Message);}if(created)try{using var response=await _http.DeleteAsync("/api/channels/"+id);response.EnsureSuccessStatusCode();}catch(Exception ex){failures.Add(ex.Message);}foreach(var image in installedImages)try{File.Delete(image);}catch(IOException){}if(failures.Count>0)throw new IOException("Import failed; recovery details were kept in "+backup+". "+string.Join("; ",failures),error);throw;}
        finally{ProgramImportService.MutationGate.Release();}
    }
    static T Remap<T>(T value,Dictionary<string,string> map)
    {
        JsonNode? Walk(JsonNode? node){if(node is JsonValue v&&v.TryGetValue<string>(out var text))return JsonValue.Create(map.GetValueOrDefault(text,text));if(node is JsonArray array)return new JsonArray(array.Select(Walk).ToArray());if(node is JsonObject obj){var output=new JsonObject();foreach(var kv in obj)output[map.GetValueOrDefault(kv.Key,kv.Key)]=Walk(kv.Value);return output;}return node?.DeepClone();}
        return Walk(JsonSerializer.SerializeToNode(value))!.Deserialize<T>()!;
    }
    static SchedulerPlaybook MergeRules(SchedulerPlaybook before,SchedulerPlaybook addition,string channel)
    {
        var book=Copy(before);book.DailyRules.AddRange(addition.DailyRules);book.DailyChannels.AddRange(addition.DailyChannels);book.Continuity.AddRange(addition.Continuity);book.Events.AddRange(addition.Events);
        book.AutomaticEvents.ChannelPreferences.AddRange(addition.AutomaticEvents.ChannelPreferences.Where(p=>p.Channel==channel));
        foreach(var pair in addition.AutomaticEvents.ShowPreferences)book.AutomaticEvents.ShowPreferences.TryAdd(pair.Key,pair.Value);
        foreach(var pair in addition.AutomaticEvents.ShowOrders)book.AutomaticEvents.ShowOrders.TryAdd(pair.Key,pair.Value);
        book.Validate();return book;
    }
}
