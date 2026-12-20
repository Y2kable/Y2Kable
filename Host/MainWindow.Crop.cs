using LibVLCSharp.Shared;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Y2Kable;
public partial class MainWindow
{
    private string _appliedCropGeometry = "";
    private readonly TemporaryPictureCrop _temporaryCrop = new();
    private Popup? _pictureNotice;
    private DispatcherTimer? _pictureNoticeTimer;

    private void ToggleTemporaryCrop()
    {
        if (!_playbackReady || IsTuning || _fakePowerOff || _bedtimeBlocked) return;
        if (_currentProgramMetadata is { } program && !_onDemandPlaying)
            _temporaryCrop.Observe($"{program.Start.Ticks}:{program.Stop.Ticks}");
        _temporaryCrop.Toggle();
        SaveViewerMemory();
        UpdatePlaybackCrop(force: true);
        ShowPlaybackNotice(_temporaryCrop.Enabled ? "Manual 4:3" : "Original size");
    }

    private void ShowPlaybackNotice(string text)
    {
        if (_pictureNotice is null)
        {
            _pictureNotice = new Popup { PlacementTarget = RootLayout, Placement = PlacementMode.Relative,
                HorizontalOffset = 24, VerticalOffset = 24, StaysOpen = true, AllowsTransparency = true, IsHitTestVisible = false };
            _pictureNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _pictureNoticeTimer.Tick += (_, _) => { _pictureNoticeTimer.Stop(); _pictureNotice.IsOpen = false; };
            Closed += (_, _) => { _pictureNoticeTimer.Stop(); _pictureNotice.IsOpen = false; };
            Deactivated += (_, _) => _pictureNotice.IsOpen = false;
        }
        _pictureNotice.Child = new Border { Background = new SolidColorBrush(Color.FromRgb(52, 58, 64)),
            BorderBrush = Brushes.White, BorderThickness = new Thickness(1), Padding = new Thickness(14, 8, 14, 8),
            Child = new OverflowTextBlock { Text = text, Foreground = Brushes.White, FontSize = 18 } };
        _pictureNotice.IsOpen = true;
        _pictureNoticeTimer!.Stop(); _pictureNoticeTimer.Start();
    }

    private void ResetTemporaryCrop()
    {
        HidePlaybackIndicator();
        if (_pictureNotice is not null) _pictureNotice.IsOpen = false;
        _pictureNoticeTimer?.Stop();
    }

    private void UpdatePlaybackCrop(bool force = false)
    {
        if (_channelDirectoryClosed || _player is null || !_playbackReady) return;
        if (!_onDemandPlaying && _currentProgramMetadata is { } program)
        {
            _temporaryCrop.Observe($"{program.Start.Ticks}:{program.Stop.Ticks}");
        }
        var enabled = _temporaryCrop.Resolve(_onDemandPlaying ? _currentOnDemandItem?.CropTo43 == true : _currentProgramMetadata?.CropTo43 == true);
        // Crop is an output policy, not a decision based on Media.Tracks. Track metadata
        // can still describe the previous file during a channel's next decoder startup.
        if(!_temporaryCrop.HasChoice && !_onDemandPlaying && _activePlayback?.ShowBug != true)enabled=false;
        var geometry = enabled ? "4:3" : "";
        if (!force && geometry == _appliedCropGeometry) { UpdateVideoOverscan(); return; }
        // Keep the crop policy separate from the native ratio adjusted for Screen Fit.
        _appliedCropGeometry = geometry;
        UpdateVideoOverscan();
        UpdateChannelBug();
    }
}
