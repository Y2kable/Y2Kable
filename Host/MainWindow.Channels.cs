using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly HttpClient _channelDirectoryHttp = new() { BaseAddress = new Uri(RuntimeConfig.TunarrBaseUrl), Timeout = TimeSpan.FromSeconds(3) };
    private ChannelDirectoryEntry[] _channelDirectory = [];
    private bool _channelDirectoryBusy;
    private bool _channelDirectoryLoaded;
    private bool _channelDirectoryClosed;
    private int _channelDirectoryRevision;
    private async Task RefreshChannelDirectoryAsync(bool beforeGuide = false, bool initial = false)
    {
        if (_channelDirectoryClosed || _channelDirectoryBusy || (!_kidModeEnabled && !initial && _channelDirectoryLoaded && !beforeGuide && (GuideOverlay.Visibility == Visibility.Visible || IsOnDemandVisible))) return;
        _channelDirectoryBusy = true;
        try
        {
            var data = await _channelDirectoryHttp.GetFromJsonAsync<JsonArray>("/api/channels") ?? throw new InvalidOperationException("Channel directory unavailable.");
            var directory = await Task.Run(()=>ChannelDirectory.Parse(data, ChannelDirectory.PolicyRoot));
            if (_channelDirectoryClosed) return;
            // Preserve index mappings while a guide or On Demand request is already using them.
            if (!_kidModeEnabled && _channelDirectoryLoaded && !initial && !beforeGuide && (GuideOverlay.Visibility == Visibility.Visible || IsOnDemandVisible)) return;
            _channelDirectory = directory;
            _channelDirectoryLoaded = true;
            var previousRevision = _channelDirectoryRevision;
            ApplyChannelDirectory(initial);
            if(!beforeGuide) RefreshFilteredGuide(previousRevision);
        }
        catch
        {
            // Keep the last working directory; an outage must not unhide channels.
            if (!_channelDirectoryLoaded) StatusText.Text = "Channel settings unavailable; retrying…";
        }
        finally { _channelDirectoryBusy = false; }
    }
    private void RefreshFilteredGuide(int previous)
    {
        if(previous==_channelDirectoryRevision || GuideOverlay.Visibility!=Visibility.Visible)return;
        // Clear the old grid and selection before awaiting guide data.
        BuildGuideRows();
        GuideSelectedChannelNameText.Text=GuideSelectedChannelNumberText.Text=GuideSelectedTimeText.Text="";
        GuideSelectedEpisodeCodeText.Text=GuideSelectedEpisodeText.Text=GuideSelectedDescriptionText.Text="";
        GuideSelectedShowText.Text=Channels.Length==0?"NO VISIBLE CHANNELS":"LOADING GUIDE…";
        _=LoadGuideWindowAsync(_guideWindowStart,_guideData.PlaybackNow,_guideChannelIndex);
    }
    private void CheckKidBlockBoundary()
    {
        if(!_kidModeEnabled || !_channelDirectoryLoaded || _channelDirectoryClosed)return;
        var at=ChannelDirectory.PolicyTime;
        foreach(var row in _channelDirectory)
        {
            if(row.KidBlocks is null || row.VisibleAt(true,at)==Channels.Any(c=>c.Id==row.Id))continue;
            var previous=_channelDirectoryRevision;
            ApplyChannelDirectory();
            RefreshFilteredGuide(previous);
            break;
        }
    }
    private void ApplyChannelDirectory(bool initial = false)
    {
        if (!_channelDirectoryLoaded) return;
        var next = ChannelDirectory.Visible(_channelDirectory, _kidModeEnabled).Select(c => new ChannelInfo(c.Number, c.Name, c.Id, c.Available)).ToArray();
        if (next.SequenceEqual(Channels)) return;
        // The first playable list can arrive on a retry, or while playback is blocked.
        // Restore by saved ID before any retry or reconnect can tune the first row.
        var restoreSelection = !Channels.Any(c => c.Available);
        var currentId = Channels.ElementAtOrDefault(_channelIndex)?.Id;
        var wasAvailable = Channels.ElementAtOrDefault(_channelIndex)?.Available == true;
        var markerId = HasTimeshiftMarker ? currentId : null;
        Channels = next;
        _channelDirectoryRevision++;
        var kept = Array.FindIndex(Channels, c => c.Id == currentId);
        _channelIndex = restoreSelection ? RememberedChannelIndex()
            : kept >= 0 ? kept : Math.Max(0, Array.FindIndex(Channels, c => c.Available));
        _guideEntryChannelIndex = _guideChannelIndex = _channelIndex;
        _onDemandEntryChannelIndex = _channelIndex;
        _guideChannels = [];
        if(_auxActive || _onDemandPlaying)return;
        if(!initial && kept<0 && currentId!=null)
        {
            ++_tuneGeneration;
            _bannerRequest.Cancel();
            ClearTimeshiftMarker();
            StopPlayback();
            _currentProgramMetadata=null;
        }
        if(_bedtimeBlocked || _residentHidden || _fakePowerOff)return;
        if(IsOnDemandVisible && kept>=0)return;
        if (Channels.Length == 0) { ShowNoVisibleChannels(); return; }
        if (!initial && !Channels[_channelIndex].Available) { ShowUnavailableChannel(); return; }
        if (markerId is not null && Channels.Any(c => c.Id == markerId)) _timeshiftSessionChannelIndex = _channelIndex;
        if (!initial && (!wasAvailable || !Channels.Any(c => c.Id == currentId))) PlayChannel(_channelIndex);
        else { ChannelNumber.Text = Channels[_channelIndex].Number; ChannelName.Text = Channels[_channelIndex].Name.ToUpperInvariant(); }
    }
    private void ShowNoVisibleChannels()
    {
        ++_tuneGeneration;
        ClearTimeshiftMarker(); StopPlayback(); _currentProgramMetadata = null;
        ChannelNumber.Text = ""; ChannelName.Text = "Y2KABLE";
        ShowNameText.Text = "No visible channels";
        ScheduleTimeText.Text = EpisodeLineText.Text = EpisodeCodeText.Text = DescriptionText.Text = "";
        EpisodeFavoriteStar.Visibility = Visibility.Collapsed;
        StatusText.Text = "Show a channel in Admin Tools, or turn off Kid Mode using Quick Actions.";
        StatusText.Visibility = ChannelBanner.Visibility = Visibility.Visible;
    }
    private async Task ApplyKidChannelFilterAsync()
    {
        var guideWasOpen = GuideOverlay.Visibility == Visibility.Visible;
        var stoppedDemand=_kidModeEnabled && _onDemandPlaying;
        if(stoppedDemand)
        {
            ++_tuneGeneration;
            StopPlayback(); _onDemandPlaying=false; _currentOnDemandItem=null;
        }
        if (guideWasOpen) HideGuide();
        var previous=_channelDirectoryRevision;
        ApplyChannelDirectory();
        if(stoppedDemand && previous==_channelDirectoryRevision && !IsOnDemandVisible && !_bedtimeBlocked)PlayChannel(_channelIndex);
        if(IsOnDemandVisible) _=LoadOnDemandLibraryAsync(++_onDemandOpenGeneration);
        // The paired Host can omit blocked rows. Requery on both policy changes.
        await RefreshChannelDirectoryAsync(beforeGuide:true);
        if (guideWasOpen)
        {
            await ShowGuideAsync();
            _guideOptionIndex = 6; _guideOptionsFocused = true;
            GuideQuickActionsPanel.Visibility = Visibility.Visible;
            UpdateGuideOptionSelection(); UpdateGuideFooterInstructions();
        }
    }
    private void ShowUnavailableChannel()
    {
        ++_tuneGeneration; ClearTimeshiftMarker(); StopPlayback(); _currentProgramMetadata = null;
        ChannelNumber.Text = Channels[_channelIndex].Number; ChannelName.Text = Channels[_channelIndex].Name.ToUpperInvariant();
        ShowNameText.Text = "No available programs";
        ScheduleTimeText.Text = EpisodeLineText.Text = EpisodeCodeText.Text = DescriptionText.Text = "";
        EpisodeFavoriteStar.Visibility = Visibility.Collapsed;
        StatusText.Text = "Content is unavailable. Missing content is kept for later in Maintenance → Clean Up Library.";
        StatusText.Visibility = ChannelBanner.Visibility = Visibility.Visible;
    }
}
