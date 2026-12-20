using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Y2Kable.Core;
public sealed record ArchiveVideo(string Item,string File,string Title,string Description,double DurationMs,int? Season=null,int? Episode=null)
{
    public string Show {get;init;}="";public string Category {get;init;}="TV";public string Mode {get;init;}="random-single";public int Frequency {get;init;}=50;public int Blocks {get;init;}=0;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OutOfRotation {get;init;}
    public bool Enabled {get;init;}=true;
    public bool IncludeOnDemand {get;init;}=true;
    public bool Adult => ProgramTags.Concat(Tags).Except(RemovedTags,StringComparer.OrdinalIgnoreCase).Contains("adult",StringComparer.OrdinalIgnoreCase);
    public ChannelImportOrigin? ImportOrigin { get; init; }
    public string ProgramKey {get;init;}="";
    public string Kind {get;init;}="Episode";
    public string SourceRevision {get;init;}="";
    public int? Year {get;init;}
    public string[] Tags {get;init;}=[];
    public string[] ProgramTags {get;init;}=[];
    // A sports series and a game share a Guide color but have different headlines.
    internal bool UsesItemTitle => Category == "Movie" || (Category == "Sports" &&
        !ProgramTags.Contains("presentation:series-title", StringComparer.OrdinalIgnoreCase));
    public string[] RemovedTags {get;init;}=[];
    public ProgramBumper[] PreShowBumpers {get;init;}=[];
    public int?[]? DaypartWeights {get;init;}
    public ArchivePlacement? Placement {get;init;}
    // Missing LibraryFile identifies existing Archive imports without a data migration.
    public string? LibraryFile {get;init;}
    public string? LibraryMediaId {get;init;}
    public bool IsLibrary => LibraryFile is not null;
    // Legacy entries derive their identity from their first URL. Keep that identity across a source swap.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RegistrationId {get;init;}
    public ArchiveVideo ReplaceSource(ArchiveMedia source,double duration){
        source.Validate();
        if(IsLibrary || !double.IsFinite(duration) || duration<1000)throw new ArgumentException("Choose a playable Internet Archive video.");
        var updated=this with{RegistrationId=Id,Item=source.Item,File=source.File,DurationMs=duration,SourceRevision=source.Id};
        updated.Validate();return updated;
    }
    public string Id=>IsLibrary?LibraryMediaId!:RegistrationId??Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Item+"/"+File))).ToLowerInvariant();
    public string Url=>LibraryFile??("https://archive.org/download/"+Uri.EscapeDataString(Item)+"/"+string.Join("/",File.Split('/').Select(Uri.EscapeDataString)));
    public void Validate(){if(RegistrationId!=null && (IsLibrary||!Regex.IsMatch(RegistrationId,"^[a-f0-9]{64}$")))throw new ArgumentException("Invalid registration identity.");ProgramBumper.Validate(PreShowBumpers);if(IsLibrary){if(!Path.IsPathFullyQualified(LibraryFile!)||!Guid.TryParse(LibraryMediaId,out _))throw new ArgumentException("Invalid registered media reference.");}else ArchiveCatalog.Address(Url);
        if(Kind is not("Episode" or "Movie" or "Special")||Tags is null||ProgramTags is null||RemovedTags is null||Tags.Concat(ProgramTags).Concat(RemovedTags).Any(t=>t is null||t.Length>1000)||Tags.Length+ProgramTags.Length+RemovedTags.Length>1000||Season is <0 or >9999||Episode is <1 or >9999||Year is <1880 or >2200||ProgramKey.Length>0&&!Regex.IsMatch(ProgramKey,"^[a-fA-F0-9]{64}$")||DaypartWeights is not null&&(DaypartWeights.Length!=5||DaypartWeights.Any(v=>v is not(null or 0 or 10 or 25 or 50 or 75 or 100)))||Placement is not null&&((!Regex.IsMatch(Placement.AnchorId,"^[a-fA-F0-9]{64}$")&&!Guid.TryParse(Placement.AnchorId,out _))||Placement.Relation is not("Before" or "After")))throw new ArgumentException("Invalid Archive program metadata.");if(string.IsNullOrWhiteSpace(Title)||Title.Length>1000||Show.Length>1000||Description.Length>16000||!double.IsFinite(DurationMs)||DurationMs<1000||DurationMs>86400000)throw new ArgumentException("Each Archive video needs a title and a valid duration between one second and 24 hours.");if(Mode is not("random-single" or "random-pairs" or "sequential")||Frequency is not(10 or 25 or 50 or 75 or 100)||Blocks<0||Blocks>31||Category is not("TV" or "Movie" or "Sports" or "Kids"))throw new ArgumentException("Choose valid Archive program settings.");}
}
public sealed record ArchivePlacement(string AnchorId,string Relation,string AnchorLabel);
public sealed record ArchiveChannel(ArchiveVideo[] Videos)
{
    // Null is an ordinary Archive channel. An empty map uses normal rarity for every linked Program.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,int>? AtlasRarity {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AtlasRevision {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OfflineMode {get;init;}
    // Read old restricted lineups so the Host can restore them without retaining a timer.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long LocalOnlyUntil {get=>0;init{if(value!=0)OfflineMode=true;}}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool KidsLinks {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClubhouseLinks {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,NetworkBumper>? LinkedBumpers {get;init;}
    public long Origin {get;init;}
    public JsonArray Lineup {get;init;}=[];
    public JsonObject Programs {get;init;}=new();
    public string[] Commercials {get;init;}=[];
    public string[] Bumpers {get;init;}=[];
    public NetworkSpan[]? Networks {get;init;}
    public ClockScheduleState? Clock {get;init;}
    public void Validate(){
        if(ClubhouseLinks && (KidsLinks || AtlasRarity is null))throw new ArgumentException("Invalid Cartoon Clubhouse Max links.");
        if(KidsLinks && AtlasRarity is null)throw new ArgumentException("Missing linked Program settings.");
        if(LinkedBumpers is {} spots){
            if(!KidsLinks || spots.Count>100 || spots.Any(p=>!KidsSources.HasProgram(p.Key)||p.Value?.ArchiveSource is null))
                throw new ArgumentException("Invalid linked Program bumper.");
            foreach(var spot in spots.Values)spot.Validate();
        }
        if(AtlasRarity is {} weights && (weights.Count>5000 || weights.Any(p=>p.Key.Length!=64||!p.Key.All(Uri.IsHexDigit)||p.Value is not(10 or 25 or 50 or 75 or 100))))
            throw new ArgumentException("Invalid Atlas frequency settings.");
        if(Videos is null||Videos.Length>5000||Videos.Select(v=>v.Id).Distinct().Count()!=Videos.Length)throw new ArgumentException("Choose no more than 5,000 distinct Archive videos.");foreach(var v in Videos)v.Validate();}
    public PlaybackTimeline Timeline(string channel,long from,long to)
    {
        using var meta=JsonDocument.Parse(new JsonObject{["startTime"]=Origin}.ToJsonString());
        using var list=JsonDocument.Parse(new JsonObject{["lineup"]=Lineup.DeepClone(),["programs"]=Programs.DeepClone(),["totalPrograms"]=Lineup.Count}.ToJsonString());
        var timeline=PlaybackTimeline.Build(channel,Origin+":"+ClockScheduleStore.Hash(Lineup),meta.RootElement,list.RootElement,from,to,Commercials.ToHashSet(),Bumpers.ToHashSet(),Networks);
        var lookup=Videos.ToDictionary(v=>v.Id);return timeline with{Programs=timeline.Programs.Select(p=>p with{UseItemTitle=lookup.TryGetValue(p.Id,out var video)?video.UsesItemTitle:AtlasRarity!=null&&Programs[p.Id]?["atlasCategory"]?.ToString()=="Movie"}).ToArray()};
    }
}
public static class ArchiveCatalog
{
    public static (string Item,string? File) Address(string value)
    {
        var uri=InternetSource.Url(value);if(uri.Host is not("archive.org" or "www.archive.org")||!string.IsNullOrEmpty(uri.UserInfo))throw new ArgumentException("Enter an archive.org item or video URL.");
        var parts=uri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if(parts.Length<2||parts[0] is not("details" or "download")||!Regex.IsMatch(parts[1],"^[A-Za-z0-9_.-]+$")||parts[1] is "." or "..")throw new ArgumentException("Use an archive.org/details/item or archive.org/download/item/video address.");
        var file=parts.Length>2?string.Join('/',parts.Skip(2)):null;if(file is not null&&(file.Split('/').Any(p=>p is "." or "..")||file.Any(char.IsControl)))throw new ArgumentException("Invalid Archive file address.");return(parts[1],file);
    }
    public static async Task<ArchiveVideo[]> Load(string address,CancellationToken token=default){var (item,file)=Address(address);return Parse(await InternetSource.Read("https://archive.org/metadata/"+Uri.EscapeDataString(item),token),item,file);}
    public static async Task<ArchiveVideo[]> LoadAllFiles(string address,CancellationToken token=default){var (item,_)=Address(address);return Parse(await InternetSource.Read("https://archive.org/metadata/"+Uri.EscapeDataString(item),token),item,allFiles:true);}
    public static ArchiveVideo[] Parse(string json,string item,string? selected=null,bool allFiles=false)
    {
        using var document=JsonDocument.Parse(json);var root=document.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||root.TryGetProperty("is_dark",out var dark)&&dark.ToString()=="true"||!root.TryGetProperty("files",out var files)||files.ValueKind!=JsonValueKind.Array)throw new IOException("This Archive item is unavailable or has no file listing.");
        string Text(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)?v.ValueKind==JsonValueKind.Array?string.Join("; ",v.EnumerateArray().Select(x=>x.ToString())):v.ToString():"";
        var metadata=root.TryGetProperty("metadata",out var m)?m:default;var show=Text(metadata,"title");if(show.Length==0)show=item;var summary=Plain(Text(metadata,"description"));
        var playable=files.EnumerateArray().Where(f=>Text(f,"private") is not("true" or "1")&&new[]{".mp4",".m4v",".webm",".ogv",".mkv",".avi",".mpg",".mpeg",".mov"}.Contains(Path.GetExtension(Text(f,"name")).ToLowerInvariant())).ToArray();
        var names=playable.ToDictionary(f=>Text(f,"name"),StringComparer.Ordinal);
        string Original(JsonElement f){var current=Text(f,"name");var seen=new HashSet<string>();while(names.TryGetValue(current,out var at)&&seen.Add(current)){var parent=Text(at,"original");if(parent.Length==0)break;current=parent;}return current;}
        var preferred=selected is null?(allFiles?playable.AsEnumerable():playable.GroupBy(Original).Select(g=>g.OrderBy(f=>Path.GetExtension(Text(f,"name")).Equals(".mp4",StringComparison.OrdinalIgnoreCase)?0:Text(f,"source")=="original"?1:2).First())):playable.Where(f=>Text(f,"name")==selected);
        var results=preferred.Select(f=>{var name=Text(f,"name");var title=Text(f,"title").Trim();
            var extension=Path.GetExtension(name);
            if(title.EndsWith(".ia"+extension,StringComparison.OrdinalIgnoreCase))title=title[..^extension.Length];
            title=ProgramTitlePresentation.StripArchiveSuffix(title);
            if(title.Length==0)title=ProgramTitlePresentation.FromVideoFilename(name);
            var length=Text(f,"length");if(length.Length==0)length=Text(f,"duration");double seconds=0;if(!double.TryParse(length,NumberStyles.Float,CultureInfo.InvariantCulture,out seconds)){var units=length.Split(':');if(units.Length is 2 or 3 && units.All(u=>double.TryParse(u,NumberStyles.Float,CultureInfo.InvariantCulture,out _)))seconds=units.Aggregate(0d,(total,u)=>total*60+double.Parse(u,CultureInfo.InvariantCulture));}
            var episode=Regex.Match(name,@"(?i)\bS(\d{1,4})[ ._-]*E(\d{1,4})\b");return new ArchiveVideo(item,name,title,Plain(Text(f,"description")) is {Length:>0} desc?desc:summary,Math.Max(0,seconds*1000),episode.Success?int.Parse(episode.Groups[1].Value):null,episode.Success?int.Parse(episode.Groups[2].Value):null){Show=show,SourceRevision=Text(f,"md5")+":"+Text(f,"size")+":"+Text(f,"mtime")};}).OrderBy(v=>v.Season).ThenBy(v=>v.Episode).ThenBy(v=>Regex.Replace(v.File,@"\d+",m=>m.Value.PadLeft(12,'0')),StringComparer.OrdinalIgnoreCase).ToArray();
        if(results.Length==0)throw new IOException("No supported video files were found. Restricted items are not imported.");return results;
    }
    static string Plain(string text)=>WebUtility.HtmlDecode(Regex.Replace(text,"<[^>]+>"," ")).Trim() is {} cleaned?cleaned[..Math.Min(16000,cleaned.Length)]:"";
}
