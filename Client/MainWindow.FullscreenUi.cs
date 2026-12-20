using System.Windows;

namespace Y2Kable;

public partial class MainWindow
{
    // Classify the viewport BEFORE overscan insets: independently adjusting the
    // sides/top must not switch a 4:3 screen into the widescreen layout.
    private bool ReferenceUi => TvUiScale.CompactGuide(true,
        PresentationWidth + RootLayout.Margin.Left + RootLayout.Margin.Right,
        PresentationHeight + RootLayout.Margin.Top + RootLayout.Margin.Bottom);
    private double OverlayScale => ReferenceUi ? TvUiScale.ReferenceFactor(PresentationWidth, PresentationHeight) : 1;
    private int GuideTimeColumns => !ReferenceUi && PresentationWidth >= 1500 ? 5 : 3;
    private bool _presentationLayoutQueued;

    private void QueuePresentationLayout()
    {
        if (_presentationLayoutQueued || !IsInitialized) return;
        _presentationLayoutQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _presentationLayoutQueued = false;
            if (_channelDirectoryClosed) return;
            ApplyFullscreenUiScale();
            if (GuideOverlay.Visibility == Visibility.Visible)
            {
                ConfigureResponsiveGuideLayout();
                BuildGuideRows(); UpdateGuideSelection();
                PositionPlayerInPreview(GuidePreviewHost);
                _guideResizeTimer.Stop(); _guideResizeTimer.Start();
            }
            else if (IsOnDemandVisible) PositionPlayerInOnDemandPreview();
            UpdateVideoOverscan();
            PositionOnDemandTransport();
            UpdateChannelNumberPlacement(this, EventArgs.Empty);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        QueuePresentationLayout();
    }

    private double UiScale => TvUiScale.GuideFactor(_isFullscreen, PresentationWidth, PresentationHeight, ReferenceUi);
    private double GuideTextScale => TvUiScale.GuideTextFactor(_isFullscreen, PresentationWidth, PresentationHeight, ReferenceUi);
    private double CurrentGuideRowHeight => _isFullscreen || ReferenceUi
        ? TvUiScale.FullscreenGuide(PresentationWidth, PresentationHeight, ReferenceUi).RowHeight / UiScale : 68;

    private void ApplyFullscreenUiScale()
    {
        TvUiScale.Apply(GuideOverlay, GuideQuickActionsPanel, ChannelBanner, OnDemandOverlay, _isFullscreen, PresentationWidth, PresentationHeight, ReferenceUi);
        var scale = OverlayScale;
        var volumeScale = TvUiScale.VolumeFactor(PresentationWidth, PresentationHeight, ReferenceUi);
        ScaleVolume(VolumeOverlay, volumeScale / (_discWindow is null ? 1 : OverlayScale));
        // Guide/On Demand already have a layout transform. Cancel that inherited
        // scale before applying the volume scale, so it is never multiplied twice.
        ScaleVolume(GuideVolumeOverlay, volumeScale / UiScale);
        var panelScale = ReferenceUi ? UiScale : TvUiScale.Factor(_isFullscreen);
        ScaleVolume(OnDemandVolumeOverlay, volumeScale / panelScale);
        TvUiScale.SetScale(TuningMessageBox, scale);
        TuningMessageBox.Margin = new Thickness(24 * scale);
        TvUiScale.SetScale(BedtimeOverlay, scale);
        TvUiScale.SetScale(_auxOverlay, scale);
        TvUiScale.SetScale(_musicView, scale);
        TvUiScale.SetScale(TransportPanel, scale);
        TvUiScale.SetScale(ChannelEntryOverlay, scale);
        VideoCustomCursor.Width = WindowCustomCursor.Width = 25 * scale;
        VideoCustomCursor.Height = WindowCustomCursor.Height = 34 * scale;
        UpdateUpNextSize();
    }

    private static void ScaleVolume(FrameworkElement overlay, double scale)
    {
        TvUiScale.SetScale(overlay, scale);
        overlay.Margin = new Thickness(0, 0, 0, 42 * scale);
    }

    private void PositionPlayerInPreview(FrameworkElement host)
    {
        UpdateVideoViewport();
        // ActualWidth/Height are unscaled local units. VLC is a sibling, so use root coordinates.
        RootLayout.UpdateLayout();
        var bounds = host.TransformToAncestor(RootLayout).TransformBounds(new Rect(host.RenderSize));
        PlayerView.Width = Math.Max(1, bounds.Width);
        PlayerView.Height = Math.Max(1, bounds.Height);
        PlayerView.HorizontalAlignment = HorizontalAlignment.Right;
        PlayerView.VerticalAlignment = VerticalAlignment.Top;
        UpdateVideoOverscan();
    }
}
