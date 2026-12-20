using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Y2Kable;

public partial class MainWindow
{
    private void AttachVideoOverlaySizing(Window overlay)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(overlay).Handle);
        if (source is null) return;
        source.AddHook(VideoOverlaySizingMessage);
        EventHandler restoreScale = (_, _) => RestoreVideoOverlayScale(overlay);
        overlay.LayoutUpdated += restoreScale;
        overlay.Closed += (_, _) =>
        {
            overlay.LayoutUpdated -= restoreScale;
            source.RemoveHook(VideoOverlaySizingMessage);
        };
        // The HWND can already have been measured before Loaded, with a saved
        // overscan setting. Reapply its requested size once after attaching the
        // hook so Windows and WPF both refresh those initial cached limits.
        overlay.Dispatcher.BeginInvoke(() =>
        {
            if (_videoOverlayWindow != overlay || !overlay.IsVisible) return;
            var dpi = VisualTreeHelper.GetDpi(overlay);
            if (!double.IsFinite(overlay.Width) || !double.IsFinite(overlay.Height)) return;
            MoveMonitorWindow(source.Handle, IntPtr.Zero, 0, 0,
                (int)Math.Ceiling(overlay.Width * dpi.DpiScaleX),
                (int)Math.Ceiling(overlay.Height * dpi.DpiScaleY), 0x0016); // No move, z-order or activation.
            overlay.InvalidateMeasure();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void RestoreVideoOverlayScale(Window overlay)
    {
        // LibVLCSharp 3.10.1 scales the foreground window's visual root when its
        // video host is transformed, but does not reset that scale when the host
        // returns to 1:1. The leftover X/Y scale distorts info and volume while
        // video and the guide (a different surface) remain correctly proportioned.
        if (!overlay.IsVisible || !PlayerView.IsVisible || Window.GetWindow(PlayerView) != this ||
            VisualTreeHelper.GetChildrenCount(overlay) == 0 ||
            VisualTreeHelper.GetChild(overlay, 0) is not FrameworkElement root ||
            root.LayoutTransform is not ScaleTransform scale ||
            PlayerView.Template?.FindName("PART_PlayerHost", PlayerView) is not FrameworkElement host ||
            host.ActualWidth <= 0 || host.ActualHeight <= 0 ||
            PresentationSource.FromVisual(host) is null ||
            PresentationSource.FromVisual(this)?.CompositionTarget is not { } target)
            return;

        // Preserve real ancestor scaling. Screen Fit changes margins/viewport
        // dimensions, not this transform. DPI is handled by WPF itself.
        var transform = PlayerView.TransformToAncestor(this);
        var origin = transform.Transform(new Point(0, 0));
        var x = transform.Transform(new Point(1, 0)) - origin;
        var y = transform.Transform(new Point(0, 1)) - origin;
        if (Math.Abs(x.X - 1) > .000001 || Math.Abs(x.Y) > .000001 ||
            Math.Abs(y.X) > .000001 || Math.Abs(y.Y - 1) > .000001)
            return;

        // Match the library's current host-to-screen calculation, including
        // native pixel rounding. Forcing exact 1:1 at fractional viewport sizes
        // would fight its layout handler; use the actual current scale instead.
        var start = target.TransformFromDevice.Transform(host.PointToScreen(new Point()));
        var end = target.TransformFromDevice.Transform(host.PointToScreen(new Point(host.ActualWidth, host.ActualHeight)));
        var expectedX = Math.Abs(end.X - start.X) / host.ActualWidth;
        var expectedY = Math.Abs(end.Y - start.Y) / host.ActualHeight;
        if (!double.IsFinite(expectedX) || !double.IsFinite(expectedY) || expectedX <= 0 || expectedY <= 0 ||
            (Math.Abs(scale.ScaleX - expectedX) < .000001 && Math.Abs(scale.ScaleY - expectedY) < .000001))
            return;

        if (Math.Abs(scale.ScaleX - expectedX) > .01 || Math.Abs(scale.ScaleY - expectedY) > .01)
            PlaybackDiagnostics.Write("overlay-scale-restored", new
        {
            previousX = scale.ScaleX, previousY = scale.ScaleY,
            restoredX = expectedX, restoredY = expectedY,
            width = PlayerView.ActualWidth, height = PlayerView.ActualHeight
        });
        root.LayoutTransform = new ScaleTransform(expectedX, expectedY);
    }

    private IntPtr VideoOverlaySizingMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
    {
        if (message != 0x0024 || lparam == IntPtr.Zero) return IntPtr.Zero; // WM_GETMINMAXINFO

        // LibVLC's transparent WPF window follows the enlarged video viewport.
        // Windows' default monitor-sized tracking limit would shrink its content,
        // even though the video underneath keeps its full overscan size. Raise
        // only this window's limit to accommodate the requested viewport.
        var info = Marshal.PtrToStructure<OverlayMinMaxInfo>(lparam);
        var dpi = VisualTreeHelper.GetDpi(PlayerView);
        var factor = ExpandedVideoViewport ? OverscanOptions.ZoomFactor(_overscan.ZoomPercent) : 1d;
        info.MaxTrackSize.X = Math.Max(info.MaxTrackSize.X, (int)Math.Ceiling(PresentationWidth * factor * dpi.DpiScaleX));
        info.MaxTrackSize.Y = Math.Max(info.MaxTrackSize.Y, (int)Math.Ceiling(PresentationHeight * factor * dpi.DpiScaleY));
        Marshal.StructureToPtr(info, lparam, false);
        // Let WPF process the adjusted limits too; it caches them for measurement.
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OverlayPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OverlayMinMaxInfo
    {
        public OverlayPoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }
}
