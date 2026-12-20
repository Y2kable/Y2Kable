using System.Diagnostics;
using System.Windows;
using Y2Kable.Core;

namespace Y2Kable;
public partial class MainWindow
{
    private PlaybackSettings _playbackSettings = new();
    private DirectPlaySession? _directPlay;
    private CancellationTokenSource? _directTune;
    private bool _tuneInProgress;
    private Task _directDeparture = Task.CompletedTask;
    private TimeSpan EffectivePlaybackDelay => (_playbackSettings.DirectPlay || LocalPlayback) ? TimeSpan.Zero : _delayedFeed.PlaybackDelay;

    private void LoadPlaybackPreferences()
    {
        _playbackSettings = new PlaybackSettingsStore().Load();
        var localChoice = ReadLocalPlaybackChoice();
        if (localChoice is not null) _playbackSettings = _playbackSettings with { Mode = localChoice, DirectPlay = localChoice == "Direct" };
        _channelCommit.SettleDelay = TimeSpan.FromMilliseconds(_playbackSettings.ChannelSettleMilliseconds);
        if (_playbackSettings.DirectPlay && !LocalPlayback)
        {
            _guideData.CurrentPlaybackDelay = TimeSpan.Zero;
            _directPlay = new DirectPlaySession(RuntimeConfig.TunarrBaseUrl, (kind, data) => PlaybackDiagnostics.Write("direct-"+kind,data));
        }
    }
    private void ApplyPcPixelation(int milliseconds)
    {
        if (milliseconds is not (0 or 500 or 1000)) return;
        _playbackSettings = _playbackSettings with { ChannelSettleMilliseconds = milliseconds };
        _channelCommit.SettleDelay = TimeSpan.FromMilliseconds(milliseconds);
    }
    private void CancelDirectPlay()
    {
        _directTune?.Cancel(); _directTune?.Dispose(); _directTune = null;
        if (_directPlay is not null) _directDeparture = StopAndLeaveDirectAsync(_directDeparture);
    }
    private async Task StopAndLeaveDirectAsync(Task previous)
    {
        // A failed cleanup must not block the next channel change.
        try{await previous;}catch(Exception ex){PlaybackDiagnostics.Write("direct-departure-retry",new{error=ex.GetType().Name});}
        await StopPlaybackAsync();
        if (_directPlay is not null)try{await _directPlay.LeaveAsync();}catch(Exception ex){PlaybackDiagnostics.Write("direct-departure-failed",new{error=ex.GetType().Name});}
    }

    private async Task ApplyPcPlaybackModeAsync(Y2Kable.AdminTools.ClientFamilyPolicy? policy)
    {
        var requested=PlaybackSettings.ResolveHostMode(policy,ReadLocalPlaybackChoice(),new PlaybackSettingsStore().Load().DirectPlay);
        if (_channelDirectoryClosed || requested==_playbackSettings.ResolvedMode) return;
        if (!_playbackReady) return;
        var resumeLive=!_residentHidden && !_onDemandPlaying && !_bedtimeBlocked && !_fakePowerOff && !_auxActive;
        if (!_onDemandPlaying)
        {
            StopPlayback();
            await _directDeparture;
            await StopPlaybackAsync();
        }
        else { _directTune?.Cancel(); if(_directPlay is not null) await _directPlay.LeaveAsync(); }
        if(_directPlay is not null) await _directPlay.DisposeAsync(); _directPlay=null;
        if(requested=="Normal") await _delayedFeed.StartAsync();
        _playbackSettings=_playbackSettings with {DirectPlay=requested=="Direct",Mode=requested};
        _guideData.CurrentPlaybackDelay=EffectivePlaybackDelay;
        if(requested=="Direct") _directPlay=new DirectPlaySession(RuntimeConfig.TunarrBaseUrl,(kind,data)=>PlaybackDiagnostics.Write("direct-"+kind,data));
        if(resumeLive && Channels.Length>0) PlayChannel(_channelIndex,showBanner:false,skipPixelation:true);
    }

    private string? ReadLocalPlaybackChoice()
    {
        try {
            var path=System.IO.Path.Combine(BetaPaths.LocalData(),"Y2Kable","playback-settings.json");
            if(!System.IO.File.Exists(path))return new PlaybackSettingsStore().Load().Mode;
            using var doc=System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
            var mode=doc.RootElement.TryGetProperty("Mode",out var m)?m.GetString():null;
            return mode is "Local" or "Direct" or "Normal"?mode:null;
        }catch{return null;}
    }
}
