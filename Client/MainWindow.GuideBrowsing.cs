using System.Windows;

namespace Y2Kable;
public partial class MainWindow
{
    private async Task WarmGuideCacheAsync()
    {
        var channels = Channels.Select(c => (c.Number, c.Name, c.Id)).ToArray();
        var now = _guideData.PlaybackNow;
        try { await Task.Run(() => _guideData.GetGuideAsync(channels, now, now.AddMinutes(90))); }
        catch { /* Startup playback must not depend on guide preloading. */ }
    }

    private int _guideLoadGeneration;
    private bool _guidePageLoading;

    private async Task LoadGuideWindowAsync(DateTimeOffset start, DateTimeOffset selectedTime, int channelIndex)
    {
        var generation = ++_guideLoadGeneration;
        var directoryRevision = _channelDirectoryRevision;
        var columns = GuideTimeColumns;
        start = GuideBrowsing.Clamp(start, _guideData.PlaybackNow);
        var stop = start.AddMinutes(columns * 30);
        _guidePageLoading = true;
        try
        {
            var channels = await _guideData.GetGuideAsync(Channels.Select(c => (c.Number, c.Name, c.Id)), start, stop);
            if (generation != _guideLoadGeneration || _channelDirectoryClosed || directoryRevision != _channelDirectoryRevision || GuideOverlay.Visibility != Visibility.Visible) return;
            _guideWindowStart = start;
            _guideWindowStop = stop;
            _guideTimeColumnCount = columns;
            _guideChannels = channels;
            SetGuideTimeLabels();
            if (channels.Count == 0)
            {
                BuildGuideRows();
                GuideSelectedShowText.Text = "NO VISIBLE CHANNELS";
                GuideSelectedDescriptionText.Text = "Show a channel in Admin Tools, or use Quick Actions to turn off Kid Mode.";
                return;
            }
            _guideChannelIndex = Math.Clamp(channelIndex, 0, channels.Count - 1);
            _guideProgramIndex = FindProgramAt(channels[_guideChannelIndex], selectedTime);
            BuildGuideRows();
            UpdateGuideSelection();
        }
        catch
        {
            if (generation != _guideLoadGeneration || _channelDirectoryClosed || GuideOverlay.Visibility != Visibility.Visible) return;
            GuideSelectedShowText.Text = "GUIDE UNAVAILABLE";
            GuideSelectedDescriptionText.Text = "Could not load these listings. Try moving again.";
        }
        finally { if (generation == _guideLoadGeneration) _guidePageLoading = false; }
    }

    private void PageGuide(bool forward, DateTimeOffset target)
    {
        var start = GuideBrowsing.PageStart(_guideWindowStart, target, forward, _guideTimeColumnCount, _guideData.PlaybackNow);
        if (start == _guideWindowStart) return;
        _ = LoadGuideWindowAsync(start, target, _guideChannelIndex);
    }
}
