using System.Windows;
using System.Windows.Input;

namespace Y2Kable;

public partial class MainWindow
{
    private bool _fakePowerOff;
    private bool _powerEnteredFullscreen;
    private bool _shiftTapPending;
    private bool _textKeyRepeat;

    private void Window_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (IsOnDemandSearchEditing) return;
        var action = RemoteKeyboard.Symbol(e.Text);
        if (_fakePowerOff || _bedtimeBlocked) { e.Handled = true; return; }
        if (action == PlaybackKeyAction.None || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        _shiftTapPending = false;
        e.Handled = true;
        if (_textKeyRepeat) return;
        ResetGuideInactivityTimer();
        ResetOnDemandInactivityTimer();
        switch (action)
        {
            case PlaybackKeyAction.Rewind: RewindPlayback(); break;
            case PlaybackKeyAction.Live: ReturnToTimeshiftMarker(); break;
            case PlaybackKeyAction.Pause: ToggleTimeshiftPause(); break;
        }
    }

    private void ToggleInfo()
    {
        if (_channelIndex >= 0 && _channelIndex < Channels.Length)
            _clockPanel.ChannelSelected(Channels[_channelIndex].Id, Channels[_channelIndex].Number, recall: true);
        if (_onDemandPlaying) ShowOnDemandTransport("INFO");
        if (IsOnDemandVisible) ExitOnDemand();
        if (GuideOverlay.Visibility == Visibility.Visible) HideGuide();
        _channelBannerTimer.Stop();
        ChannelBanner.Visibility = ChannelBanner.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (ChannelBanner.Visibility == Visibility.Visible)
        {
            _channelBannerTimer.Interval = TimeSpan.FromSeconds(5);
            _channelBannerTimer.Start();
        }
    }

    private async Task ToggleKeyboardGuideAsync()
    {
        if (GuideOverlay.Visibility == Visibility.Visible) { await CycleInfoGuideAsync(); return; }
        if (IsOnDemandVisible) { await ReturnFromOnDemandToGuideAsync(); return; }
        await ShowGuideAsync();
    }

    private void ToggleFakePower()
    {
        if (_residentHidden) return;
        _fakePowerOff = !_fakePowerOff;
        _=UpdateWeatherSound();
        if (_fakePowerOff) { if(_savedStreamWaiting)CancelSavedStream(); LeaveAux(resume:false); }
        _shiftTapPending = false;
        if (_fakePowerOff)
        {
            _player.Mute = true;
            _powerEnteredFullscreen = !_isFullscreen;
            PowerOffOverlay.Visibility = Visibility.Visible;
            // Hide the native video surface too: WPF Z-order alone cannot cover VLC's HWND.
            PlayerView.Visibility = Visibility.Hidden;
            _guideInactivityTimer.Stop();
            _onDemandInactivityTimer.Stop();
            _channelBannerTimer.Stop();
            _middleMouseHoldTimer.Stop();
            _leftMouseHoldTimer.Stop();
            _rightMouseHoldTimer.Stop();
            _bothMouseHoldTimer.Stop();
            _backKeyHoldTimer.Stop();
            _backKeyDown = _backKeyHoldTriggered = false;
            _middleMouseDown = _leftMouseDown = _rightMouseDown = _mouseChordActive = false;
            _customCursorHideTimer.Stop();
            HideCustomCursor(restoreNativeCursor: false);
            Cursor = RootLayout.Cursor = PlayerView.Cursor = GuideOverlay.Cursor = Cursors.None;
            Mouse.OverrideCursor = Cursors.None;
            if (_powerEnteredFullscreen) ToggleFullscreen();
        }
        else
        {
            if (_powerEnteredFullscreen && _isFullscreen) ToggleFullscreen();
            PowerOffOverlay.Visibility = Visibility.Collapsed;
            PlayerView.Visibility = Visibility.Visible;
            ApplyPlaybackAudioState();
            if (_mouseRemoteEnabled) CaptureRemoteCursor();
            else
            {
                HideCustomCursor(restoreNativeCursor: true);
                if (GetCursorPos(out var point) && IsMouseInputForY2Kable(point)) ShowCustomCursor(point);
            }
            ResetGuideInactivityTimer();
            ResetOnDemandInactivityTimer();
            if (ChannelBanner.Visibility == Visibility.Visible) _channelBannerTimer.Start();
        }
    }
}
