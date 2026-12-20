using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Y2Kable;

public partial class MainWindow
{
    private Window? _videoOverlayWindow;

    private void VideoInputSurface_Loaded(object sender, RoutedEventArgs e)
    {
        var overlay = Window.GetWindow(VideoInputSurface);
        if (overlay is null || overlay == this || overlay == _videoOverlayWindow) return;
        _videoOverlayWindow = overlay;
        AttachVideoOverlaySizing(overlay);
        _remoteMapperBridge?.TrackWindow(overlay);
        overlay.Activated += Window_Activated;
        overlay.Deactivated += Window_Deactivated;
        overlay.MouseLeave += Window_MouseLeave;
        overlay.MouseEnter += Window_MouseEnter;
        overlay.ForceCursor = true;
        overlay.Cursor = Cursors.None;
        overlay.IsVisibleChanged+=(_,_)=>{if(_residentHidden&&overlay.IsVisible){overlay.IsHitTestVisible=false;overlay.Hide();}};
        if(_residentHidden){overlay.IsHitTestVisible=false;overlay.Hide();}
    }

    private bool IsPlaybackWindowActive()
    {
        var foreground = GetForegroundWindow();
        return foreground != IntPtr.Zero &&
            (foreground == _windowHandle || (_discWindow?.OverlayWindow is {} discOverlay && foreground == new WindowInteropHelper(discOverlay).Handle) || (_videoOverlayWindow is not null &&
             foreground == new WindowInteropHelper(_videoOverlayWindow).Handle));
    }

    private void FocusPlaybackSurface()
    {
        if (_screenFitDialog is not null || _channelDirectoryClosed || !IsPlaybackWindowActive()) return;
        if (GuideOverlay.Visibility == Visibility.Visible || IsOnDemandVisible || _fakePowerOff || _bedtimeBlocked)
            Focus();
        else if (VideoInputSurface.IsVisible)
            VideoInputSurface.Focus();
    }
}
