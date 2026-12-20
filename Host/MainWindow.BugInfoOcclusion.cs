using System.Windows;
using System.Windows.Media;
namespace Y2Kable;
public partial class MainWindow
{
    private Rect _bugInfoCoveredArea = Rect.Empty;
    private Size _bugInfoClipSize;
    private void UpdateChannelBugOcclusion()
    {
        if (!ChannelBugPopup.IsOpen || !ChannelBugImage.IsVisible ||
            PresentationSource.FromVisual(ChannelBugImage) is null) return;
        var size = ChannelBugImage.RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        var covered = Rect.Empty;
        if (ChannelBanner.IsVisible && ChannelBanner.ActualWidth > 0 && ChannelBanner.ActualHeight > 0 &&
            PresentationSource.FromVisual(ChannelBanner) is not null)
        {
            // The independent logo window must remain above VLC, but its pixels
            // must not paint over Info. Convert through screen coordinates so
            // Screen Fit, overscan, preview scaling and DPI use the actual bounds.
            var start = ChannelBugImage.PointFromScreen(ChannelBanner.PointToScreen(new Point()));
            var end = ChannelBugImage.PointFromScreen(ChannelBanner.PointToScreen(new Point(ChannelBanner.ActualWidth, ChannelBanner.ActualHeight)));
            covered = Rect.Intersect(new Rect(size), new Rect(start, end));
        }
        if (covered == _bugInfoCoveredArea && size == _bugInfoClipSize) return;
        _bugInfoCoveredArea = covered; _bugInfoClipSize = size;
        ChannelBugImage.Clip = covered.IsEmpty ? null : new CombinedGeometry(
            GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(size)), new RectangleGeometry(covered));
    }
}
