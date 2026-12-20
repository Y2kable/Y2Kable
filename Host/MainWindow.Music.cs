using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Y2Kable.Core;
using Y2Kable.Presentation;
namespace Y2Kable;
public partial class MainWindow
{
 readonly HttpClient _musicHttp=new(){Timeout=TimeSpan.FromSeconds(8)};
 MusicBroadcast? _music; MusicSlot? _musicSlot; string? _musicChannel; long _musicGeneration;
 TimeSpan _musicClock; DispatcherTimer? _musicTimer; MusicScreenVisual? _musicView;
 long? _musicBlockEnd; bool _musicIdle,_musicBusy; DateTimeOffset _musicRefresh; double _musicStartSeconds;
 ImageSource? _musicLogo; string? _musicLogoId; DateTimeOffset _musicLogoRetry;
 void AlignMusic(){if(_music is not null&&_musicSlot is {} slot)_player.Time=Math.Clamp((DateTimeOffset.UtcNow+_musicClock).ToUnixTimeMilliseconds()-slot.Start,0,slot.Track.DurationMs-1);}
 void InitializeMusic(){
  _musicView=new(){Visibility=Visibility.Collapsed};VideoInputSurface.Children.Insert(0,_musicView);
  _musicTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
  _musicTimer.Tick+=async(_,_)=>await TickMusic();
  Closed+=(_,_)=>{_musicTimer.Stop();_musicHttp.Dispose();};
 }
 void StopMusic(){_musicTimer?.Stop();_music=null;_musicChannel=null;_musicSlot=null;_musicBlockEnd=null;_musicIdle=false;_musicStartSeconds=0;_musicGeneration++;_musicLogo=null;_musicLogoId=null;_musicLogoRetry=default;if(_musicView is not null)_musicView.Visibility=Visibility.Collapsed;}
 async Task<bool> TryMusic(ChannelInfo channel,long generation,bool banner){
  if(!ChannelDirectory.MusicChannels.Contains(channel.Id))return false;
  MusicState? state;
  try{state=await _musicHttp.GetFromJsonAsync<MusicState>(RuntimeConfig.HouseholdServerUrl+"/api/v1/channels/"+channel.Id+"/music");}
  catch(HttpRequestException){return false;}catch(TaskCanceledException){return false;}
  if(!_channelCommit.IsCurrent(generation)||_channelDirectoryClosed)return true;
  if(state?.Broadcast is null)return false;
  state.Broadcast.Validate();_music=state.Broadcast;_musicChannel=channel.Id;_musicClock=state.ServerTime-DateTimeOffset.UtcNow;_musicGeneration=generation;_musicRefresh=DateTimeOffset.UtcNow.AddSeconds(60);
  await TickMusic();if(_musicChannel!=channel.Id||_musicGeneration!=generation)return true;
  HideTuningStatic();_musicView!.Visibility=Visibility.Visible;_musicTimer!.Start();RememberChannel(channel.Id);
  if(banner){_channelBannerTimer.Interval=TimeSpan.FromSeconds(3);_channelBannerTimer.Start();}return true;
 }
 async Task TickMusic(){
  if(_musicBusy||_music is null||_musicChannel is null||_onDemandPlaying||_auxActive||_channelDirectoryClosed)return;
  _musicBusy=true;var channel=_musicChannel;var generation=_musicGeneration;
  try{
   var beforeRefresh=(DateTimeOffset.UtcNow+_musicClock).ToUnixTimeMilliseconds();
   var enteringFinalSong=_musicSlot is {} previous && beforeRefresh>=previous.End
       && _music.At(beforeRefresh) is {} entering && entering.End==_musicBlockEnd;
   if(DateTimeOffset.UtcNow>=_musicRefresh || enteringFinalSong || _musicBlockEnd is long boundary && beforeRefresh>=boundary){
    // A refresh failure must not stop the cached playlist from advancing.
    _musicRefresh=DateTimeOffset.UtcNow.AddSeconds(60);
    try{
     var state=await _musicHttp.GetFromJsonAsync<MusicState>(RuntimeConfig.HouseholdServerUrl+"/api/v1/channels/"+channel+"/music");
     if(channel!=_musicChannel||generation!=_musicGeneration)return;
     if(state?.Broadcast is null){PlayChannel(_channelIndex,skipPixelation:true);return;}
     state.Broadcast.Validate();_music=state.Broadcast;_musicClock=state.ServerTime-DateTimeOffset.UtcNow;
    }catch(HttpRequestException){_musicRefresh=DateTimeOffset.UtcNow.AddSeconds(15);}catch(TaskCanceledException){_musicRefresh=DateTimeOffset.UtcNow.AddSeconds(15);}
   }
   if(channel!=_musicChannel||generation!=_musicGeneration||_music is null)return;
   var now=(DateTimeOffset.UtcNow+_musicClock).ToUnixTimeMilliseconds();var slot=_music.At(now);if(slot is null){
    _musicBlockEnd=null;if(!_musicIdle){_musicIdle=true;_musicSlot=null;await StopPlaybackAsync();}
    if(channel!=_musicChannel||generation!=_musicGeneration)return;
    _musicView!.Update(_music.Appearance,Channels[_channelIndex].Name,null,null,_musicLogo);
    StatusText.Text="No songs in rotation.";StatusText.Visibility=Visibility.Visible;HideTuningStatic();EndBlackTransition();
    _currentProgramMetadata=null;return;
   }
   _musicIdle=false;_musicBlockEnd=_music.CycleAt(now)?.End;
   if(_musicLogoId!=_music.Appearance.Logo){_musicLogoId=_music.Appearance.Logo;_musicLogo=null;_musicLogoRetry=default;}
   if(_musicLogoId is string logo&&_musicLogo is null&&DateTimeOffset.UtcNow>=_musicLogoRetry){_musicLogoRetry=DateTimeOffset.UtcNow.AddSeconds(60);_ = LoadMusicLogo(logo,channel,generation);}
   _musicView!.Update(_music.Appearance,Channels[_channelIndex].Name,slot.Track,_music.Next(slot)?.Track,_musicLogo);
   var changed=_musicSlot?.Start!=slot.Start||_musicSlot.Track.Id!=slot.Track.Id;
   _musicSlot=slot;SetMusicMetadata();
   if(!changed)return;
   _musicStartSeconds=Math.Max(0,(now-slot.Start)/1000d);
   await SwitchPlaybackAsync(RuntimeConfig.HouseholdServerUrl+"/api/v1/music/"+channel+"/"+slot.Track.Id,FromType.FromLocation,()=>channel==_musicChannel&&generation==_musicGeneration&&(DateTimeOffset.UtcNow+_musicClock).ToUnixTimeMilliseconds()<slot.End);
  }catch(Exception ex){if(channel==_musicChannel&&generation==_musicGeneration){StatusText.Text="Music unavailable: "+ex.Message;StatusText.Visibility=Visibility.Visible;_musicRefresh=DateTimeOffset.UtcNow.AddSeconds(15);}}
  finally{_musicBusy=false;}
 }
 async Task LoadMusicLogo(string id,string channel,long generation){
  try{
   var bytes=await _musicHttp.GetByteArrayAsync(RuntimeConfig.HouseholdServerUrl+"/api/v1/branding/images/"+id);
   if(channel!=_musicChannel||generation!=_musicGeneration||id!=_musicLogoId)return;
   if(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()+".png"!=id)return;
   var image=new BitmapImage();using var stream=new System.IO.MemoryStream(bytes);image.BeginInit();image.StreamSource=stream;image.CacheOption=BitmapCacheOption.OnLoad;image.EndInit();image.Freeze();_musicLogo=image;
  }catch{ /* A missing optional logo never interrupts music. */ }
 }
 void SetMusicMetadata(){
  if(_musicSlot is not {} s||_music is null)return;var cycle=_music.CycleAt(s.Start)!;
  var description=_music.Description;
  _currentProgramMetadata=new(Channels[_channelIndex].Name,s.Track.Title,"",description,DateTimeOffset.FromUnixTimeMilliseconds(cycle.Start).LocalDateTime,DateTimeOffset.FromUnixTimeMilliseconds(cycle.End).LocalDateTime);
  ShowNameText.Text=_currentProgramMetadata.ShowName;ScheduleTimeText.Text=$"{_currentProgramMetadata.Start:h:mm tt} – {_currentProgramMetadata.Stop:h:mm tt}";
  EpisodeLineText.Text=s.Track.Title;EpisodeCodeText.Text="";DescriptionText.Text=description;DescriptionText.Visibility=description.Length==0?Visibility.Collapsed:Visibility.Visible;StatusText.Visibility=Visibility.Collapsed;
 }
}
