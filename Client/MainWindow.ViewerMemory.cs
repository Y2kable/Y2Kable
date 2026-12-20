using System.IO;
using System.Windows.Threading;

namespace Y2Kable;
public partial class MainWindow
{
    private ViewerMemory _viewerMemory = new();
    private DispatcherTimer? _memorySave;
    private static string ViewerMemoryPath => Path.Combine(Path.GetDirectoryName(ScreenFitOptionsPath)!, "viewer-memory.json");
    private void InitializeViewerMemory()
    {
        _viewerMemory=ViewerMemory.Load(ViewerMemoryPath);
        _displayVolume=_viewerMemory.Volume; _volumeMuted=_viewerMemory.Muted;
        _temporaryCrop.Restore(_viewerMemory.Manual43);
        _memorySave=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(350) };
        _memorySave.Tick+=(_,_)=>FlushViewerMemory();
        Closing+=(_,_)=>FlushViewerMemory();
    }
    private int RememberedChannelIndex()
    {
        int i=Array.FindIndex(Channels,c=>c.Id==_viewerMemory.ChannelId && c.Available);
        return i>=0?i:Math.Max(0,Array.FindIndex(Channels,c=>c.Available));
    }
    private void RememberChannel(string id)
    {
        _viewerMemory=_viewerMemory with {ChannelId=id}; SaveViewerMemory();
    }
    private void SaveViewerMemory()
    {
        _viewerMemory=_viewerMemory with {Volume=_displayVolume,Muted=_volumeMuted,Manual43=_temporaryCrop.Choice};
        _memorySave?.Stop();_memorySave?.Start();
    }
    private void FlushViewerMemory()
    {
        _memorySave?.Stop();
        _viewerMemory=_viewerMemory with {Volume=_displayVolume,Muted=_volumeMuted,Manual43=_temporaryCrop.Choice};
        try { _viewerMemory.Save(ViewerMemoryPath); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
            PlaybackDiagnostics.Write("viewer-memory-save-failed",new{error=ex.GetType().Name});
        }
    }
    private void ToggleBugVisibility()
    {
        _viewerMemory=_viewerMemory with {HideBug=!_viewerMemory.HideBug};
        SaveViewerMemory();UpdateChannelBug();
        ShowPlaybackNotice(_viewerMemory.HideBug?"Channel logo hidden — B to show":"Channel logo shown — B to hide");
    }
}
