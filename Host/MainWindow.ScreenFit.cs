using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Y2Kable;

public partial class MainWindow
{
    private ScreenFitOptions _screenFit = new();
    private OverscanOptions _overscan = new();
    private BugPositionOptions _bugPosition = new();
    private static string BugPositionPath=>Path.Combine(Path.GetDirectoryName(ScreenFitPath)!,"bug-position.json");
    private static string OverscanPath => Path.Combine(Path.GetDirectoryName(ScreenFitPath)!, "overscan.json");
    private double _restoreMinWidth, _restoreMinHeight;
    private static string ScreenFitPath => Path.Combine(BetaPaths.LocalData(), "Y2Kable", "fullscreen-border.txt");
    private static string ScreenFitOptionsPath => Path.Combine(Path.GetDirectoryName(ScreenFitPath)!, "screen-fit.json");
    private double PresentationWidth => Math.Max(1, RootLayout.ActualWidth);
    private double PresentationHeight => Math.Max(1, RootLayout.ActualHeight);

    private void InitializeScreenFit()
    {
        _screenFit = ScreenFitOptions.Load(ScreenFitOptionsPath, ScreenFitPath);
        _overscan = OverscanOptions.Load(OverscanPath);
        _bugPosition=BugPositionOptions.Load(BugPositionPath);
    }

    private void ApplyScreenBorder()
    {
        if (RootLayout is null) return;
        // Screen Fit remains the reference rectangle for menus and the unzoomed picture.
        RootLayout.Margin = _screenFit.Inset(_isFullscreen, ActualWidth, ActualHeight);
        _aux3View?.Fit(_screenFit,_isFullscreen);
        UpdateVideoOverscan();
    }

    private bool ExpandedVideoViewport => _overscan.ZoomPercent > 0 && _music is null && _weatherView is null && !_auxActive
        && GuideOverlay.Visibility != Visibility.Visible && !IsOnDemandVisible;

    private void UpdateVideoViewport()
    {
        if (PlayerView is null || VideoInputSurface is null || GuideOverlay is null || OnDemandOverlay is null) return;
        // Let the native video window reach the physical client area. Keep its WPF
        // controls inset, so Screen Fit still protects banners, volume and menus.
        var factor=ExpandedVideoViewport?OverscanOptions.ZoomFactor(_overscan.ZoomPercent):1d;
        var inset=new Thickness(PresentationWidth*(factor-1)/2,PresentationHeight*(factor-1)/2,PresentationWidth*(factor-1)/2,PresentationHeight*(factor-1)/2);
        PlayerView.Margin = new Thickness(-inset.Left, -inset.Top, -inset.Right, -inset.Bottom);
        VideoInputSurface.Margin = inset;
        if (ChannelBugCanvas is not null) ChannelBugCanvas.Margin = new Thickness(0);
    }

    private void UpdateVideoOverscan()
    {
        UpdateVideoViewport();
        if(_player is null || !_playbackReady || _channelDirectoryClosed || _streamChanging)return;
        // Native auto-fit applies SAR, crop and decoder changes to the same enlarged viewport.
        if(_player.Scale!=0)_player.Scale=0;
        UpdateScreenFitStretch();
    }

    private bool StretchScreenFitVideo => _isFullscreen && GuideOverlay.Visibility!=Visibility.Visible && !IsOnDemandVisible
        && _music is null && _weatherView is null && !_auxActive;

    private void UpdateScreenFitStretch()
    {
        using var media=_player.Media;
        var track=media?.Tracks.FirstOrDefault(t=>t.TrackType==LibVLCSharp.Shared.TrackType.Video).Data.Video ?? default;
        double aspect=track.Height>0 ? track.Width*(track.SarNum>0&&track.SarDen>0?(double)track.SarNum/track.SarDen:1)/track.Height : 0;
        var geometry=ScreenFitVideoGeometry.Calculate(_screenFit,StretchScreenFitVideo,aspect,_appliedCropGeometry=="4:3",track.Width,track.Height);
        if((_player.AspectRatio??"")!=geometry.AspectRatio)_player.AspectRatio=geometry.AspectRatio;
        SetNativePlaybackCrop(geometry.CropGeometry);
    }

    private void SetNativePlaybackCrop(string geometry)
    {
        var previous=_player.CropGeometry??"";
        if(previous==geometry)return;
        // VLC 3 can retain the previous crop ratio when clearing it would leave
        // the same pixel bounds (e.g. removing 4:3 crop from a 4:3 source).
        // A subsequent SAR change then reactivates that hidden crop. Reset via
        // a distinct border first so vout_SetDisplayCrop actually clears its
        // ratio, then restore every source pixel. Both commands use its queue.
        if(geometry.Length==0 && previous.Length>0)_player.CropGeometry="0+0+0+1";
        _player.CropGeometry=geometry;
    }

    private ScreenFitDialog? _screenFitDialog;

