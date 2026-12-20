using System.Text.Json;using System.Security.Cryptography;using System.Text;
namespace Y2Kable.Core;
public sealed record MusicTrack(string Id,string Title,string Artist,string Album,long DurationMs,string? Art=null)
{
 public bool Enabled {get;init;}=true;
 public bool FromPackage {get;init;}
 public ArchiveMedia? Archive {get;init;}
}
public sealed record MusicSlot(MusicTrack Track,long Start,long End);
public sealed record MusicCycle(long Start,long End);
public sealed record MusicAppearance
{
 public string Background {get;init;}="#672B4E";
 public string Accent {get;init;}="#A75477";
 public string Pattern {get;init;}="Soft angles";
 public string Gradient {get;init;}="Diagonal";
 public string? Logo {get;init;}
 public void Validate(){
  if(!System.Text.RegularExpressions.Regex.IsMatch(Background??"","^#[0-9a-fA-F]{6}$")||!System.Text.RegularExpressions.Regex.IsMatch(Accent??"","^#[0-9a-fA-F]{6}$"))throw new ArgumentException("Choose valid music background colors.");
  if(Pattern is not ("Soft angles" or "Wide bands" or "Soft curves")||Gradient is not ("Diagonal" or "Horizontal" or "Vertical"))throw new ArgumentException("Choose a music background pattern and gradient.");
  if(Logo is not null&&!ChannelBugAssets.IsId(Logo))throw new ArgumentException("Choose a valid channel logo.");
 }
}
public sealed record MusicBroadcast(long Anchor,MusicTrack[] Tracks){
 public MusicAppearance Appearance {get;init;}=new();
 public string Description {get;init;}="";
 public bool AutoShuffle {get;init;}
 // One snapshot keeps the current airing intact while an editor revises the next.
 public MusicBroadcast? Previous {get;init;}
 public long Duration=>Tracks.Where(t=>t.Enabled).Sum(t=>t.DurationMs);
 public void Validate()
 {
  if(Previous?.Previous is not null)throw new ArgumentException("Invalid pending music schedule.");
  Previous?.Validate();
  if(Description is null||Description.Length>4000)throw new ArgumentException("Keep the music description within 4,000 characters.");
  if(Tracks is null||Tracks.Length>50000)throw new ArgumentException("Select at least one song for playback.");
  var ids=new HashSet<string>();
  foreach(var t in Tracks){
   if(t is null||!MusicFiles.ValidId(t.Id)||(t.Archive is not null&&!ids.Add(t.Id))||t.DurationMs is <1000 or >86400000||t.Art is not null&&!ChannelBugAssets.IsId(t.Art)||
      new[]{t.Title,t.Artist,t.Album}.Any(v=>v is null||v.Length>1000))throw new ArgumentException("Choose distinct playable tracks with valid durations and metadata.");
   if(t.Archive is {} source){source.Validate();if(source.Id!=t.Id||!ArchiveMusic.IsAudio(source.File))throw new ArgumentException("Invalid Internet Archive song.");}
  }
  Appearance.Validate();
 }
 public MusicBroadcast Effective(long time)=>Previous is not null&&time<Anchor?Previous:this;
 public static MusicBroadcast Stage(MusicBroadcast? saved,MusicBroadcast edited,long now)
 {
  edited=edited with{Anchor=now,Previous=null};edited.Validate();
  if(saved is null)return edited;
  static IEnumerable<(string,long)> Slots(MusicBroadcast b)=>b.Tracks.Where(t=>t.Enabled).Select(t=>(t.Id,t.DurationMs));
  if(saved.AutoShuffle==edited.AutoShuffle&&Slots(saved).SequenceEqual(Slots(edited)))
   return edited with{Anchor=saved.Anchor,Previous=now<saved.Anchor?saved.Previous:null};
  var airing=saved.Effective(now) with{Previous=null};
  return airing.CycleAt(now) is {} cycle?edited with{Anchor=cycle.End,Previous=airing}:edited;
 }
 public IEnumerable<MusicCycle> CyclesBetween(long from,long to)
 {
  if(Previous is not null&&from<Anchor){
   foreach(var c in Previous.CyclesBetween(from,Math.Min(to,Anchor)))yield return c;
   from=Math.Max(from,Anchor);
  }
  if(to<=from)yield break;
  var duration=Clock.Duration;if(duration<=0)yield break;
  var offset=(from-Anchor)%duration;if(offset<0)offset+=duration;
  for(var start=from-offset;start<to;start=checked(start+duration))yield return new(start,checked(start+duration));
 }
 public IEnumerable<MusicSlot> Between(long from,long to)
 {
  foreach(var cycle in CyclesBetween(from,to)){
   var order=Effective(cycle.Start).Clock.Order(cycle.Start);
   var index=Array.BinarySearch(order.Ends,Math.Max(0,from-cycle.Start));
   index=index>=0?index+1:~index;
   for(;index<order.Tracks.Length;index++){
    var start=cycle.Start+(index==0?0:order.Ends[index-1]);if(start>=to)yield break;
    yield return new(order.Tracks[index],start,cycle.Start+order.Ends[index]);
   }
  }
 }
 public MusicSlot? At(long time)=>Between(time,checked(time+1)).FirstOrDefault();
 public MusicSlot? Next(MusicSlot current)=>At(current.End);
 public MusicCycle? CycleAt(long time)=>CyclesBetween(time,checked(time+1)).FirstOrDefault();
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MusicBroadcast,PlaylistClock> clocks=new();
 PlaylistClock Clock=>clocks.GetValue(this,b=>new PlaylistClock(b));
 sealed class PlaylistClock
 {
  readonly MusicTrack[] enabled;
  readonly bool shuffle;
  readonly (MusicTrack[] Tracks,long[] Ends) saved;
  readonly Dictionary<long,(MusicTrack[],long[])> cycles=new();
  public long Duration=>saved.Ends.LastOrDefault();
  public PlaylistClock(MusicBroadcast broadcast){enabled=broadcast.Tracks.Where(t=>t.Enabled).ToArray();shuffle=broadcast.AutoShuffle;saved=Index(enabled);}
  static (MusicTrack[],long[]) Index(MusicTrack[] tracks){long end=0;return(tracks,tracks.Select(t=>end+=t.DurationMs).ToArray());}
  public (MusicTrack[] Tracks,long[] Ends) Order(long start){
   if(!shuffle)return saved;
   lock(cycles){
    if(cycles.TryGetValue(start,out var existing))return existing;
    var prefix=start.ToString(System.Globalization.CultureInfo.InvariantCulture)+"/";
    var order=enabled.OrderBy(t=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prefix+t.Id))),StringComparer.Ordinal).ToArray();
    if(cycles.Count>=3)cycles.Remove(cycles.Keys.First());
    return cycles[start]=Index(order);
   }
  }
 }
}
public sealed record MusicState(DateTimeOffset ServerTime,MusicBroadcast? Broadcast);
public sealed class MusicFiles(string? root=null){
 public string Root=>root??Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!,"Music Files");
 public static bool ValidId(string id)=>id is {Length:64}&&id.All(Uri.IsHexDigit);
 public static string Id(string path)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).ToLowerInvariant();
 public void Register(string path){var id=Id(path);Directory.CreateDirectory(Root);var target=Path.Combine(Root,id+".json");var tmp=target+"."+Guid.NewGuid().ToString("N");File.WriteAllText(tmp,JsonSerializer.Serialize(Path.GetFullPath(path)));File.Move(tmp,target,true);}
 public string? Resolve(string id){if(!ValidId(id))return null;var p=Path.Combine(Root,id+".json");if(!File.Exists(p))return null;var value=JsonSerializer.Deserialize<string>(File.ReadAllText(p));return value is not null&&File.Exists(value)?value:null;}
}
