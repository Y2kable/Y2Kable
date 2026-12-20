using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Forms=System.Windows.Forms;
namespace Y2Kable;

public partial class MainWindow
{
    private volatile bool _residentHidden;
    private bool _residentExit;
    private bool _residentReopening;
    private Task _residentStop=Task.CompletedTask;
    private Forms.NotifyIcon? _residentTray;
    private System.Drawing.Icon? _residentIcon;
    private void InitializeResidentWindow()
    {
        _residentIcon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??(System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        _residentTray=new(){Text="Y2Kable Client",Icon=_residentIcon,Visible=true};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Open Y2Kable Client",null,(_,_)=>Dispatcher.BeginInvoke(ReopenResident));
        menu.Items.Add("Exit",null,(_,_)=>Dispatcher.BeginInvoke(ExitResident));
        _residentTray.ContextMenuStrip=menu;
        _residentTray.DoubleClick+=(_,_)=>Dispatcher.BeginInvoke(ReopenResident);
        Closing+=ResidentClosing;
        Closed+=(_,_)=>{_residentTray.Visible=false;_residentTray.Dispose();menu.Dispose();_residentIcon.Dispose();};
        Application.Current.SessionEnding+=(_,_)=>_residentExit=true;
    }
    private void ResidentClosing(object? sender,CancelEventArgs e)
    {
        if(_residentExit)return;
        e.Cancel=true;
        if(_residentHidden)return;
        _residentHidden=true;
        // Mute immediately, then cancel pending tunes before stopping VLC off-thread.
        if(_playbackReady)_player.Mute=true;
        SaveCurrentOnDemandProgress();
        LeaveAux(resume:false);
        _onDemandPlaying=false;_onDemandPlaybackReady=false;_currentOnDemandItem=null;
        _onDemandProgressTimer.Stop();_programRefreshTimer.Stop();_activeTimer?.Stop();
        _bannerRequest.Cancel();++_tuneGeneration;
        if(IsOnDemandVisible)ExitOnDemand();
        if(GuideOverlay.Visibility==Visibility.Visible)HideGuide();
        StopPlayback();
        _channelBannerTimer.Stop();_guideInactivityTimer.Stop();_onDemandInactivityTimer.Stop();
        _customCursorHideTimer.Stop();ReleaseRemoteCursor();Mouse.OverrideCursor=null;
        HideResidentSurfaces();
        Hide();
        _residentStop=FinishResidentStopAsync();
    }
    private async Task FinishResidentStopAsync()
    {
        if(_playbackInitialization is not null)try{await _playbackInitialization;}catch{}
        await StopPlaybackAsync();await _directDeparture;
        _activeTimer?.Stop();_programRefreshTimer.Stop();
        ReleaseRemoteCursor();Mouse.OverrideCursor=null;
        if(_residentHidden)HideResidentSurfaces();
    }
    private void HideResidentSurfaces()
    {
        HideOnDemandTransport();HideChannelBug();ResetTemporaryCrop();EndBlackTransition();
        HideCustomCursor(restoreNativeCursor:true);
        PlayerView.IsHitTestVisible=false;VideoInputSurface.IsHitTestVisible=false;
        PlayerView.Visibility=Visibility.Hidden;
        if(_videoOverlayWindow is not null){_videoOverlayWindow.IsHitTestVisible=false;_videoOverlayWindow.Hide();}
        MarkPlaybackFullscreen(false);
    }
    internal void ReopenResident() => ReopenResidentCore(fullscreen:false);
    private async void ReopenResidentCore(bool fullscreen)
    {
        if(_residentExit||_channelDirectoryClosed||_residentReopening)return;
        if(!_residentHidden){Show();if(WindowState==WindowState.Minimized)WindowState=_isFullscreen?WindowState.Maximized:WindowState.Normal;Activate();RestoreResidentSurfaces();return;}
        _residentReopening=true;
        try {
        await _residentStop;
        if(_residentExit||_channelDirectoryClosed||!_residentHidden)return;
        _residentHidden=false;_fakePowerOff=false;
        PowerOffOverlay.Visibility=Visibility.Collapsed;
        PlayerView.IsHitTestVisible=true;VideoInputSurface.IsHitTestVisible=true;
        if(_videoOverlayWindow is not null)_videoOverlayWindow.IsHitTestVisible=true;
        PlayerView.Visibility=Visibility.Visible;
        Show();if(WindowState==WindowState.Minimized)WindowState=_isFullscreen?WindowState.Maximized:WindowState.Normal;Activate();
        if(_isFullscreen){_fullscreenTaskbar.BeginEntry();ApplyFullscreenBounds();}
        _activeTimer?.Start();_programRefreshTimer.Start();
        if(!_bedtimeBlocked&&Channels.Length>0)PlayChannel(_channelIndex,skipPixelation:true);
        if(fullscreen && !_isFullscreen)ToggleFullscreen();
        ActivateForRemote();
        RestoreResidentSurfaces();
        _ = Dispatcher.BeginInvoke(RestoreResidentSurfaces,System.Windows.Threading.DispatcherPriority.Loaded);
        FocusPlaybackSurface();
        } finally { _residentReopening=false; }
    }
    private void RestoreResidentSurfaces()
    {
        if(_residentHidden||_residentExit||_channelDirectoryClosed||!IsVisible||WindowState==WindowState.Minimized)return;
        PlayerView.IsHitTestVisible=true;VideoInputSurface.IsHitTestVisible=true;
        PlayerView.Visibility=Visibility.Visible;
        UpdateLayout();
        // Explicit Hide is not undone by VideoView's owner visibility tracking.
        // Its separate WPF window carries Weather, pointer graphics and input.
        if(_videoOverlayWindow is {} overlay){overlay.IsHitTestVisible=true;if(!overlay.IsVisible)overlay.Show();}
        SetMouseRemoteEnabled(_mouseRemoteEnabled);
        FocusPlaybackSurface();
    }
    internal async void ExitResident()
    {
        if(_residentExit)return;
        _residentExit=true;
        await _residentStop;
        Close();
    }
}
