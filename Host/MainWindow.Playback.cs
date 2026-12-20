using LibVLCSharp.Shared;
using System.Windows;
using System.Windows.Threading;

namespace Y2Kable;

public partial class MainWindow
{
    private PlaybackSwitchQueue? _playbackSwitches;
    private Task? _playbackInitialization;
    private bool _playbackReady;
    private long _playbackGeneration;
    // Identifies the input actually bound to VLC, not a requested replacement.
    private long _boundGeneration = -1;
    private volatile bool _boundFiller;
    private bool CurrentOutput => !_streamChanging && _blackTransitionOpened &&
        Interlocked.Read(ref _boundGeneration)==Interlocked.Read(ref _playbackGeneration);
    private int _streamChangeCount;
    private bool _streamChanging=>Volatile.Read(ref _streamChangeCount)>0;
    private readonly LiveSubtitleSession _liveSubtitles = new();
    private DispatcherTimer? _subtitleTimer;
    private string _subtitleText = "";

    private async Task InitializePlaybackAsync()
    {
        InitializeTuningOverlay();
        await Task.Run(() =>
        {
            LibVLCSharp.Shared.Core.Initialize();
            _libVlc = new LibVLC(PlaybackAudioPolicy.Options("--network-caching=1000", "--live-caching=1000", "--audio-language=eng,en,any", "--no-snapshot-preview", "--no-osd"));
            _player = CreateDecoder();
        });
        if (_channelDirectoryClosed) return;
        PlayerView.MediaPlayer = _player;
        _subtitleTimer = new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
        _subtitleTimer.Tick += (_,_) => {
            if(_channelDirectoryClosed){_subtitleTimer.Stop();_liveSubtitles.Dispose();return;}
            var subtitlePosition=_player.Time+((_streamSections.Current?.MediaStart??0)-(_streamSections.FirstMediaStart??0));
            var text=_liveSubtitles.TextAt(subtitlePosition);
            if(text==_subtitleText)return;
            if(LiveSubtitleSession.Draw(_player,text))_subtitleText=text;
        };
        _subtitleTimer.Start();
        _playbackSwitches = new PlaybackSwitchQueue(() => {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            PlaybackDiagnostics.Write("decoder-stop-start");
            _player.Stop();
            PlaybackDiagnostics.Write("decoder-stop-complete",new{milliseconds=watch.ElapsedMilliseconds});
        }, AwaitDecoderStop);
        BindDecoder(_player);
        BindActivePlayback(_player);
        _playbackReady = true;
        InitializeActivePlayback();
    }

    private LibVLCSharp.Shared.MediaPlayer CreateDecoder()
    {
            var player = new LibVLCSharp.Shared.MediaPlayer(_libVlc)
            {
                EnableMouseInput = false,
                EnableKeyInput = false,
                Volume = _displayVolume * 2, Mute = _volumeMuted
            };
            if(!PlaybackAudioPolicy.Enable(player))PlaybackDiagnostics.Write("audio-leveling-unavailable",new{reason="unsupported VLC build"});
            return player;
    }

    // The switch queue holds its gate until the old input stops or is detached.
    // Never reuse or dispose a player underneath an outstanding native Stop.
    private async Task AwaitDecoderStop(Task stopping)
    {
        if (!_boundFiller || stopping.IsCompleted ||
            await Task.WhenAny(stopping, Task.Delay(1500)).ConfigureAwait(false) == stopping)
        {
            await stopping.ConfigureAwait(false);
            return;
        }
        var old = _player;
        var replacement = CreateDecoder();
        var detached = await Dispatcher.InvokeAsync(() =>
        {
            if (stopping.IsCompleted || _channelDirectoryClosed) return false;
            _player = replacement;
            PlayerView.MediaPlayer = replacement;
            BindDecoder(replacement);
            BindActivePlayback(replacement);
            PlaybackDiagnostics.Write("filler-decoder-retired");
            return true;
        });
        if (!detached) { replacement.Dispose(); await stopping.ConfigureAwait(false); return; }
        _ = ReleaseRetiredDecoder(stopping, old);
    }

    private static async Task ReleaseRetiredDecoder(Task stopping, LibVLCSharp.Shared.MediaPlayer old)
    {
        try { await stopping.ConfigureAwait(false); old.Dispose(); }
        catch (Exception ex) { PlaybackDiagnostics.Write("retired-decoder-error",new{reason=ex.GetType().Name}); }
    }

