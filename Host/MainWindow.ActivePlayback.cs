using System.IO;
using System.Windows;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    private PlaybackTimelineService? _timelineService;
    private readonly StreamSections _streamSections=new();
    private bool _streamAdvancing;
    private long _streamSeek;
    private long _lastStreamPosition;
    private readonly PlaybackRecovery _streamRecovery=new();
    private readonly System.Diagnostics.Stopwatch _recoveryClock=System.Diagnostics.Stopwatch.StartNew();
    private bool _streamFailed,_automaticReconnect,_recoveryNoticeShown;
    private TimeSpan _lastPlaybackLog;
    private PlaybackTimeline? _playbackTimeline;
    private readonly List<PlaybackTimeline> _previousTimelines=[];
    private ActivePlaybackState? _activePlayback;
    private ActivePlaybackState? _localOpening;
    private LanguagePreference _localLanguages = new();
    private DateTimeOffset _timelineRefresh;
    private bool _timelineBusy,_localAdvancing;
    private long _activeGeneration;
    private DispatcherTimer? _activeTimer;
    private bool ArchivePlayback=>Channels.ElementAtOrDefault(_channelIndex) is {} c && ChannelDirectory.ArchiveChannels.Contains(c.Id);
    private DateTimeOffset _archiveOpeningAt;
    private string _archiveRoute = "host";
    private bool LocalPlayback => ArchivePlayback || Channels.ElementAtOrDefault(_channelIndex) is {} current && ChannelDirectory.RemoteFillerChannels.Contains(current.Id) || _playbackSettings.ResolvedMode=="Local";
    private bool _localMissing;
    private bool _localShowBanner;
    private void InitializeActivePlayback()
    {
        _timelineService=new(RuntimeConfig);
        _streamSections.Trace+=message=>PlaybackDiagnostics.Write("sections",new{message});
        PlaybackDiagnostics.Write("player-started");
        _activeTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
        _activeTimer.Tick+=async(_,_)=>await TickActivePlayback();_activeTimer.Start();
        Closed+=async(_,_)=>{ClearRemoteFallback("Player closed");_activeTimer.Stop();_timelineService.Dispose();await _streamSections.DisposeAsync();};
    }
    private void BindActivePlayback(LibVLCSharp.Shared.MediaPlayer owner)
    {
        _player.EndReached+=(_,_)=>{
            var bound=Interlocked.Read(ref _boundGeneration);
            if(owner!=_player || bound<0)return;
            if(!LocalPlayback && !_onDemandPlaying && !_streamChanging && _streamSections.Current is {} stream){
                var currentGeneration=_activeGeneration;var mediaGeneration=bound;
                PlaybackDiagnostics.Write("stream-ended",new{part=stream.End,mediaGeneration});
                // Never enter LibVLC from its native callback. Stop holds the
                // input lock while waiting for this callback to return; even
                // reading Time here can deadlock every later channel change.
                var completedPosition=Interlocked.Read(ref _lastStreamPosition);
                Dispatcher.BeginInvoke(async()=>{if(bound!=Interlocked.Read(ref _boundGeneration)||currentGeneration!=_activeGeneration||mediaGeneration!=Interlocked.Read(ref _playbackGeneration)||_streamSections.Current?.End!=stream.End)return;
                    if(_streamSections.Completed(completedPosition))await AdvanceStream();
                    else{_streamFailed=true;PlaybackDiagnostics.Write("stream-premature-end",new{part=stream.End,position=completedPosition});}
                });return;
            }
            var key=_localOpening?.Segment.Key;var generation=_activeGeneration;
            var localMediaGeneration=bound;
            Dispatcher.BeginInvoke(async()=>{
                if(bound!=Interlocked.Read(ref _boundGeneration)||!LocalPlayback || _onDemandPlaying || generation!=_activeGeneration ||
                    localMediaGeneration!=Interlocked.Read(ref _playbackGeneration) ||
                    _localOpening is not {} opening || key!=opening.Segment.Key || _localMissing)return;
                // VLC's last time update can precede EOF. Only a substantial
                // shortfall in source time indicates a truncated remote stream.
                var sourceEnd=opening.Segment.SourceOffsetMs+opening.Segment.Stop-opening.Segment.Start;
                if(RemoteSlot && Math.Max(opening.SourcePositionMs,_remoteLastPosition)+1000<sourceEnd)
                    RemotePlaybackFailed();
                else
                    await AdvanceLocal();
            });
        };
        _player.EncounteredError+=(_,_)=>{
            var mediaGeneration=Interlocked.Read(ref _boundGeneration);
            if(owner!=_player||mediaGeneration<0)return;
            var generation=_activeGeneration;
            Dispatcher.BeginInvoke(()=>{if(mediaGeneration!=Interlocked.Read(ref _boundGeneration)||_onDemandPlaying||generation!=_activeGeneration||mediaGeneration!=Interlocked.Read(ref _playbackGeneration))return;
                if(_musicChannel is not null){PlaybackDiagnostics.Write("music-track-unavailable",new{track=_musicSlot?.Track.Id});return;}
                if(_iptvChannel is not null){ShowPlaybackNotice("Station unavailable. Press LIVE to retry.");}
                else if(LocalPlayback){if(RemoteSlot){RemotePlaybackFailed();return;}_localMissing=true;HideTuningStatic();ShowPlaybackNotice(ArchivePlayback?"Archive video unavailable. Press LIVE to retry or choose another channel.":"Local file unavailable. Choose Direct Play or FFmpeg streaming in Admin Tools → PC Controls.");}
                else{_streamFailed=true;PlaybackDiagnostics.Write("stream-decoder-error",new{mediaGeneration});}
            });
        };
    }
    private CancellationTokenSource? _channelReads, _slotRead;
    private void CancelSlotRead()
    {
        var old=_slotRead;_slotRead=null;
        old?.Cancel();old?.Dispose();
    }
    private CancellationToken ChannelReadToken => (_channelReads ??= new()).Token;

    private void ResetActivePlayback()
    {
        ResetArchiveTransport();
        CancelSlotRead();_localAdvancing=false;
        _channelReads?.Cancel();
        _channelReads?.Dispose();
        _channelReads = null;
        ClearRemoteFallback();StopWeather();StopIptv();_externalPlayback=null;
        _streamSections.Cancel();_streamSeek=0;_streamAdvancing=false;
        _streamFailed=false;_recoveryNoticeShown=false;if(!_automaticReconnect)_streamRecovery.Reset();
        _activeGeneration++;_previousTimelines.Clear();_playbackTimeline=null;_activePlayback=null;_localOpening=null;
        _timelineRefresh=DateTimeOffset.MinValue;_localMissing=false;_archiveOpeningAt=default;
    }
    private Task<bool>? _openingTimeline;
    private string? _openingTimelineChannel;
    private long _openingTimelineGeneration;
    private Task<bool> LoadPlaybackTimeline(string channel,DateTimeOffset time)
    {
        // Startup prefetch and the first picture's identity check share a
        // request. A previous channel's pending response is never reused.
        if (_openingTimeline is { IsCompleted: false } && _openingTimelineChannel == channel && _openingTimelineGeneration == _activeGeneration)
            return _openingTimeline;
        _openingTimelineChannel = channel; _openingTimelineGeneration = _activeGeneration;
        return _openingTimeline = FetchPlaybackTimeline(channel, time);
    }
    private async Task PrepareChannelTimelineAsync(string channel)
    {
        try { await LoadPlaybackTimeline(channel, DateTimeOffset.Now); }
        catch (Exception ex) { PlaybackDiagnostics.Write("identity-prefetch-failed", new { channel, error = ex.GetType().Name }); }
    }
    private async Task<bool> FetchPlaybackTimeline(string channel,DateTimeOffset time)
    {
        if(_timelineService is null)return false;
        var generation=_activeGeneration;
        var token=ChannelReadToken;
        PlaybackTimeline loaded;
        try { loaded=await _timelineService.GetAsync(channel,time.AddHours(-4),time.AddHours(8),token); }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { return false; }
        if(generation!=_activeGeneration||Channels.ElementAtOrDefault(_channelIndex)?.Id!=channel||_onDemandPlaying||_channelDirectoryClosed)return false;
        if(_playbackTimeline is {} old&&old.Revision!=loaded.Revision){_previousTimelines.Insert(0,old);if(_previousTimelines.Count>4)_previousTimelines.RemoveAt(4);}
        _playbackTimeline=loaded;_timelineRefresh=DateTimeOffset.UtcNow.AddSeconds(30);return true;
    }
    private async Task<bool> StartLocalChannel(ChannelInfo channel,long generation,bool showBanner)
    {
        if(!LocalPlayback)return false;
        // RequestChannelTune already queued the decoder stop. Start reading the schedule
        // while the old stream releases, before opening the new media.
        if(!_channelCommit.IsCurrent(generation))return true;
        var now=DateTimeOffset.Now;
        if(!(_playbackTimeline?.ChannelId==channel.Id && _timelineRefresh>DateTimeOffset.UtcNow && _playbackTimeline.At(now.ToUnixTimeMilliseconds()) is not null)
           && !await LoadPlaybackTimeline(channel.Id,now))return true;
        await _directDeparture;
        if(!_channelCommit.IsCurrent(generation))return true;
        if(LocalPlayback)_archiveRoute=WebContentRoute;
        _localShowBanner=showBanner;
        await OpenLocalAt(DateTimeOffset.Now.ToUnixTimeMilliseconds(),initialTune:true);return true;
    }
    private async Task OpenLocalAt(long time,bool initialTune=false)
    {
        var state=_playbackTimeline?.At(time);
        if(state is null){ShowPlaybackNotice(ArchivePlayback?"Archive schedule unavailable. Press LIVE to retry or choose another channel.":"Local schedule unavailable. Press LIVE to retry or choose another playback mode.");HideTuningStatic();return;}
        var generation=++_activeGeneration;
        if(_localOpening?.Segment.Key!=state.Segment.Key)ResetArchiveTransport();
        else {_delayedFeed.EndArchive();_pendingArchiveSeek=null;}
        CancelSlotRead();
        _localAdvancing=false; // The newly published slot has its own deadline even during acquisition.
        var stopping=initialTune ? Task.CompletedTask : StopPlaybackAsync();
        if(_localOpening?.Segment.Key!=state.Segment.Key && _unavailable)HideTuningStatic();
        if(generation!=_activeGeneration||_onDemandPlaying||_auxActive||_channelDirectoryClosed)return;
        if (_warningSlot != null && _warningSlot != state.Segment.Key) ClearRemoteFallback("Slot ended");
        _localOpening=state;_localMissing=false;
        _tuningVideoExpected=false;
        bool Timely()=>state.Segment.Kind is not ("commercial" or "bumper") ||
            HasTimeshiftMarker || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()<state.Segment.Stop;
        if (state.Segment.Kind != "program")
        {
            _activePlayback = state;
            ApplyActiveProgram();
        }
        if(_waitingSlot!=state.Segment.Key){_remoteProgressAt=DateTimeOffset.UtcNow;_waitingSlot=state.Segment.Key;}
        _remoteLastPosition=-1;_remoteLastPictures=0;_archiveOpeningAt=default;
        _bugExpected=_branding is not null;HideChannelBug();
        var remote=Uri.TryCreate(state.Segment.Path,UriKind.Absolute,out var sourceUri)&&sourceUri.Scheme is "http" or "https";
        var location=state.Segment.Path?.StartsWith("/api/v1/archive/")==true?RuntimeConfig.HouseholdServerUrl+state.Segment.Path:state.Segment.Path;
        _externalPlayback=null;
        if(remote)
        {
            try
            {
                using var request=new System.Net.Http.HttpClient{Timeout=TimeSpan.FromSeconds(8)};
                _slotRead=CancellationTokenSource.CreateLinkedTokenSource(ChannelReadToken);
                // Prepare the existing loopback adapter in parallel with route resolution.
                var prepare=state.Segment.Kind=="program"?PrepareArchiveAdapter():Task.CompletedTask;
                var selected=await ExternalStreaming.Open(request,RuntimeConfig.HouseholdServerUrl,state.ChannelId,state.Segment.Id,_archiveRoute,_slotRead.Token);
                if(generation!=_activeGeneration||_localMissing)return;
                // Keep the same startup deadline across route resolution and confirmed-failure retries.
                await prepare;
                if(generation!=_activeGeneration||_localMissing||_onDemandPlaying||_auxActive||_channelDirectoryClosed)return;
                _externalPlayback=selected;
                location=state.Segment.Kind=="program" && selected.UserAgent==null && selected.Referrer==null
                    ? _delayedFeed.BeginArchive(selected.Url) : selected.Url;
            }
            catch
            {
                if(generation!=_activeGeneration)return;
                RemotePlaybackFailed();return;
            }
            if(generation!=_activeGeneration||_onDemandPlaying||_auxActive||_channelDirectoryClosed)return;
        }
        remote|=location?.StartsWith(RuntimeConfig.HouseholdServerUrl+"/api/v1/archive/")==true;
        var available=remote;
        LanguagePreference languages = new();
        if(!remote&&!string.IsNullOrWhiteSpace(state.Segment.Path)&&Path.IsPathFullyQualified(state.Segment.Path))
            try{
                var file = await Task.Run(() => (Exists: File.Exists(state.Segment.Path), Languages: LanguagePreferences.ForMediaFile(state.Segment.Path))).WaitAsync(TimeSpan.FromSeconds(3));
                available=file.Exists;languages=file.Languages;
            }catch(Exception ex) when(ex is TimeoutException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException){
                PlaybackDiagnostics.Write("local-language-read-failed",new{reason=ex.GetType().Name});
            }
        if(generation!=_activeGeneration)return;
        if(!available)
        {
            await StopPlaybackAsync();
            if(generation!=_activeGeneration)return;
            _localMissing=true;HideTuningStatic();
            ShowPlaybackNotice(ArchivePlayback?"Archive video unavailable. Press LIVE to retry or choose another channel.":"Local file unavailable. Choose Direct Play or FFmpeg streaming in Admin Tools → PC Controls.");return;
        }
        await stopping;
        if(generation!=_activeGeneration || !Timely())return;
        _localLanguages=languages;
        _archiveOpeningAt=DateTimeOffset.UtcNow;var played=await SwitchPlaybackAsync(location!,remote?FromType.FromLocation:FromType.FromPath,()=>generation==Interlocked.Read(ref _activeGeneration)&&Timely());
        if(generation!=_activeGeneration)return;
        if(!Timely())return;
        if(!played){RemotePlaybackFailed();return;}
        if(!RemoteSlot)ClearRemoteFallback();
        _tuningChannelId=state.ChannelId;_tuningVideoExpected=true;
    }
    private async Task AdvanceLocal()
    {
        if(_localAdvancing||_localOpening is null||!LocalPlayback||_onDemandPlaying||_auxActive||_channelDirectoryClosed)return;
        _localAdvancing=true;var generation=_activeGeneration;
        try
        {
            var next=_localOpening.Segment.Stop;
            if((_localMissing && RemoteSlot || _localOpening.Segment.Kind is "commercial" or "bumper") && !HasTimeshiftMarker)
                next=Math.Max(next,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if(_playbackTimeline is null||next>=_playbackTimeline.To)
                await LoadPlaybackTimeline(Channels[_channelIndex].Id,DateTimeOffset.FromUnixTimeMilliseconds(next));
            if(generation==_activeGeneration)await OpenLocalAt(next);
        }
        catch(Exception ex){ShowPlaybackNotice("Local playback: "+ex.Message);}
        finally{if(generation==_activeGeneration)_localAdvancing=false;}
    }
    private async Task PrepareArchiveAdapter()
    {
        try{await _delayedFeed.StartAsync();}
        catch(Exception e){PlaybackDiagnostics.Write("read-ahead-unavailable",new{reason=e.GetType().Name});}
    }
    private async Task TickActivePlayback()
    {
        if(_residentHidden||!_playbackReady||_onDemandPlaying||_auxActive||_channelDirectoryClosed||_bedtimeBlocked||_fakePowerOff||Channels.Length==0||_music is not null)return;
        if(_weatherChannel is not null){await UpdateWeatherSound();return;}
        if(_iptvChannel is not null){await TickIptv();return;}
        CheckArchivePause();
        ObserveUnavailableRecovery();
        if(await TickRemoteSlot())return;
        if(LocalPlayback && _localOpening!=null && !CurrentOutput && !_localMissing)return;
        if(!LocalPlayback)await CheckStreamRecovery();
        if((IsTuning && (!LocalPlayback || _localOpening is null))||_streamAdvancing)return;
        var channel=Channels[_channelIndex].Id;
        var time=LocalPlayback&&_localOpening is not null?DateTimeOffset.FromUnixTimeMilliseconds(_localOpening.Segment.Start+(long)Math.Max(0,_player.Time-_localOpening.Segment.SourceOffsetMs)):ViewedLiveTime;
        var tickGeneration=_activeGeneration;
        if(!_timelineBusy&&(_playbackTimeline?.ChannelId!=channel||DateTimeOffset.UtcNow>=_timelineRefresh))
        {
            _timelineBusy=true;
            try{await LoadPlaybackTimeline(channel,time);}
            catch(Exception ex){PlaybackDiagnostics.Write("identity-retry",new{error=ex.GetType().Name});_timelineRefresh=DateTimeOffset.UtcNow.AddSeconds(5);}
            finally{_timelineBusy=false;}
        }
        if(tickGeneration!=_activeGeneration||_onDemandPlaying||_auxActive||_channelDirectoryClosed||Channels.ElementAtOrDefault(_channelIndex)?.Id!=channel)return;
        if(LocalPlayback&&_localMissing)
        {
            if(_localOpening is not null&&DateTimeOffset.Now.ToUnixTimeMilliseconds()>=_localOpening.Segment.Stop)await AdvanceLocal();
            return;
        }
        using var media=_player.Media;
        if(_player.State is not (VLCState.Playing or VLCState.Paused) || media is null || media.Statistics.DisplayedPictures==0)
        {
            if (!LocalPlayback && _playbackTimeline?.At(ViewedLiveTime.ToUnixTimeMilliseconds()) is { Segment.Kind: "unavailable" } gap
                && _activePlayback?.Segment.Key != gap.Segment.Key)
            {
                _activePlayback = gap;
                ApplyActiveProgram();
            }
            return;
        }
        ClearRemoteFallback("Playback resumed");
        ActivePlaybackState? active;
        if(LocalPlayback&&_localOpening is {} local)
        {
            var position=local.Segment.Start+(long)Math.Max(0,_player.Time-local.Segment.SourceOffsetMs);
            active=local with{PresentationTime=Math.Clamp(position,local.Segment.Start,local.Segment.Stop-1)};
        }
        else {
            var viewed=ViewedLiveTime.ToUnixTimeMilliseconds();
            active=_playbackTimeline?.At(viewed);
            var id=_streamSections.Current?.ProgramId;
            if(!string.IsNullOrEmpty(id)&&active?.Segment.Kind!="unavailable"&&active?.Segment.Id!=id)
                active=_previousTimelines.Select(t=>t.At(viewed)).FirstOrDefault(a=>a?.Segment.Id==id);
        }
        if(active is null)return;
        var segmentChanged=_activePlayback?.Segment.Key!=active.Segment.Key;
        var changed=_activePlayback?.Parent?.Key!=active.Parent?.Key;
        _activePlayback=active;
        _guideData.CurrentPlaybackDelay=DateTimeOffset.Now-DateTimeOffset.FromUnixTimeMilliseconds(active.PresentationTime);
        if(changed||_currentProgramMetadata is null)ApplyActiveProgram();
        else if(segmentChanged)UpdatePlaybackCrop(force:true);
        UpdateChannelBug();
    }
    private async Task AdvanceStream()
    {
        if(_streamAdvancing||LocalPlayback||_onDemandPlaying||_auxActive||_channelDirectoryClosed)return;
        _streamAdvancing=true;var generation=_activeGeneration;
        HideChannelBug();
        try{
            var next=await _streamSections.Next();
            if(generation!=_activeGeneration||_onDemandPlaying||_auxActive||_channelDirectoryClosed)return;
            if(next is null){_streamFailed=true;return;}
            _streamSeek=0;var switched=await SwitchPlaybackAsync(next.Url,FromType.FromLocation);
            if(generation==_activeGeneration)_streamFailed=!switched;
        }catch(Exception ex){if(generation==_activeGeneration){_streamFailed=true;PlaybackDiagnostics.Write("stream-advance-failed",new{error=ex.GetType().Name});}}
        finally{if(generation==_activeGeneration)_streamAdvancing=false;}
    }
    private async Task CheckStreamRecovery()
    {
        if(_streamChanging||_streamAdvancing||(IsTuning&&!_tuningVideoExpected&&!_streamFailed))return;
        using var media=_player.Media;
        var now=_recoveryClock.Elapsed;var frames=media?.Statistics.DisplayedPictures??0;
        var state=_player.State;var position=_player.Time;
        if(state is VLCState.Playing or VLCState.Paused && position>=0)_lastStreamPosition=position;
        if(now-_lastPlaybackLog>=TimeSpan.FromSeconds(10)){
            _lastPlaybackLog=now;PlaybackDiagnostics.Write("stream-health",new{channel=Channels[_channelIndex].Id,mode=_playbackSettings.ResolvedMode,part=_streamSections.Current?.End,state=state.ToString(),position,frames,attempts=_streamRecovery.Attempts});
        }
        // A tune warning can outlive an early error. Let an open input
        // produce its first output before consuming a reconnect attempt.
        // The normal stall watchdog and terminal errors remain authoritative.
        var pending=_unavailable && CurrentOutput && state is VLCState.Opening or VLCState.Buffering or VLCState.Playing;
        var failed=(_streamFailed && !pending)||_streamSections.NeedsReconnect||state is VLCState.Error or VLCState.Ended;
        if(!_streamRecovery.Observe(now,Interlocked.Read(ref _playbackGeneration),position,frames,state==VLCState.Paused,failed)){
            if(_streamRecovery.Exhausted&&(failed||_streamRecovery.Stalled)&&!_recoveryNoticeShown){_recoveryNoticeShown=true;ShowPlaybackNotice("Channel interrupted. Press LIVE to retry or choose another channel.");}
            return;
        }
        PlaybackDiagnostics.Write("stream-recovery",new{attempt=_streamRecovery.Attempts,position,frames,state=state.ToString(),restarted=_streamSections.NeedsReconnect,buffered=HasTimeshiftMarker});
        if(_streamSections.HasNext&&!_streamSections.NeedsReconnect&&state==VLCState.Ended&&_streamSections.Completed(Math.Max(position,_lastStreamPosition))){await AdvanceStream();return;}
        if(HasTimeshiftMarker){
            // A paused/rewound viewer owns their position. Never silently jump
            // them to live when the producer or retained buffer is unavailable.
            if(_streamSections.NeedsReconnect||_streamSections.Current is null){_streamFailed=true;ShowPlaybackNotice("Buffered video unavailable. Press LIVE to reconnect.");return;}
            _streamAdvancing=true;var generation=_activeGeneration;
            try{
                var recoveryPosition=Math.Max(0,state==VLCState.Ended?_lastStreamPosition:position);
                var when=_streamSections.Time(recoveryPosition);
                var part=when is {} at?_streamSections.Seek(at.ToUnixTimeMilliseconds(),out _streamSeek):null;
                if(part is null){_streamFailed=true;ShowPlaybackNotice("Buffered video unavailable. Press LIVE to reconnect.");return;}
                var switched=await SwitchPlaybackAsync(part.Url,FromType.FromLocation);
                if(generation==_activeGeneration)_streamFailed=!switched;
            }
            finally{if(generation==_activeGeneration){_streamSeek=0;_streamAdvancing=false;}}
        }else{
            _automaticReconnect=true;
            try{PlayChannel(_channelIndex,showBanner:false,skipPixelation:true);}
            finally{_automaticReconnect=false;}
        }
    }
    private async Task SeekStream(long delta)
    {
        if(_streamAdvancing||_streamSections.Time(_player.Time) is not {} current)return;
        var part=_streamSections.Seek(current.ToUnixTimeMilliseconds()+delta,out var position);
        if(part is null){ShowPlaybackNotice("Start of available video");return;}
        var generation=_activeGeneration;
        var paused=_player.State==VLCState.Paused;CaptureTimeshiftMarker();_streamAdvancing=true;
        try
        {
            _streamSeek=position;
            if(!await SwitchPlaybackAsync(part.Url,FromType.FromLocation)||generation!=_activeGeneration)return;
            if(paused)_player.SetPause(true);
            ConfirmPlaybackSeek(current.ToUnixTimeMilliseconds(),part.ScheduledStart+position,position);
        }
        finally{if(generation==_activeGeneration){_streamSeek=0;_streamAdvancing=false;}}
    }
    private void ApplyActiveProgram()
    {
        if (_onDemandPlaying || _activePlayback is not {} active) return;
        if (active.Parent is not {} p)
        {
            _currentProgramMetadata = null;
            ShowNameText.Text = "No upcoming program scheduled";
            ScheduleTimeText.Text = EpisodeLineText.Text = EpisodeCodeText.Text = DescriptionText.Text = "";
            DescriptionText.Visibility = Visibility.Collapsed;
            UpdateCurrentFavoriteStar();
            return;
        }
        var program=new ProgramMetadata(p.ShowName,p.Title,p.EpisodeCode,p.Description,DateTimeOffset.FromUnixTimeMilliseconds(p.AirtimeStart ?? p.Start).LocalDateTime,DateTimeOffset.FromUnixTimeMilliseconds(p.Stop).LocalDateTime){CropTo43=p.CropTo43,UseItemTitle=p.UseItemTitle};
        var changed=_currentProgramMetadata?.Start!=program.Start||_currentProgramMetadata?.Stop!=program.Stop;
        _currentProgramMetadata=program;ShowNameText.Text=program.DisplayTitle;
        ScheduleTimeText.Text=$"{program.Start:h:mm tt} – {program.Stop:h:mm tt}";
        EpisodeLineText.Text=program.DisplayEpisodeTitle;EpisodeCodeText.Text=program.EpisodeCode;
        DescriptionText.Text=program.Description??"";DescriptionText.Visibility=string.IsNullOrWhiteSpace(program.Description)?Visibility.Collapsed:Visibility.Visible;
        StatusText.Visibility=Visibility.Collapsed;UpdatePlaybackCrop(force:changed);UpdateCurrentFavoriteStar();
        if(_localShowBanner){_localShowBanner=false;_channelBannerTimer.Interval=TimeSpan.FromSeconds(3);_channelBannerTimer.Start();}
    }
}
