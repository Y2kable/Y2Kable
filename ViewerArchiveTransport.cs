using LibVLCSharp.Shared;
using Y2Kable.Core;

namespace Y2Kable;

internal sealed class ArchivePauseClock
{
    internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);
    private TimeSpan? since;
    public void Reset()=>since=null;
    public bool Due(TimeSpan now,bool paused)
    {
        if(!paused){Reset();return false;}
        since??=now;
        if(now-since.Value<Limit)return false;
        Reset();
        return true;
    }
}

public partial class MainWindow
{
    private readonly ArchivePauseClock _pauseClock=new();
    private long? _pendingArchiveSeek;
    private TimeSpan _seekExpires;

    private void ResetArchiveTransport()
    {
        _delayedFeed.EndArchive();
        _pendingArchiveSeek=null;
        _pauseClock.Reset();
        _delayedRepairs=0;
    }

    private void CheckArchivePause()
    {
        if(_localOpening?.Segment.Kind!="program" || !RemoteSlot || !CurrentOutput)return;
        var paused=_player.State==VLCState.Paused;
        _delayedFeed.ArchivePaused(paused);
        if(!_pauseClock.Due(_recoveryClock.Elapsed,paused))return;
        _player.SetPause(false);
        _delayedFeed.ArchivePaused(false);
        ConfirmPlaybackPause(true);
        ShowPlaybackNotice("Pause limit reached. Resuming playback.");
    }

    private async Task SeekLocal(long delta)
    {
        if(_activePlayback is not {} current || _localOpening is not {} opening ||
            current.Segment.Key!=opening.Segment.Key || !CurrentOutput || _localMissing ||
            _player.State is not (VLCState.Playing or VLCState.Paused))return;
        var now=_recoveryClock.Elapsed;
        long before=current.PresentationTime;
        if(_pendingArchiveSeek is long pending && now<_seekExpires && Math.Abs(before-pending)>1500)
            before=pending;
        var target=before+delta;
        if(delta>0 && target>=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()){
            ShowPlaybackNotice("Less than 30 seconds behind. Press LIVE to catch up.");return;
        }
        if(_playbackTimeline?.At(target) is not {} next){
            ShowPlaybackNotice(delta<0?"Start of available video":"Forward unavailable");return;
        }
        var paused=_player.State==VLCState.Paused;
        var sourceTarget=(long)next.SourcePositionMs;
        CaptureTimeshiftMarker();
        if(RemoteSlot && opening.Segment.Kind=="program" && next.Segment.Key==opening.Segment.Key &&
           opening.Segment.Path==next.Segment.Path && _player.IsSeekable){
            // Keep the demuxer, audio settings, selected route and current file cache.
            _pendingArchiveSeek=target;
            _seekExpires=now+TimeSpan.FromSeconds(3);
            _remoteProgressAt=DateTimeOffset.UtcNow;
            _remoteLastPosition=sourceTarget;
            _player.Time=sourceTarget;
            ConfirmPlaybackSeek(before,target,sourceTarget);
            return;
        }
        var task=OpenLocalAt(target);
        var generation=_activeGeneration;
        await task;
        if(generation!=_activeGeneration || !LocalPlayback || _localMissing ||
           !CurrentOutput || _localOpening?.Segment.Key!=next.Segment.Key || _onDemandPlaying)return;
        if(paused)_player.SetPause(true);
        ConfirmPlaybackSeek(before,target,sourceTarget);
    }

}
