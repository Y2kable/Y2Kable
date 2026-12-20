using System.Windows;
using System.Windows.Media;

namespace Y2Kable;

internal static class TvUiScale
{
    // Inputs are WPF device-independent units. Windows applies monitor DPI once,
    // after this layout transform. Never multiply by DPI again or cache a bitmap.
    public static double ReferenceFactor(double width, double height) =>
        Math.Max(0.01, Math.Min(width / 640, height / 480));

    // The volume OSD uses its 1920x1080 appearance as its reference. Fit that
    // geometry into the usable viewport in DIPs; Windows supplies DPI only once.
    public static double VolumeFactor(double width, double height, bool? referenceLayout = null) =>
        Math.Max(0.01, Math.Min(width / 1920, height / 1080)) *
        ((referenceLayout ?? CompactGuide(true, width, height)) ? 1.25 : 1);

    public static void SetScale(FrameworkElement? element, double scale)
    {
        if (element is null) return;
        if (element.LayoutTransform is ScaleTransform current &&
            Math.Abs(current.ScaleX - scale) < 0.000001 && Math.Abs(current.ScaleY - scale) < 0.000001) return;
        element.LayoutTransform = new ScaleTransform(scale, scale);
    }

    public static double Factor(bool fullscreen) => fullscreen ? 1.25 : 1;

    public static bool CompactGuide(bool fullscreen, double width, double height) =>
        fullscreen && width > 0 && height > 0 &&
        (width / height <= 1.4 || width <= 800 && height <= 600);
    // A taskbar or window border can push a 640x480 desktop's client area past the 4:3 threshold.

    public static double GuideFactor(bool fullscreen, double width, double height, bool referenceLayout = false) =>
        referenceLayout || CompactGuide(fullscreen, width, height)
            ? ReferenceFactor(width, height) * (640d / 1024) : Factor(fullscreen);

    public static double GuideTextFactor(bool fullscreen, double width, double height, bool referenceLayout = false) =>
        !referenceLayout && fullscreen && !CompactGuide(fullscreen, width, height)
            ? Math.Max(1, FullscreenGuide(width, height).RowHeight / (68 * Factor(true))) : 1;

    // Root-coordinate geometry. Keep the full widescreen feed, including its station bug.
    public static (double PreviewWidth, double PreviewHeight, double RowHeight) FullscreenGuide(double width, double height, bool referenceLayout = false)
    {
        if (referenceLayout || CompactGuide(true, width, height))
        {
            // Compact mode scales rows and text together from the 640x480 reference layout.
            var scale = GuideFactor(true, width, height, referenceLayout);
            return (width * .36, Math.Max(1, height - (46 + 5 * 68) * scale), 68 * scale);
        }
        const double timelineHeight = 46 * 1.25;
        var maxTop = Math.Max(1, height - timelineHeight - 5 * 52);
        var preferred = Math.Max(400, width * .44 * 9 / 16);
        var top = Math.Max(1, Math.Min(preferred, Math.Min(maxTop, Math.Max(1, width - 560) * 9 / 16)));
        return (top * 16 / 9, top, Math.Max(1, (height - timelineHeight - top) / 5));
    }

    public static void Apply(FrameworkElement guide, FrameworkElement actions,
        FrameworkElement? info, FrameworkElement? onDemand, bool fullscreen, double width = 0, double height = 0, bool referenceLayout = false)
    {
        var factor = Factor(fullscreen);
        var guideFactor = GuideFactor(fullscreen, width, height, referenceLayout);
        SetScale(guide, guideFactor);
        var actionFactor = (referenceLayout || CompactGuide(fullscreen, width, height)) ? 1 : 1 / factor;
        SetScale(actions, actionFactor);
        var panelFactor = (referenceLayout || CompactGuide(fullscreen, width, height)) ? guideFactor : factor;
        if (info is not null) SetScale(info, panelFactor);
        if (onDemand is not null) SetScale(onDemand, panelFactor);
    }
}
