using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using Y2Kable.Core;

namespace Y2Kable;
public partial class MainWindow
{
    private bool _bugExpected;
    private long _bugTuneStartedAt;
    private bool _bugTuneLogged;
    private readonly HttpClient _bugHttp = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly Dictionary<string, BitmapImage> _bugImages = new();
    private ChannelBranding? _branding;
    private string? _bugChannel;
    private DateTimeOffset? _bugTimeOrigin;
    private readonly ViewedPlaybackClock _viewedClock=new();
    private DateTimeOffset _nextBugRefresh;
    private long _bugGeneration;
    private bool _bugLoading;
    private CancellationTokenSource? _bugRequest;
    private sealed record CachedChannelBug(ChannelBranding? Branding, DateTimeOffset RefreshAt);
    private readonly Dictionary<string, CachedChannelBug> _bugChannels = new();
    private System.Windows.Threading.DispatcherTimer? _bugTimer;
    private void InitializeBugTimer()
    {
        _bugTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
        _bugTimer.Tick+=(_,_)=>UpdateChannelBug();
        // Update within the banner's visibility/layout change, rather than
        // waiting for the logo timer and allowing a frame over the Info text.
        ChannelBanner.IsVisibleChanged += (_, _) => UpdateChannelBugOcclusion();
        ChannelBanner.LayoutUpdated += (_, _) => UpdateChannelBugOcclusion();
        ChannelBugImage.SizeChanged += (_, _) => UpdateChannelBugOcclusion();
        foreach (var property in new[] { System.Windows.Controls.Primitives.Popup.HorizontalOffsetProperty, System.Windows.Controls.Primitives.Popup.VerticalOffsetProperty })
        {
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(property, typeof(System.Windows.Controls.Primitives.Popup));
            EventHandler changed = (_, _) => UpdateChannelBugOcclusion();
            descriptor.AddValueChanged(ChannelBugPopup, changed);
            Closed += (_, _) => descriptor.RemoveValueChanged(ChannelBugPopup, changed);
        }
        _bugTimer.Start(); Closed+=(_,_)=>{_bugTimer.Stop();HideChannelBug();};
        LocationChanged+=(_,_)=>{if(ChannelBugPopup.IsOpen){ChannelBugPopup.HorizontalOffset+=.01;ChannelBugPopup.HorizontalOffset-=.01;}};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)HideChannelBug();};
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)HideChannelBug();};
    }
    private DateTimeOffset ViewedLiveTime
    {
        get
        {
            if(LocalPlayback && _activePlayback is {} local)return DateTimeOffset.FromUnixTimeMilliseconds(local.PresentationTime);
            var origin = _playbackSettings.DirectPlay ? _directPlay?.PlaybackOrigin : _delayedFeed.PlaybackOrigin;
            if(origin is not null) _bugTimeOrigin=origin;
            _bugTimeOrigin ??= DateTimeOffset.UtcNow-EffectivePlaybackDelay-TimeSpan.FromMilliseconds(Math.Max(0,_player.Time));
            return _streamSections.Time(_player.Time) ?? _viewedClock.Read(_bugTimeOrigin.Value,_player.Time,Environment.TickCount64,_player.State==VLCState.Playing);
        }
    }
    private ChannelBrandingClient? _brandingClient;
    private ChannelBug? _selectedBug;
    private sealed record ChannelBug(BitmapImage Image, double Width, double HorizontalMargin, double VerticalMargin, string Position, double Opacity);
    private async Task SelectChannelBugAsync(string channel, long generation)
    {
        if (!_channelCommit.IsCurrent(generation) || _channelDirectoryClosed) return;
        if (_bugLoading && _bugChannel == channel && _bugGeneration == generation) return;
        var previous = _bugRequest;
        _bugRequest = null; _bugLoading = false;
        previous?.Cancel();
        _bugChannel = channel; _bugGeneration = generation;
        // Retain each channel's decoded images and branding across tunes. A
        // fresh visit can use them immediately, without another network wait.
        if (_bugChannels.TryGetValue(channel, out var cached))
        {
            _branding = cached.Branding; _bugExpected = _branding is not null;
            _nextBugRefresh = cached.RefreshAt;
            if (DateTimeOffset.UtcNow < cached.RefreshAt) { UpdateChannelBug(); return; }
        }
        else { _branding = null; _bugExpected = false; HideChannelBug(); }

        var request = new CancellationTokenSource();
        _bugRequest = request; _bugLoading = true;
        var token = request.Token;
        bool loaded = false;
        UpdateChannelBug();
        try
        {
            _brandingClient ??= new ChannelBrandingClient(_bugHttp, RuntimeConfig.HouseholdServerUrl, System.IO.Path.Combine(ClientRuntime.DataRoot,"Bug Cache"));
            PlaybackDiagnostics.Write("channel-logo-request", new { channel, generation });
            var value = await _brandingClient.LoadAsync(channel, token);
            var images = new Dictionary<string, BitmapImage>();
            if (value is not null)
            {
                foreach (var id in value.Assets)
                {
                    token.ThrowIfCancellationRequested();
                    if (_bugImages.TryGetValue(id, out var image)) { images[id] = image; continue; }
                    images[id] = await Task.Run(() =>
                    {
                        using var stream = File.OpenRead(_brandingClient.Images.PathFor(id));
                        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.StreamSource = stream;
                        bitmap.DecodePixelWidth = 320; bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
                    }, token);
                }
            }
            if (token.IsCancellationRequested || _channelDirectoryClosed || !_channelCommit.IsCurrent(generation) ||
                _bugChannel != channel || !ReferenceEquals(_bugRequest, request)) return;
            foreach (var image in images) _bugImages[image.Key] = image.Value;
            _bugChannels[channel] = new(value, DateTimeOffset.UtcNow.AddSeconds(60));
            _branding = value; _bugExpected = value is not null; loaded = true;
            PlaybackDiagnostics.Write("channel-logo-ready", new { channel, generation, milliseconds = Environment.TickCount64 - _bugTuneStartedAt });
            UpdateChannelBug();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { PlaybackDiagnostics.Write("channel-logo-load-failed", new { channel, error = ex.GetType().Name }); }
        finally
        {
            // An abandoned channel must not clear the next channel's request
            // or postpone its retry. Only the owning request updates this state.
            if (ReferenceEquals(_bugRequest, request))
            {
                _bugRequest = null; _bugLoading = false;
                _nextBugRefresh = DateTimeOffset.UtcNow.AddSeconds(loaded ? 60 : 5);
            }
            request.Dispose();
        }
    }
    private void ChannelBug_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateChannelBug();
    private void HideChannelBug(){ChannelBugImage.Visibility=Visibility.Collapsed;ChannelBugPopup.IsOpen=false;}
    private void UpdateChannelBug()
    {
        if(_residentHidden||!IsVisible||WindowState==WindowState.Minimized||!(IsPlaybackWindowActive()||Application.Current.Windows.OfType<Window>().Any(window=>window.IsActive&&window.Owner==this))){HideChannelBug();return;}
        if (!_channelDirectoryClosed && _bugChannel is not null && !_bugLoading && DateTimeOffset.UtcNow >= _nextBugRefresh)
            _ = SelectChannelBugAsync(_bugChannel, _bugGeneration);
        if (_music is not null || _viewerMemory.HideBug || !_bugExpected || _branding is null || _channelDirectoryClosed || _onDemandPlaying || _auxActive || _fakePowerOff || _bedtimeBlocked || IsTuning ||
            _player is null || _weatherView is null && _player.State is not (VLCState.Playing or VLCState.Paused))
        { HideChannelBug(); return; }
        using var media = _player.Media;
        if (_weatherView is null && (media is null || media.Statistics.DisplayedPictures == 0)) { HideChannelBug(); return; }
        // Anchor once to the viewed live edge, then advance with VLC rather than wall time.
        // Pause and seek therefore keep branding attached to the viewed material.
        if (_weatherView is null && _iptvChannel is null && (_activePlayback?.ShowBug != true || (LocalPlayback && _activePlayback.Segment.Key != _localOpening?.Segment.Key))) { HideChannelBug(); return; }
        var networkKey=_activePlayback?.Segment.NetworkKey;
        var asset = _weatherView is not null || _iptvChannel is not null ? _branding.AssetAt(DateTimeOffset.Now) : networkKey is not null ? _branding.Scheduled.FirstOrDefault(n=>n.Key==networkKey)?.Asset ?? _branding.DefaultAsset : _branding.NetworkAt(DateTimeOffset.FromUnixTimeMilliseconds(_activePlayback!.PresentationTime))?.Asset ?? _branding.DefaultAsset;
        if (asset is null || !_bugImages.TryGetValue(asset, out var bitmap)) { HideChannelBug(); return; }
        _selectedBug = new(bitmap, _branding.Width, _branding.HorizontalMargin, _branding.VerticalMargin, _branding.Position, _branding.Opacity);
        ChannelBugImage.Source = bitmap;
        var track = media?.Tracks.FirstOrDefault(t => t.TrackType == TrackType.Video).Data.Video ?? default;
        if (_weatherView is null && (track.Width == 0 || track.Height == 0)) return;
        var sar = track.SarNum > 0 && track.SarDen > 0 ? (double)track.SarNum / track.SarDen : 1d;
        var bug = _selectedBug;
        var aspect = _weatherView is not null || _appliedCropGeometry == "4:3" ? 4d / 3d : track.Width * sar / track.Height;
        aspect *= ScreenFitVideoGeometry.AspectScale(_screenFit,StretchScreenFitVideo);
        var width = VideoInputSurface.ActualWidth; var height = VideoInputSurface.ActualHeight;
        var custom=_bugPosition.Anchor!="channel";
        var bounds = ChannelBugLayout.Calculate(width, height, custom?width/height:aspect, (double)bug.Image.PixelWidth / bug.Image.PixelHeight,
            bug.Width, custom?_bugPosition.HorizontalInset:bug.HorizontalMargin, custom?_bugPosition.VerticalInset:bug.VerticalMargin, custom?_bugPosition.Anchor:bug.Position);
        if (bounds.IsEmpty){HideChannelBug();return;}
        var origin=RootLayout.PointFromScreen(VideoInputSurface.PointToScreen(new Point()));
        bool preview=GuideOverlay.Visibility==Visibility.Visible||IsOnDemandVisible;
        var margin=RootLayout.Margin;
        var available=preview?new Rect(origin.X,origin.Y,width,height):new Rect(-margin.Left,-margin.Top,RootLayout.ActualWidth+margin.Left+margin.Right,RootLayout.ActualHeight+margin.Top+margin.Bottom);
        bounds=BugPositionOptions.Move(new Rect(origin.X+bounds.X,origin.Y+bounds.Y,bounds.Width,bounds.Height),available,_bugPosition.VerticalOffset);
        ChannelBugImage.Width = bounds.Width; ChannelBugImage.Height = bounds.Height;
        ChannelBugCanvas.Width=bounds.Width;ChannelBugCanvas.Height=bounds.Height;
        ChannelBugPopup.HorizontalOffset=bounds.X;ChannelBugPopup.VerticalOffset=bounds.Y;
        ChannelBugImage.Opacity = Math.Clamp(bug.Opacity / 100, 0, 1); ChannelBugImage.Visibility = Visibility.Visible;ChannelBugPopup.IsOpen=true;
        UpdateChannelBugOcclusion();
        if (!_bugTuneLogged)
        {
            _bugTuneLogged = true;
            PlaybackDiagnostics.Write("channel-logo-visible", new { channel = _bugChannel, generation = _bugGeneration, milliseconds = Environment.TickCount64 - _bugTuneStartedAt });
        }
    }
}
public static class ChannelBugLayout
{
    public static Rect Calculate(double width, double height, double videoAspect, double logoAspect,
        double size = 10, double horizontalMargin = 1, double verticalMargin = 1, string position = "bottom-right")
    {
        if (width <= 0 || height <= 0 || videoAspect <= 0 || logoAspect <= 0) return Rect.Empty;
        var pw = Math.Min(width, height * videoAspect); var ph = pw / videoAspect;
        var lw = pw * Math.Clamp(size, 0, 100) / 100; var lh = lw / logoAspect;
        if (lh > ph * .3) { lh = ph * .3; lw = lh * logoAspect; }
        var mx = pw * Math.Clamp(horizontalMargin, 0, 40) / 100; var my = ph * Math.Clamp(verticalMargin, 0, 40) / 100;
        var x = position.EndsWith("left") ? mx : pw - mx - lw;
        var y = position.StartsWith("top") ? my : ph - my - lh;
        return new((width-pw)/2 + Math.Clamp(x, 0, Math.Max(0,pw-lw)), (height-ph)/2 + Math.Clamp(y, 0, Math.Max(0,ph-lh)), lw, lh);
    }
}
