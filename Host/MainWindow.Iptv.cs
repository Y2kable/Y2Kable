using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using LibVLCSharp.Shared;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    string? _iptvChannel,_iptvRetryChannel;CancellationTokenSource? _iptvRequest;DateTimeOffset _iptvMetadataAt,_iptvOpened,_iptvRetry;bool _iptvMetadataBusy;int _iptvRetries;
    private ExternalPlayback? _externalPlayback;
    private static string ExternalSettingsPath => Path.Combine(Path.GetDirectoryName(ScreenFitOptionsPath)!, "external-streaming.json");
    private string? _hostWebRoute;
    private string WebContentRoute => ExternalStreamingSettings.Resolve(ExternalSettingsPath,_hostWebRoute);
    void StopIptv(){_iptvRequest?.Cancel();_iptvRequest?.Dispose();_iptvRequest=null;_iptvChannel=null;_iptvMetadataAt=default;}
    async Task<bool> TryIptv(ChannelInfo channel,long generation,bool banner)
    {
        if(!ChannelDirectory.IptvChannels.Contains(channel.Id))return false;
        if(_iptvRetryChannel!=channel.Id){_iptvRetries=0;_iptvRetryChannel=channel.Id;}
        _iptvChannel=channel.Id;_iptvOpened=DateTimeOffset.UtcNow;_iptvRetry=_iptvOpened.AddSeconds(20);
        var request=_iptvRequest=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            await _directDeparture;await StopPlaybackAsync();
            using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(24)};
            var route=WebContentRoute;
            var selected=await ExternalStreaming.Open(http,RuntimeConfig.HouseholdServerUrl,channel.Id,null,route,request.Token);
            if(!_channelCommit.IsCurrent(generation)||_iptvChannel!=channel.Id||request.IsCancellationRequested)return true;
            _externalPlayback=selected;
            if(!await SwitchPlaybackAsync(selected.Url,FromType.FromLocation))throw new IOException("Station unavailable.");
            if(!_channelCommit.IsCurrent(generation)||_iptvChannel!=channel.Id)return true;
            _streamFailed=false;_tuningChannelId=channel.Id;_tuningVideoExpected=true;
            await UpdateIptvMetadata();
            if(banner){_channelBannerTimer.Interval=TimeSpan.FromSeconds(3);_channelBannerTimer.Start();}
        }
        catch(OperationCanceledException)when(_iptvChannel!=channel.Id||!_channelCommit.IsCurrent(generation)){}
        catch(Exception){if(_iptvChannel==channel.Id&&_channelCommit.IsCurrent(generation)){ShowTuningFailure();ShowPlaybackNotice("Station unavailable. Press LIVE to retry or choose another channel.");}}
        return true;
    }
    async Task TickIptv()
    {
        if(_iptvChannel is null||_residentHidden||_onDemandPlaying||_auxActive||_fakePowerOff)return;
        await UpdateIptvMetadata();
        if(_streamChanging)return;
        if(_player.State==VLCState.Playing&&DateTimeOffset.UtcNow-_iptvOpened>TimeSpan.FromSeconds(30))_iptvRetries=0;
        if((_player.State is VLCState.Error or VLCState.Ended || IsTuning&&DateTimeOffset.UtcNow-_iptvOpened>TimeSpan.FromSeconds(25))&&DateTimeOffset.UtcNow>=_iptvRetry&&_iptvRetries<3)
        {_iptvRetries++;_iptvRetry=DateTimeOffset.UtcNow.AddSeconds(15);PlayChannel(_channelIndex,showBanner:false,skipPixelation:true);}
    }
    async Task UpdateIptvMetadata()
    {
        if(_iptvChannel is null||_iptvMetadataBusy||DateTimeOffset.UtcNow<_iptvMetadataAt)return;
        var channel=Channels.ElementAtOrDefault(_channelIndex);if(channel?.Id!=_iptvChannel)return;
        var id=_iptvChannel;_iptvMetadataBusy=true;_iptvMetadataAt=DateTimeOffset.UtcNow.AddSeconds(30);
        try
        {
            var now=DateTimeOffset.Now;var guide=await _guideData.GetGuideAsync(new[]{(channel.Number,channel.Name,channel.Id)},now.AddMinutes(-1),now.AddHours(2));
            if(_iptvChannel!=id||_onDemandPlaying||_channelDirectoryClosed)return;
            var program=guide.FirstOrDefault()?.Programs.FirstOrDefault(p=>p.Start<=now&&p.Stop>now);
            var title=program?.DisplayTitle??"Live Broadcast";var summary=program?.Description??"";
            _currentProgramMetadata=new(title,"","",summary,(program?.DisplayStart??program?.Start)?.LocalDateTime??now.LocalDateTime,(program?.DisplayStop??program?.Stop)?.LocalDateTime??now.AddMinutes(1).LocalDateTime);
            ShowNameText.Text=title;ScheduleTimeText.Text=program is null?"":$"{(program.DisplayStart??program.Start).LocalDateTime:h:mm tt} – {(program.DisplayStop??program.Stop).LocalDateTime:h:mm tt}";EpisodeLineText.Text="";EpisodeCodeText.Text="";DescriptionText.Text=summary;DescriptionText.Visibility=summary.Length>0?Visibility.Visible:Visibility.Collapsed;
        }
        catch{if(_iptvChannel==id){_currentProgramMetadata=null;ShowNameText.Text="Live Broadcast";ScheduleTimeText.Text="";EpisodeLineText.Text="";EpisodeCodeText.Text="";DescriptionText.Text="";DescriptionText.Visibility=Visibility.Collapsed;}}
        finally{_iptvMetadataBusy=false;}
    }
}
