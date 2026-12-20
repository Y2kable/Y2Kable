using System.Windows;
using System.Windows.Interop;
using System.Runtime.InteropServices;
namespace Y2Kable;
public partial class MainWindow {
    private void RefreshChannelBugLayer(Window? dialog = null)
    {
        if (dialog is not null ? !dialog.IsActive : !IsPlaybackWindowActive()) return;
        UpdateChannelBug();
        if (!ChannelBugPopup.IsOpen || PresentationSource.FromVisual(ChannelBugCanvas) is not HwndSource source) return;
        // A modal dialog can cover an open logo popup without changing IsOpen. Restore its stacking
        // order without taking focus or changing the logo preference.
        var after = dialog is null ? new IntPtr(-1) : new WindowInteropHelper(dialog).Handle;
        MoveMonitorWindow(source.Handle, after, 0, 0, 0, 0, 0x0013); // No move, size or activation.
    }
    private void AttachChannelBugToVideo(HwndSource popup)
    {
        if (PresentationSource.FromVisual(VideoInputSurface) is not HwndSource video) return;
        // The VLC overlay owns the logo popup so it stays above the video in fullscreen.
        const int ownerIndex = -8; // GWLP_HWNDPARENT changes a top-level owner.
        if (BugPopupNative.GetWindow(popup.Handle, 4) == video.Handle) return;
        BugPopupNative.SetWindowLongPtr(popup.Handle, ownerIndex, video.Handle);
        if (BugPopupNative.GetWindow(popup.Handle, 4) != video.Handle)
            PlaybackDiagnostics.Write("channel-logo-owner-failed", new { error = Marshal.GetLastWin32Error() });
    }
    private void ChannelBugPopup_Opened(object? sender,EventArgs e){
        if(PresentationSource.FromVisual(ChannelBugCanvas) is not HwndSource source)return;
        // This overlay must never receive focus or block pointer input underneath.
        AttachChannelBugToVideo(source);
        UpdateChannelBugOcclusion();
        var style=BugPopupNative.GetWindowLong(source.Handle,-20);
        BugPopupNative.SetWindowLong(source.Handle,-20,style|0x20|0x08000000);
    }
}
internal static class BugPopupNative {
    [DllImport("user32.dll")]internal static extern IntPtr GetWindow(IntPtr handle,uint command);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW",SetLastError=true)]internal static extern IntPtr SetWindowLongPtr(IntPtr handle,int index,IntPtr value);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]internal static extern int GetWindowLong(IntPtr handle,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")]internal static extern int SetWindowLong(IntPtr handle,int index,int value);
}