    private void BindDecoder(LibVLCSharp.Shared.MediaPlayer owner)
    {
        // Track discovery can happen before IsPlaying; apply again when playback is ready.
        _player.Playing += (_, _) =>
        {
            var audioGeneration = Volatile.Read(ref _audioOpenGeneration);
            Dispatcher.BeginInvoke(() => { if(owner!=_player || audioGeneration!=Interlocked.Read(ref _boundGeneration))return; RestorePlaybackAudioAfterStart(audioGeneration); AlignMusic(); RestoreDirectPlayAudio(); UpdatePlaybackCrop(force: true); });
        };
        _player.ESAdded += (_, e) =>
        {
            if (e.Type is TrackType.Audio or TrackType.Text or TrackType.Video)
            {
                var audioGeneration = Volatile.Read(ref _audioOpenGeneration);
                Dispatcher.BeginInvoke(() => { if(owner!=_player || audioGeneration!=Interlocked.Read(ref _boundGeneration))return; RestorePlaybackAudioAfterStart(audioGeneration); RestoreDirectPlayAudio(); UpdatePlaybackCrop(force: true); });
            }
        };
        _player.Vout += (_, _) => Dispatcher.BeginInvoke(() => { if (owner==_player && !_channelDirectoryClosed) UpdatePlaybackCrop(force: true); });
        _player.EndReached += (_, _) =>
        {
            // Closing a live HTTP feed can report EndReached during a switch to a local
            // title. Only an already-playing on-demand item may complete that item.
            var generation=Interlocked.Read(ref _playbackGeneration);
            var item=_currentOnDemandItem;
            if(owner!=_player || generation!=Interlocked.Read(ref _boundGeneration) || !_onDemandPlaybackReady || !_onDemandPlaying || item is null)return;
            Dispatcher.BeginInvoke(() =>
            {
                if (!_channelDirectoryClosed && generation==Interlocked.Read(ref _playbackGeneration)
                    && _onDemandPlaybackReady && _onDemandPlaying && ReferenceEquals(item,_currentOnDemandItem))
                    OnDemandPlaybackEnded();
            });
        };
    }

    private void RestoreDirectPlayAudio()
    {
        if (_channelDirectoryClosed || !_playbackReady) return;
        if (_audioPendingGeneration != 0) TryRestorePlaybackAudio();
        if(_onDemandPlaying) NativeLanguageSelection.Apply(_player,_currentOnDemandItem?.Languages ?? new());
        else if(LocalPlayback && !ArchivePlayback) NativeLanguageSelection.Apply(_player,_localLanguages);
        else if(_playbackSettings.DirectPlay) DirectPlayAudio.RestoreSelection(_player);
    }

