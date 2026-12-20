using System.Windows;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly LastChannelHistory _lastChannel = new();
    private string? _tuningChannelId;

    private void ReturnToLastChannel()
    {
        var id = _lastChannel.Recall(Channels.ElementAtOrDefault(_channelIndex)?.Id,
            candidate => Channels.Any(c => c.Id == candidate && c.Available), _onDemandPlaying);
        if (id is null) return;
        var index = Array.FindIndex(Channels, c => c.Id == id);
        if (IsOnDemandVisible) { _onDemandEntryChannelIndex = _channelIndex; ExitOnDemand(); }
        if (GuideOverlay.Visibility == Visibility.Visible) HideGuide();
        PlayChannel(index, skipPixelation: true);
    }
}
