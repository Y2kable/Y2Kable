using LibVLCSharp.Shared;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Y2Kable;

// Shared only by the two WPF viewers. Neither streams nor saved media contain the OSD.
public partial class MainWindow
{
    private enum PlaybackAction { Pause, Play, Reverse, Forward, Live }
    private readonly DispatcherTimer _indicatorTimer = new(DispatcherPriority.Background);
    private PlaybackAction? _pendingIndicator;
    private long _indicatorGeneration, _indicatorDeadline;
    private double _indicatorTarget, _indicatorTolerance;
    private long _resumePosition;

    private void InitializePlaybackIndicator()
    {
        _indicatorTimer.Tick += (_, _) => UpdatePlaybackIndicator();
        Closed += (_, _) => HidePlaybackIndicator();
        Deactivated += (_, _) => HidePlaybackIndicator();
        foreach (var overlay in new FrameworkElement[] { GuideOverlay, OnDemandOverlay, BedtimeOverlay, PowerOffOverlay })
            overlay.IsVisibleChanged += (_, e) => { if (e.NewValue is true) HidePlaybackIndicator(); };
        ChannelBanner.IsVisibleChanged += (_, _) => PositionPlaybackIndicator();
        ChannelBanner.SizeChanged += (_, _) => PositionPlaybackIndicator();
        RootLayout.SizeChanged += (_, _) => PositionPlaybackIndicator();
    }

    private void ConfirmPlaybackPause(bool resume)
    {
        _resumePosition = resume ? _player.Time : -1;
        AwaitPlaybackIndicator(resume ? PlaybackAction.Play : PlaybackAction.Pause);
    }

    // Presentation times determine direction across files. VLC reports the new
    // file's own clock, including any source offset or HLS segment start.
    private void ConfirmPlaybackSeek(long before, long target, double? sourceTarget = null)
    {
        if (before < 0 || target < 0 || before == target) return;
        _indicatorTarget = sourceTarget ?? target;
        _indicatorTolerance = Math.Min(1_500, Math.Abs(target - before) / 2d);
        AwaitPlaybackIndicator(target < before ? PlaybackAction.Reverse : PlaybackAction.Forward);
    }

    private void ConfirmPlaybackLive() => AwaitPlaybackIndicator(PlaybackAction.Live);

    private void AwaitPlaybackIndicator(PlaybackAction action)
    {
        HidePlaybackIndicator();
        _pendingIndicator = action;
        _indicatorGeneration = Interlocked.Read(ref _playbackGeneration);
        _indicatorDeadline = _transportClock.ElapsedMilliseconds + (action == PlaybackAction.Live ? 30_000 : 5_000);
        _indicatorTimer.Interval = TimeSpan.FromMilliseconds(action == PlaybackAction.Live ? 125 : 50);
        _indicatorTimer.Start();
        UpdatePlaybackIndicator();
    }

    // Check only while a command is outstanding. Native pause/seek calls do
    // not return a success flag, and Play may be reported before output moves.
    private void UpdatePlaybackIndicator()
    {
        if (_pendingIndicator is not { } action || _transportClock.ElapsedMilliseconds >= _indicatorDeadline ||
            _channelDirectoryClosed || _residentHidden || !_playbackReady || _fakePowerOff || _bedtimeBlocked ||
            _auxActive || _unavailable || _remoteFallback != null || _localMissing || _savedStreamWaiting ||
            IsOnDemandVisible || GuideOverlay.Visibility == Visibility.Visible || _onDemandPlaying && !_onDemandPlaybackReady ||
            action != PlaybackAction.Live && _indicatorGeneration != Interlocked.Read(ref _playbackGeneration))
        { HidePlaybackIndicator(); return; }

        if (IsTuning || TuningStaticOverlay.Visibility == Visibility.Visible) return;
        if (action == PlaybackAction.Live && _weatherView != null)
        {
            // Weather has a separate surface. A completed tune is its readiness signal.
            ShowPlaybackIndicator(action);
            return;
        }
        if (!CurrentOutput || _blackTransition?.Visibility == Visibility.Visible) return;
        var state = _player.State;
        if (state is not (VLCState.Playing or VLCState.Paused)) return;
        var position = _player.Time;
        var confirmed = action switch
        {
            PlaybackAction.Pause => state == VLCState.Paused,
            PlaybackAction.Play => state == VLCState.Playing && position > _resumePosition,
            PlaybackAction.Live => state == VLCState.Playing && !HasTimeshiftMarker,
            _ => position >= 0 && Math.Abs(position - _indicatorTarget) <= _indicatorTolerance
        };
        if (confirmed) ShowPlaybackIndicator(action);
    }

    private void ShowPlaybackIndicator(PlaybackAction action)
    {
        _indicatorTimer.Stop();
        _pendingIndicator = null;
        var label = action.ToString();
        PlaybackIndicatorText.Text = label;
        PlaybackIndicatorSymbol.Data = (Geometry)PlaybackIndicator.Resources[label];
        PlaybackIndicatorSymbol.Fill = TransportProgress.Foreground;
        PlaybackIndicatorText.Foreground = TransportTimeText.Foreground;
        PlaybackIndicator.Background = TransportPanel.Background;
        PlaybackIndicator.BorderBrush = TransportPanel.BorderBrush;
        // Weather and music paint inside the foreground grid instead of VLC.
        System.Windows.Controls.Panel.SetZIndex(PlaybackIndicator, _weatherView != null || _music != null ? 2 : -1);
        PlaybackIndicator.Visibility = Visibility.Visible;
        PositionPlaybackIndicator();
        _indicatorTimer.Interval = TimeSpan.FromSeconds(2);
        _indicatorTimer.Start();
    }

    private void PositionPlaybackIndicator()
    {
        if (PlaybackIndicator.Visibility != Visibility.Visible) return;
        var scale = OverlayScale;
        TvUiScale.SetScale(PlaybackIndicator, scale);
        var banner = ChannelBanner.IsVisible ? ChannelBanner.ActualHeight *
            ChannelBanner.LayoutTransform.Value.M22 : 0;
        var transport = TransportPopup.IsOpen ? 94 * scale : 0;
        PlaybackIndicator.Margin = ChannelBanner.VerticalAlignment == VerticalAlignment.Bottom
            ? new Thickness(0, transport, 0, banner) : new Thickness(0, banner, 0, transport);
    }

    private void HidePlaybackIndicator()
    {
        _indicatorTimer.Stop();
        _pendingIndicator = null;
        PlaybackIndicator.Visibility = Visibility.Collapsed;
    }
}