    private async Task<bool> SwitchPlaybackAsync(string location, FromType type, Func<bool>? stillCurrent=null)
    {
        if (_playbackSwitches is null || _channelDirectoryClosed || _residentHidden) return false;
        SilencePlaybackAudio();
        var generation = Interlocked.Increment(ref _playbackGeneration);
        Interlocked.Exchange(ref _boundGeneration,-1);
        BeginBlackTransition();
        _lastStreamPosition=0;
        Interlocked.Increment(ref _streamChangeCount);
        PlaybackDiagnostics.Write("media-open",new{generation=Interlocked.Read(ref _playbackGeneration),part=_streamSections.Current?.End,mode=_playbackSettings.ResolvedMode,seek=_streamSeek});
        try
        {
            return await _playbackSwitches.SwitchAsync(() =>
            {
                if (_residentHidden || _channelDirectoryClosed || stillCurrent?.Invoke()==false) return;
                _bugTimeOrigin = null; _viewedClock.Reset();
                _liveSubtitles.Reset(_playbackSettings.DirectPlay && !LocalPlayback && !_onDemandPlaying && _iptvChannel is null ? _directPlay?.CaptionLocation : location,_directPlay?.UserAgent);
                _subtitleText=""; _player.SetMarqueeInt(VideoMarqueeOption.Enable,0);
                using var media = new Media(_libVlc, location, type);
                // Do not let an embedded default subtitle preempt the saved language policy.
                if(LocalPlayback && !ArchivePlayback && !_onDemandPlaying)media.AddOption(":sub-track=-1");
                if(!_onDemandPlaying && (_iptvChannel is not null || ArchivePlayback || RemoteSlot)) {
                    if(_externalPlayback?.UserAgent is {Length:>0} agent)media.AddOption(":http-user-agent="+agent);
                    if(_externalPlayback?.Referrer is {Length:>0} referer)media.AddOption(":http-referrer="+referer);
                }
                // Native MP4 HTTP demux can freeze its time at 250 ms for video-only files.
                // Archive scheduling needs absolute source time for cuts and resumed footage.
                var relayedFile=_localOpening?.Segment.Path?.StartsWith("/api/v1/archive/",StringComparison.Ordinal)==true;
                if(!_onDemandPlaying && (ArchivePlayback || RemoteSlot || relayedFile) || _onDemandPlaying && _currentOnDemandItem?.IsArchive==true)
                    media.AddOption(":demux=avformat");
                if(LocalPlayback && !_onDemandPlaying && _music is null && _localOpening is {} local)
                {
                    PlaybackDiagnostics.Write("local-segment-open",new{offset=local.SourcePositionMs,stop=local.Segment.SourceOffsetMs+local.Segment.Stop-local.Segment.Start,kind=local.Segment.Kind});
                    media.AddOption(":start-time="+(local.SourcePositionMs/1000).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    media.AddOption(":stop-time="+((local.Segment.SourceOffsetMs+local.Segment.Stop-local.Segment.Start)/1000).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                // VLC 3 ignores EXT-X-START on an open EVENT playlist and can
                // choose a later live segment. This presentation already starts
                // at our selected position; explicitly seek to its beginning.
                if(!LocalPlayback && !_onDemandPlaying && _streamSections.Current is not null)media.AddOption(":start-time="+Math.Max(0.001,_streamSeek/1000d).ToString(System.Globalization.CultureInfo.InvariantCulture));
                // Our per-file HLS streams retain unread segments. Preserve the adaptive
                // queue on pause instead of VLC's live-edge reset (which loses position
                // and recreates the decoder). Applies to both streaming modes.
                if (!LocalPlayback && !_onDemandPlaying && _music is null && _streamSections.Current is not null)
                    media.AddOption(":demux-filter=y2kable-pause");
                // Live HLS must drain the previous file before VLC resets its clock.
                // The plugin is version-gated and ignores non-adaptive inputs.
                if (!LocalPlayback && !_onDemandPlaying && _music is null && _iptvChannel is null && _streamSections.Current is null && System.IO.File.Exists(
                    System.IO.Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64", "plugins", "demux", "liby2kable_drain_plugin.dll")))
                    media.AddOption(":demux-filter=y2kable-drain");
                if(_music is not null)media.AddOption(":start-time="+_musicStartSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _player.Scale=0;
                _player.AspectRatio = "";
                SetNativePlaybackCrop("");
                _appliedCropGeometry = "";
                if (_playbackSettings.DirectPlay && !LocalPlayback && !_onDemandPlaying && _iptvChannel is null && _directPlay is not null)
                    media.AddOption(":http-user-agent=" + _directPlay.UserAgent);
                // Mute setters can be ignored with no active audio output. Restore
                // saved volume/mute after this stream starts, never on the old one.
                Interlocked.Exchange(ref _audioOpenGeneration, generation);
                if(generation!=Interlocked.Read(ref _playbackGeneration)||stillCurrent?.Invoke()==false)return;
                _boundFiller = !_onDemandPlaying && LocalPlayback && _localOpening?.Segment.Kind is "commercial" or "bumper";
                Interlocked.Exchange(ref _boundGeneration,generation);
                if (!_player.Play(media)) throw new InvalidOperationException("VLC could not open this channel.");
                _blackTransitionOpened=true;
            });
        }
        catch (Exception ex)
        {
            PlaybackDiagnostics.Write("media-open-failed",new{error=ex.GetType().Name});
            if (_channelDirectoryClosed || generation != Interlocked.Read(ref _playbackGeneration) || stillCurrent?.Invoke()==false) return false;
            StatusText.Text = $"Playback could not start: {ex.Message}";
            StatusText.Visibility = Visibility.Visible;
            return false;
        }
        finally{Interlocked.Decrement(ref _streamChangeCount);}
    }

    private void StopPlayback()
    {
        SilencePlaybackAudio();
        CancelSavedStream();
        ResetActivePlayback();
        StopMusic();
        HideOnDemandTransport();
        ResetTemporaryCrop();
        _liveSubtitles.Reset(null);
        CancelChannelTune();
        _bugRequest?.Cancel();
        _bugExpected = false; HideChannelBug();
        _branding = null; _bugChannel = null; _bugTimeOrigin = null; _viewedClock.Reset();
        CancelDirectPlay();
        Interlocked.Increment(ref _playbackGeneration);
        _delayedFeed.CancelTune();
        if (_playbackSwitches is not null) _ = StopPlaybackAsync();
    }

    private async Task StopPlaybackAsync()
    {
        SilencePlaybackAudio();
        Interlocked.Exchange(ref _boundGeneration,-1);
        if(!_residentHidden && !_channelDirectoryClosed)BeginBlackTransition();
        try { if (_playbackSwitches is not null) await _playbackSwitches.SwitchAsync(null); }
        catch (Exception) { /* Closing or already stopped. */ }
    }
}