    private void ShowScreenFit()
    {
        if (_screenFitDialog is {} existing) { existing.Close(); return; }
        bool fitDirty=false, zoomDirty=false, bugDirty=false, previewPending=false;
        bool closing=false, allowClose=false;
        Task? saveTask=null;
        var preview=new DispatcherTimer(DispatcherPriority.Background,Dispatcher) { Interval=TimeSpan.FromMilliseconds(40) };
        var save=new DispatcherTimer(DispatcherPriority.Background,Dispatcher) { Interval=TimeSpan.FromMilliseconds(400) };
        void ApplyPreview()
        {
            preview.Stop();if(!previewPending)return;previewPending=false;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            // Let WPF settle the new margin before the existing, coalesced
            // presentation pass reads ActualWidth/Height. Never force layout
            // recursively from a ComboBox selection notification.
            RootLayout.Margin=_screenFit.Inset(_isFullscreen,ActualWidth,ActualHeight);
            _aux3View?.Fit(_screenFit,_isFullscreen);
            QueuePresentationLayout();
            Dispatcher.BeginInvoke(()=>UpdateChannelBug(),DispatcherPriority.Loaded);
            PlaybackDiagnostics.Write("screen-fit-preview",new { elapsedMs=watch.Elapsed.TotalMilliseconds, width=ActualWidth,height=ActualHeight });
        }
        void Changed()
        {
            previewPending=true;if(!preview.IsEnabled)preview.Start();
            save.Stop();save.Start();
        }
        async Task SavePending()
        {
            if(saveTask is not null)await saveTask;
            if(!fitDirty&&!zoomDirty&&!bugDirty)return;
            var fit=_screenFit;var zoom=_overscan;var bug=_bugPosition;
            bool f=fitDirty,z=zoomDirty,b=bugDirty;
            // File I/O is serialized off the UI thread. If another selection
            // arrives during the write, its dirty state survives for the next pass.
            var task=Task.Run(()=> {if(f)fit.Save(ScreenFitOptionsPath);if(z)zoom.Save(OverscanPath);if(b)bug.Save(BugPositionPath);});
            saveTask=task;
            try {await task;if(f&&fit==_screenFit)fitDirty=false;if(z&&zoom==_overscan)zoomDirty=false;if(b&&bug==_bugPosition)bugDirty=false;}
            finally {if(ReferenceEquals(saveTask,task))saveTask=null;}
        }
        preview.Tick+=(_,_)=>ApplyPreview();
        save.Tick+=async(_,_)=> {save.Stop();try {await SavePending();}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {PlaybackDiagnostics.Write("screen-fit-save-failed",new { error=ex.Message });}};
        var dialog=new ScreenFitDialog(_screenFit,next=> { _screenFit=next.Normalize();fitDirty=true;Changed(); },
            _overscan,next=> {_overscan=next.Normalize();zoomDirty=true;Changed();},
            _bugPosition,next=> {_bugPosition=next.Normalize();bugDirty=true;Changed();}) {Owner=this,Topmost=Topmost};
        _screenFitDialog=dialog;
        // The viewer's mouse-remote capture and custom cursor belong only to
        // playback. A modal settings window must own an ordinary system cursor.
        _customCursorHideTimer.Stop();ReleaseRemoteCursor();HideCustomCursor(true);
        dialog.Cursor=System.Windows.Input.Cursors.Arrow;
        AttachViewerTheme(dialog,observeLayout:false);
        dialog.ContentRendered+=(_,_)=>RefreshChannelBugLayer(dialog);
        dialog.Activated+=(_,_)=> {System.Windows.Input.Mouse.OverrideCursor=null;Dispatcher.BeginInvoke(()=>RefreshChannelBugLayer(dialog),DispatcherPriority.Input);};
        dialog.Closing+=async(_,e)=> {
            if(allowClose)return;e.Cancel=true;if(closing)return;closing=true;
            ApplyPreview();save.Stop();dialog.IsEnabled=false;
            try {do {await SavePending();}while(fitDirty||zoomDirty||bugDirty);allowClose=true;_ = Dispatcher.BeginInvoke(dialog.Close,DispatcherPriority.Normal);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
                PlaybackDiagnostics.Write("screen-fit-save-failed",new {error=ex.Message});
                if(MessageBox.Show(dialog,"Could not save Screen Fit: "+ex.Message+"\n\nClose without saving these adjustments?","Screen Fit",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes){allowClose=true;_ = Dispatcher.BeginInvoke(dialog.Close,DispatcherPriority.Normal);}
            }
            finally {closing=false;dialog.IsEnabled=true;}
        };
        try {dialog.ShowDialog();}
        finally {
            preview.Stop();save.Stop();_screenFitDialog=null;
            if(IsPlaybackWindowActive()) {if(_mouseRemoteEnabled)CaptureRemoteCursor();else if(GetCursorPos(out var point))ShowCustomCursor(point);FocusPlaybackSurface();}
            Dispatcher.BeginInvoke(()=>RefreshChannelBugLayer(),DispatcherPriority.Input);
        }
    }
}
