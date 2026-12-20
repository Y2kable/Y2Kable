using System;
using System.IO;
using System.Diagnostics;
using Y2Kable.Themes;
namespace Y2Kable;
public partial class MainWindow
{
    internal static string? ThemeTestRoot = null;
    private readonly ThemePainter _viewerThemePainter = new();
    private bool _viewerThemeChanged, _paintingViewerTheme;
    private string? _viewerThemeError;
    private ThemeDefinition _activeTheme = new();
    private ThemeStore ViewerThemes => new(ThemeTestRoot ?? ViewerThemeProfile.Open(Path.GetDirectoryName(ScreenFitOptionsPath)!, AppContext.BaseDirectory));
    private void InitializeViewerTheme()
    {
        ReloadViewerTheme();
        RootLayout.LayoutUpdated += (_, _) => RefreshViewerTheme();
    }
    private object ReloadViewerTheme()
    {
        try
        {
            var store=ViewerThemes; var loaded=store.Load(store.SelectedId());
            _viewerThemePainter.SetTheme(loaded.Definition,loaded.Folder);
            _viewerThemePainter.Gloss=store.GlossEnabled();
            _activeTheme=loaded.Definition;
            ChannelBanner.VerticalAlignment=_activeTheme.InfoPosition=="Bottom"?System.Windows.VerticalAlignment.Bottom:System.Windows.VerticalAlignment.Top;
            PositionOnDemandTransport();
            UpdateCurrentFavoriteStar(); UpdateGuideFavoriteStar();
            _viewerThemeChanged=true; RefreshViewerTheme();
            _viewerThemeChanged=loaded.Definition.HasChanges || _viewerThemePainter.Gloss;
            ViewerThemeReloaded?.Invoke();
            _viewerThemeError=null;return new {ok=true,theme=loaded.Definition.Name,themeId=loaded.Id};
        }
        catch(Exception ex)
        {
            _viewerThemeError=ex.Message;Debug.WriteLine("Theme unchanged: "+ex.Message);
            return new {ok=false,error=ex.Message};
        }
    }
    private event Action? ViewerThemeReloaded;
    private void AttachViewerTheme(System.Windows.Window dialog,bool observeLayout=true)
    {
        var painter=new ThemePainter();bool painting=false;bool? paintedGloss=null;ThemeDefinition? paintedTheme=null;
        void Paint()
        {
            if(painting || paintedGloss is null && !_viewerThemePainter.Gloss)return;
            painting=true;
            try {
                bool gloss=_viewerThemePainter.Gloss;
                if(paintedGloss!=gloss || !ReferenceEquals(paintedTheme,_activeTheme)) {
                    // Disabling Gloss restores the dialog's own brushes.
                    var definition=gloss?_activeTheme.Copy():new ThemeDefinition();
                    definition.Guide.Image=null;definition.Info.Image=null;
                    painter.SetTheme(definition,AppContext.BaseDirectory);painter.Gloss=gloss;
                    paintedGloss=gloss;paintedTheme=_activeTheme;
                }
                painter.Apply(dialog);
            } finally {painting=false;}
        }
        dialog.Loaded+=(_,_)=>Paint();
        if(observeLayout)dialog.LayoutUpdated+=(_,_)=>Paint();
        else {dialog.SizeChanged+=(_,_)=>Paint();dialog.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,new System.Windows.RoutedEventHandler((_,_)=>dialog.Dispatcher.BeginInvoke(Paint,System.Windows.Threading.DispatcherPriority.Background)));}
        ViewerThemeReloaded+=Paint;dialog.Closed+=(_,_)=>ViewerThemeReloaded-=Paint;
    }
    private void RefreshViewerTheme()
    {
        if(!_viewerThemeChanged || _paintingViewerTheme)return;
        _paintingViewerTheme=true;
        try
        {
            _viewerThemePainter.Apply(GuideOverlay,"Guide");
            _viewerThemePainter.Apply(ChannelBanner,"Info");
            _viewerThemePainter.Apply(OnDemandOverlay,"Guide");
            _viewerThemePainter.Apply(VolumeOverlay);
            _viewerThemePainter.Apply(TransportPanel);
            _viewerThemePainter.Apply(ChannelEntryOverlay);
            if(_auxOverlay is not null)_viewerThemePainter.Apply(_auxOverlay);
        }
        finally {_paintingViewerTheme=false;}
    }
}
