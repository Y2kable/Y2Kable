using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly TuneCommitGate<(ChannelInfo Channel, bool ShowBanner)> _channelCommit = new();
    private DispatcherTimer? _staticTimer;
    private ViewerWaitEffects? _waitEffects;
    private BitmapSource? _pixelatedTuningFrame;
    private BitmapSource? _frozenTuningFrame;
    private bool _tuningVideoExpected;
    private Task<BitmapSource?>? _tuningSnapshot;
    private bool IsTuning => _tuneInProgress;

    private void InitializeTuningOverlay()
    {
        if (_channelDirectoryClosed) return;
        _waitEffects = new ViewerWaitEffects(TuningStaticOverlay, TuningStaticImage);
        _staticTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(125) };
        _staticTimer.Tick += (_, _) =>
        {
            CommitSettledChannel();
            if (!_tuningVideoExpected || !CurrentOutput) return;
            // Playing/Vout can fire before the first picture. Check the current
            // media's actual displayed-frame count only while tuning.
            using var media = _player.Media;
            if (media is not null && media.Statistics.DisplayedPictures > 0)
            {
                if (_tuningChannelId is { } id) RememberChannel(id);
                HideTuningStatic();
            }
            else if (_player.State is VLCState.Error or VLCState.Ended)
                ShowTuningFailure();
        };
    }

    private void RequestChannelTune(ChannelInfo channel, bool showBanner, bool deferTune, bool skipPixelation = false)
    {
        var alreadyTuning = IsTuning;
        var effectEnabled = !skipPixelation && _playbackSettings.ChannelSettleMilliseconds > 0;
        var snapshot = effectEnabled && alreadyTuning ? _frozenTuningFrame : null;
        var pixelated = effectEnabled && alreadyTuning ? _pixelatedTuningFrame : null;
        // Reserve a read on the existing decoder before StopPlayback queues its
        // stop. No monitor geometry, preview resize or DPI enters this capture.
        var capture = !effectEnabled ? null : alreadyTuning ? _tuningSnapshot : CapturePlayerFrameAsync();
        StopPlayback(); // Release only this viewer; invalidate the previous tune.
        _tuneInProgress = true;
        var generation = _channelCommit.Request((channel, showBanner), deferTune);
        _bugTuneStartedAt = Environment.TickCount64; _bugTuneLogged = false;
        // Branding can load during the user's tuning interval. This does not
        // open a stream or show the next logo over the previous channel.
        if (!ChannelDirectory.MusicChannels.Contains(channel.Id)) _ = SelectChannelBugAsync(channel.Id, generation);
        _tuningSnapshot = capture;
        _frozenTuningFrame = snapshot;
        _pixelatedTuningFrame = pixelated;
        TuningStaticImage.ImageSource = pixelated ?? snapshot;
        TuningMessageBox.Visibility = Visibility.Collapsed;
        // While the snapshot worker reads the decoder, leave its current video
        // visible. Do not insert a black flash just to wait for the frozen frame.
        TuningStaticOverlay.Visibility = !effectEnabled || snapshot is not null || capture is null
            ? Visibility.Visible : Visibility.Collapsed;
        _staticTimer?.Start();
        CommitSettledChannel();
        // Start cosmetics after dispatch. A synchronous failure or music tune can
        // already have closed this wait. Up/down remains a surf even with zero settle.
        if (IsTuning && _channelCommit.IsCurrent(generation) && TuningMessageBox.Visibility != Visibility.Visible)
            _waitEffects?.Start(skipPixelation || (!deferTune && !effectEnabled));
        if (!alreadyTuning && capture is not null) _ = ApplyPlayerFrameAsync(capture);
    }

    private Task<BitmapSource?>? CapturePlayerFrameAsync()
    {
        if (_fakePowerOff || _bedtimeBlocked || _playbackSwitches is null ||
            _player.State is not (VLCState.Playing or VLCState.Paused)) return null;
        var crop = _appliedCropGeometry == "4:3";
        return _playbackSwitches.ReadAsync(() => PlayerFrameCapture.TryCapture(_player, crop));
    }

    private async Task ApplyPlayerFrameAsync(Task<BitmapSource?> capture)
    {
        try
        {
            var snapshot = await capture;
            if (snapshot is null || !IsTuning || !ReferenceEquals(capture, _tuningSnapshot) || _channelDirectoryClosed) return;
            _frozenTuningFrame = snapshot;
            TuningStaticImage.ImageSource = snapshot;
            TuningStaticOverlay.Visibility = Visibility.Visible;
            var picture = await Task.Run(() => DigitalBreakup.BuildFrame(snapshot));
            if (IsTuning && ReferenceEquals(capture, _tuningSnapshot) && !_channelDirectoryClosed)
            {
                _pixelatedTuningFrame = picture;
                TuningStaticImage.ImageSource = picture;
            }
        }
        catch { /* Keep tuning even if the cosmetic frame cannot be produced. */ }
    }

    private void CommitSettledChannel()
    {
        if (!_channelCommit.TryTake(out var selected, out var generation)) return;
        if (_residentHidden || _channelDirectoryClosed || _bedtimeBlocked || _onDemandPlaying ||
            Channels.ElementAtOrDefault(_channelIndex)?.Id != selected.Channel.Id) return;
        _ = CommitChannelAsync(selected.Channel, selected.ShowBanner, generation);
    }

    private async Task CommitChannelAsync(ChannelInfo channel, bool showBanner, long generation)
    {
        // This is the only live media open: no URL/session is created for a
        // channel passed over before the settle interval expires.
        try
        {
            // Fetch branding alongside playback setup, not after the picture
            // has opened. Music has its own presentation and logo handling.
            if (!ChannelDirectory.MusicChannels.Contains(channel.Id)) _ = SelectChannelBugAsync(channel.Id, generation);
            if(await TryWeather(channel,generation,showBanner))return;
            if(await TryIptv(channel,generation,showBanner))return;
            if(await TryMusic(channel,generation,showBanner))return;
            if (!LocalPlayback) _ = PrepareChannelTimelineAsync(channel.Id);
            if (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed) return;
            if(await StartLocalChannel(channel,generation,showBanner))return;
            string url;
            if (_directPlay is not null)
            {
                await _directDeparture;
                await StopPlaybackAsync();
                if (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed) return;
                var request = _directTune = new CancellationTokenSource();
                url = await _directPlay.SwitchToAsync(channel.Id, request.Token);
            }
            else {_directTune=new CancellationTokenSource();url = _delayedFeed.GetChannelUrl(channel.Id);}
            if (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed) return;
            url=await _streamSections.Open(url,_directPlay?.UserAgent??"",_directTune?.Token??CancellationToken.None);
            if (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed) return;
            var switched = await SwitchPlaybackAsync(url, FromType.FromLocation);
            if (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed) return;
            if (!switched) { _streamFailed=true;ShowTuningFailure(); return; }
            _streamFailed=false;
            _tuningChannelId = channel.Id;
            _tuningVideoExpected = true;
            _ = UpdateProgramBannerAsync(channel, ++_tuneGeneration, showBanner);
        }
        catch (OperationCanceledException) when (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed || _directTune?.IsCancellationRequested==true) { }
        catch (Exception ex)
        {
            if (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed) return;
            _streamFailed=true;
            PlaybackDiagnostics.Write("tune-failed",new{channel=channel.Id,error=ex.GetType().Name});
            StatusText.Text = ex.Message;
            ShowTuningFailure();
        }
    }

    private bool _unavailable;
    private void ObserveUnavailableRecovery()
    {
        if (!_unavailable || !CurrentOutput || _remoteFallback != null) return;
        using var media = _player.Media;
        if (media is null) return;
        var stats = media.Statistics;
        if (stats.DisplayedPictures <= 0 && stats.PlayedAudioBuffers <= 0) return;
        if (_tuningChannelId is { } id) RememberChannel(id);
        _streamFailed=false;
        EndBlackTransition();
        HideTuningStatic();
    }

    private void ShowTuningFailure()
    {
        if(_remoteFallback!=null)return;
        _unavailable=true;
        if(!LocalPlayback)_streamFailed=true;
        ClearTuningPicture();
        TuningStaticOverlay.Visibility = Visibility.Visible;
        TuningMessage.Text = "CHANNEL UNAVAILABLE — TRY ANOTHER CHANNEL OR PRESS LIVE";
        TuningMessageBox.Visibility = Visibility.Visible;
    }

    private void HideTuningStatic()
    {
        _unavailable=false;
        TuningMessageBox.Visibility=Visibility.Collapsed;
        _tuningChannelId = null;
        ClearTuningPicture();
        _tuneInProgress = false;
        TuningStaticOverlay.Visibility = Visibility.Collapsed;
        UpdateChannelBug();
    }

    private void ClearTuningPicture()
    {
        // Invalidate pending capture and shuffle work even when the overlay
        // stays open to display a warning.
        _waitEffects?.Stop();
        _staticTimer?.Stop();
        _tuningVideoExpected = false;
        TuningStaticImage.ImageSource = null;
        _tuningSnapshot = null;
        _frozenTuningFrame = null;
        _pixelatedTuningFrame = null;
    }

    private void CancelChannelTune()
    {
        _channelCommit.Cancel();
        HideTuningStatic();
    }
}
