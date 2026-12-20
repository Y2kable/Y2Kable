using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    Border? _remoteFallback;
    DateTimeOffset _remoteRetryAt,_remoteProgressAt;
    string? _waitingSlot;
    long _remoteLastPosition=-1;
    int _remoteLastPictures;
    int _delayedRepairs;
    private long DelayedPosition(ActivePlaybackState opening)
    {
        var slot=opening.Segment;
        if(_remoteLastPosition<0)return opening.PresentationTime;
        return Math.Clamp(slot.Start+(long)(_remoteLastPosition-slot.SourceOffsetMs),slot.Start,slot.Stop-1);
    }

    bool RemoteSlot=>_localOpening?.Segment.Path is {} path &&
        (path.StartsWith("/api/v1/archive/",StringComparison.Ordinal) || ArchiveMedia.TryFrom(path,out _));
    ArchiveWarning? _archiveWarning;
    string? _warningSlot;
    Task _lastWarningReport = Task.CompletedTask;
    void ReportArchiveWarning(ArchiveWarning report)
    {
        var previous = _lastWarningReport;
        _lastWarningReport = Task.Run(async () =>
        {
            await previous;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var store = new ArchiveWarningHistory(System.IO.Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!);
                    store.Record("host", Environment.MachineName, report);
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt == 0) await Task.Delay(1000);
                    else PlaybackDiagnostics.Write("archive-warning-report-failed", new { reason = ex.GetType().Name });
                }
            }
        });
    }
    void ClearRemoteFallback(string outcome = "Left channel")
    {
        if(_remoteFallback is {} view)VideoInputSurface.Children.Remove(view);
        _remoteFallback=null;
        if (_archiveWarning is {} report)
            ReportArchiveWarning(report with { Outcome = outcome, Ended = DateTimeOffset.UtcNow });
        _archiveWarning = null;
        _warningSlot = null;
        if(outcome!="Playback resumed")_waitingSlot=null;
    }
    void RemotePlaybackFailed()
    {
        _localMissing=true;
        _remoteRetryAt=DateTimeOffset.UtcNow.AddSeconds(10);
        if(!RemoteSlot){EndBlackTransition();HideTuningStatic();HideChannelBug();return;}
        if(RemoteSlotRecovery.WarningDue(_localOpening!.Segment.Kind,DateTimeOffset.UtcNow-_remoteProgressAt,true))ShowRemoteWarning();
    }
    void ShowRemoteWarning()
    {
        var state = _localOpening!;
        if (_remoteFallback != null && _warningSlot == state.Segment.Key) return;
        EndBlackTransition();HideTuningStatic();HideChannelBug();
        ClearRemoteFallback("Slot ended");
        _waitingSlot=state.Segment.Key;
        PlaybackDiagnostics.Write("remote-slot-unavailable",new{channel=state.ChannelId,slot=state.Segment.Key,stop=state.Segment.Stop});
        var copy=new StackPanel{Width=570,Margin=new Thickness(25)};
        copy.Children.Add(new TextBlock{Text=RemotePlaybackMessages.Heading,Foreground=Brushes.White,FontSize=30,FontWeight=FontWeights.Bold,TextAlignment=TextAlignment.Center,Margin=new Thickness(0,0,0,24)});
        copy.Children.Add(new TextBlock{Text=_localOpening?.Segment.Kind=="program"?RemotePlaybackMessages.Program:RemotePlaybackMessages.Filler,Foreground=Brushes.White,FontSize=21,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap});
        copy.Children.Add(ViewerWaitEffects.WarningBar());
        _remoteFallback=new Border{Background=new SolidColorBrush(Color.FromRgb(25,71,128)),IsHitTestVisible=false,Child=new Viewbox{Stretch=Stretch.Uniform,MaxWidth=1240,Margin=new Thickness(24),Child=copy}};
        // Inside the existing VLC overlay; keep guide, information and volume above it.
        VideoInputSurface.Children.Insert(0,_remoteFallback);
        _warningSlot = state.Segment.Key;
        BeginWarningReport(state);
    }
    void BeginWarningReport(ActivePlaybackState state)
    {
        if (_residentHidden || !IsVisible || state.Segment.Kind is not ("program" or "commercial" or "bumper")) return;
        if (!ArchiveMedia.TryFrom(state.Segment.Path,out var source) || source is null) return;
        var channel = Channels.FirstOrDefault(c => c.Id == state.ChannelId);
        var title = state.Segment.Kind == "program"
            ? string.Join(" – ", new[]{state.Parent?.ShowName,state.Parent?.Title}.Where(t=>!string.IsNullOrWhiteSpace(t)).Distinct())
            : state.Segment.FillerTitle;
        _archiveWarning = new(Guid.NewGuid(), state.ChannelId, channel?.Name ?? state.ChannelId, state.Segment.Id,
            state.Segment.Kind, string.IsNullOrWhiteSpace(title) ? source.File : title, source.Url, DateTimeOffset.UtcNow);
        ReportArchiveWarning(_archiveWarning);
    }
    // The broadcast clock owns live breaks. Only a moving clip already near its
    // natural end gets grace, never another full runtime after a late open.
    private bool BreakExpired(PlaybackSegment slot, DateTimeOffset now, bool output)
    {
        if(slot.Kind is not ("commercial" or "bumper") || HasTimeshiftMarker)return false;
        long late=now.ToUnixTimeMilliseconds()-slot.Stop;
        if(late<0)return false;
        const int graceMs=3000;
        if(late>=graceMs || !output || _localMissing || _remoteFallback!=null ||
            _player.State!=LibVLCSharp.Shared.VLCState.Playing || _remoteLastPictures==0 ||
            now-_remoteProgressAt>TimeSpan.FromSeconds(1))return true;
        var remaining=slot.SourceOffsetMs+slot.Stop-slot.Start-_remoteLastPosition;
        return remaining+late>graceMs+250; // allow one VLC position update of jitter
    }

    async Task<bool> TickRemoteSlot()
    {
        if(_localOpening is not {} opening)return false;
        var now=DateTimeOffset.UtcNow;
        var slot=opening.Segment;
        var remote=RemoteSlot;
        var filler=slot.Kind is "commercial" or "bumper";
        if(!remote && !filler)return false;
        var output=_archiveOpeningAt!=default && CurrentOutput;
        if(output && _player.State==LibVLCSharp.Shared.VLCState.Paused){_remoteProgressAt=now;return false;}
        if(BreakExpired(slot,now,output))
        {
            if(remote && _remoteLastPictures==0 && _archiveWarning==null && !_localAdvancing)
                BeginWarningReport(opening);
            if(_archiveWarning!=null || _remoteFallback!=null)ClearRemoteFallback("Slot ended");
            PlaybackDiagnostics.Write("break-cutoff",new{slot=slot.Key,slot.Stop,position=_remoteLastPosition});
            await AdvanceLocal();
            return true;
        }
        // A stopped player still exposes its previous media statistics. Do not
        // attribute those pictures to the pending descriptor or next open.
        if(output)
        {
            using var media = _player.Media;
            var pictures = media?.Statistics.DisplayedPictures ?? 0;
            var position = _player.Time;
            if (pictures>0 && (pictures>_remoteLastPictures || (!_localMissing && position>_remoteLastPosition))
                && _player.State==LibVLCSharp.Shared.VLCState.Playing)
            {
                if(position>_remoteLastPosition && position>opening.SourcePositionMs+3000)_delayedRepairs=0;
                _remoteLastPosition = position;
                _remoteLastPictures = pictures;
                _remoteProgressAt = now;
                _localMissing=false;
                if (_remoteFallback != null) ClearRemoteFallback("Playback resumed");
                return false;
            }
        }
        if(!remote)return false;
        var quiet=now-_remoteProgressAt;
        // Delayed programming follows the viewed clock. Give stalled reads
        // bounded chances to resume there, even after the live slot ended.
        if(HasTimeshiftMarker && !_localAdvancing){
            if(filler && (_localMissing || quiet>=TimeSpan.FromSeconds(30))){
                await AdvanceLocal();return true;
            }
            if(slot.Kind=="program" && _delayedRepairs>=2 && !_localMissing && quiet>=TimeSpan.FromSeconds(60))
                RemotePlaybackFailed(); // let normal availability and expiry rules handle exhausted retries
            if(slot.Kind=="program" && _delayedRepairs<2){
                if((_localMissing && now>=_remoteRetryAt) || (!_localMissing && quiet>=TimeSpan.FromSeconds(60))){
                    _delayedRepairs++;
                    var resume=DelayedPosition(opening);
                    _remoteProgressAt=now;
                    await OpenLocalAt(resume);return true;
                }
                if(_localMissing)return true;
            }
        }
        var action=RemoteSlotRecovery.Decide(now.ToUnixTimeMilliseconds(),slot.Stop,slot.Kind,_localMissing,_remoteRetryAt.ToUnixTimeMilliseconds(),HasTimeshiftMarker);
        if(action==RemoteSlotAction.NextScheduledItem){await AdvanceLocal();return true;}
        if(_localMissing){
            if(RemoteSlotRecovery.WarningDue(slot.Kind,quiet,true))ShowRemoteWarning();
            if(action==RemoteSlotAction.RetryProgramming&&!_localAdvancing)
                await OpenLocalAt(HasTimeshiftMarker?DelayedPosition(opening):now.ToUnixTimeMilliseconds());
            return true;
        }
        if ((_remoteLastPictures == 0 || quiet >= TimeSpan.FromMinutes(1)) &&
            now.ToUnixTimeMilliseconds() >= slot.Stop && !HasTimeshiftMarker)
        {
            _localMissing = true;
            await AdvanceLocal();
            return true;
        }
        // Keep a healthy open request alive behind the warning until video arrives.
        if (RemoteSlotRecovery.WarningDue(slot.Kind,quiet,false))ShowRemoteWarning();
        return !output || _remoteFallback != null;
    }
}
