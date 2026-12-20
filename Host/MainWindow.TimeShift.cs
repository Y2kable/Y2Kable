using LibVLCSharp.Shared;

namespace Y2Kable;

public partial class MainWindow
{
    private bool _timeshiftSessionActive;
    private int _timeshiftSessionChannelIndex = -1;
    private readonly LiveRewind _liveRewind = new();

    private bool HasTimeshiftMarker =>
        _timeshiftSessionActive && _timeshiftSessionChannelIndex == _channelIndex;

    private void CaptureTimeshiftMarker()
    {
        if (HasTimeshiftMarker) return;
        _timeshiftSessionActive = true;
        _timeshiftSessionChannelIndex = _channelIndex;
        UpdateLiveQuickActionState();
    }

    private void ToggleTimeshiftPause()
    {
        if (IsTuning) return;
        if(_weatherChannel is not null){ShowPlaybackNotice("Weather is live. Press LIVE to refresh.");return;}
        var resume = _player.State == VLCState.Paused;
        if (_onDemandPlaying)
        {
            _player.SetPause(!resume);
            ShowOnDemandTransport(resume ? "PLAY" : "PAUSED");
            ConfirmPlaybackPause(resume);
            return;
        }
        CaptureTimeshiftMarker();
        _player.Pause();
        ConfirmPlaybackPause(resume);
    }

    private void RewindPlayback()
    {
        if (IsTuning) return;
        if(_weatherChannel is not null){ShowPlaybackNotice("Weather is live. Press LIVE to refresh.");return;}
        if (_onDemandPlaying)
        {
            SeekOnDemand(-10_000);
            return;
        }
        if (_iptvChannel is not null)
        {
            if (_player.IsSeekable)
            {
                var position = _player.Time;
                var earlier = Math.Max(0, position - 30_000);
                _player.Time = earlier;
                CaptureTimeshiftMarker();
                ConfirmPlaybackSeek(position, earlier);
            }
            else ShowPlaybackNotice("This station does not provide rewind.");
            return;
        }
        if (LocalPlayback) { _ = SeekLocal(-30_000); return; }
        if (_streamSections.Current is not null) { _ = SeekStream(-30_000); return; }
        if (!_player.IsSeekable)
        {
            ShowPlaybackNotice("Rewind isn't available on this live stream");
            return;
        }
        var target = _liveRewind.Request(_player.IsSeekable, _player.Time,
            _player.Length, _player.Position, DateTime.UtcNow);
        if (target is null)
        {
            ShowPlaybackNotice("Start of available video");
            return;
        }
        CaptureTimeshiftMarker();
        var before = _player.Time;
        _viewedClock.Seek(target.Value-before);
        _player.Time = target.Value;
        if (before > target.Value) ConfirmPlaybackSeek(before, target.Value);
    }
    private void ReturnToTimeshiftMarker()
    {
        if (_onDemandPlaying)
        {
            SeekOnDemand(10_000);
            return;
        }
        if (_weatherChannel is null && _iptvChannel is null && !HasTimeshiftMarker &&
            _player.State == VLCState.Paused)
        {
            _player.SetPause(false);
            ConfirmPlaybackPause(resume: true);
            return;
        }

        // LIVE also repairs an already live station. A request alone is not a
        // successful retune. Wait for the same station's new output.
        var channel = Channels.ElementAtOrDefault(_channelIndex)?.Id;
        PlayChannel(_channelIndex, showBanner: false);
        if (IsTuning && channel != null && Channels.ElementAtOrDefault(_channelIndex)?.Id == channel)
            ConfirmPlaybackLive();
    }

    private void ClearTimeshiftMarker()
    {
        _timeshiftSessionActive = false;
        _timeshiftSessionChannelIndex = -1;
        _liveRewind.Reset();
        UpdateLiveQuickActionState();
    }

    private void UpdateLiveQuickActionState()
    {
        if (!IsInitialized) return;
        if (_onDemandPlaying)
        {
            LiveQuickActionText.Text = "+10 SEC";
            LiveQuickActionButton.ToolTip = "Go forward 10 seconds";
            LiveQuickActionButton.Opacity = 1;
            return;
        }
        LiveQuickActionText.Text = "LIVE";
        LiveQuickActionButton.ToolTip = _playbackSettings.DirectPlay ? "Return to the live channel" : "Return to Y2Kable's delayed live marker";
        LiveQuickActionButton.Opacity = HasTimeshiftMarker ? 1 : 0.72;
    }
}
