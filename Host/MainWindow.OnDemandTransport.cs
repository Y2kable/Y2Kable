using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly OnDemandTransport _onDemandTransport = new();
    private readonly Stopwatch _transportClock = Stopwatch.StartNew();
    private DispatcherTimer? _transportTimer;

    private void InitializeOnDemandTransport()
    {
        InitializePlaybackIndicator();
        _transportTimer = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(100) };
        _transportTimer.Tick += (_, _) => UpdateOnDemandTransport();
        LocationChanged += (_, _) => PositionOnDemandTransport();
        RootLayout.SizeChanged += (_, _) => PositionOnDemandTransport();
        StateChanged += (_, _) => PositionOnDemandTransport();
        Deactivated += (_, _) => HideOnDemandTransport();
    }

    private void ShowOnDemandTransport(string action)
    {
        if (!_onDemandPlaying || !_onDemandPlaybackReady || _fakePowerOff || _bedtimeBlocked) return;
        _onDemandTransport.Show(_transportClock.ElapsedMilliseconds);
        TransportActionText.Text = string.IsNullOrWhiteSpace(_currentOnDemandItem?.SeriesTitle) ? _currentOnDemandItem?.Title ?? "ON DEMAND" : _currentOnDemandItem.SeriesTitle;
        TransportPopup.IsOpen = true;
        PositionOnDemandTransport();
        UpdateOnDemandTransport();
        _transportTimer?.Start();
    }

    private void SeekOnDemand(long delta)
    {
        if (!_onDemandPlaybackReady) return;
        if (!_player.IsSeekable) { ShowOnDemandTransport("SEEK UNAVAILABLE"); return; }
        var before = _player.Time;
        var target = _onDemandTransport.Seek(before, _player.Length, delta,
            _transportClock.ElapsedMilliseconds);
        _player.Time = target;
        ShowOnDemandTransport(delta < 0 ? "−10 SEC" : "+10 SEC");
        if (Math.Sign(target - before) == Math.Sign(delta))
            ConfirmPlaybackSeek(before, target);
    }

    private void UpdateOnDemandTransport()
    {
        var opacity = _onDemandTransport.Opacity(_transportClock.ElapsedMilliseconds);
        if (!_onDemandPlaying || !_onDemandPlaybackReady || _channelDirectoryClosed ||
            _fakePowerOff || _bedtimeBlocked || _residentHidden || opacity <= 0)
        { HideOnDemandTransport(); return; }
        var reliable = _currentOnDemandItem?.StreamId is null || _savedStreamFinite && _player.IsSeekable;
        var duration = reliable ? Math.Max(0, _player.Length) : 0;
        TransportProgress.Visibility=TransportTimeText.Visibility=duration>0?Visibility.Visible:Visibility.Collapsed;
        var position = _onDemandTransport.Position(_player.Time, duration, _transportClock.ElapsedMilliseconds);
        TransportTimeText.Text = OnDemandTransport.TimeText(position) + " / " +
            (duration > 0 ? OnDemandTransport.TimeText(duration) : "--:--");
        TransportProgress.Maximum = Math.Max(1, duration);
        TransportProgress.Value = duration > 0 ? position : 0;
        TransportPanel.Opacity = opacity;
    }

    private void PositionOnDemandTransport()
    {
        if (!TransportPopup.IsOpen) return;
        if (WindowState == WindowState.Minimized || !IsVisible)
        { HideOnDemandTransport(); return; }
        // RootLayout includes the user's fullscreen/overscan inset. Do not anchor
        // to PlayerView: it shrinks to the preview in the guide/On Demand menu.
        var scale = OverlayScale;
        TvUiScale.SetScale(TransportPanel, scale);
        var width = Math.Max(1, Math.Min(720 * scale, RootLayout.ActualWidth - 32 * scale));
        TransportPanel.Width = width / scale;
        TransportPopup.HorizontalOffset = Math.Max(0, (RootLayout.ActualWidth - width) / 2) + 0.01;
        TransportPopup.HorizontalOffset -= 0.01;
        TransportPopup.VerticalOffset = ChannelBanner.VerticalAlignment==VerticalAlignment.Bottom ? 20*scale : Math.Max(0, RootLayout.ActualHeight - 94 * scale);
    }

    private void HideOnDemandTransport()
    {
        _transportTimer?.Stop();
        _onDemandTransport.Clear();
        TransportPopup.IsOpen = false;
    }
}
