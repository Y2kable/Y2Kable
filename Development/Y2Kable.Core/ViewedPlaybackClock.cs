namespace Y2Kable.Core;

// Direct-copy HLS can change its timestamp base at a file boundary. Those
// discontinuities are not user seeks. Follow ordinary player progress and
// explicitly notified seeks without interpreting a new PTS base as airtime.
public sealed class ViewedPlaybackClock
{
    private long? _lastPosition,_lastTick;
    private double _elapsed;
    private bool _rebase;
    public void Reset(){_lastPosition=null;_lastTick=null;_elapsed=0;_rebase=false;}
    public void Align(long elapsedMs){_elapsed=Math.Max(0,elapsedMs);_rebase=true;}
    public int SeekVersion {get;private set;}
    public void Seek(long deltaMs){SeekVersion++;_elapsed=Math.Max(0,_elapsed+deltaMs);_rebase=true;}
    public DateTimeOffset Read(DateTimeOffset origin,long positionMs,long tickMs,bool playing)
    {
        var wall=Math.Max(0,tickMs-(_lastTick??tickMs));
        if(positionMs<=0)
        {
            // Some direct-copy timestamp bases report zero between demux clocks.
            // Only interpolate progress here; the decoder boundary map independently
            // prevents this clock from selecting a different programme.
            if(_lastTick is not null && playing)_elapsed+=Math.Min(wall,1000);
            _lastTick=tickMs;if(_lastPosition is not null)_rebase=true;
            return origin.AddMilliseconds(_elapsed);
        }
        if(_lastPosition is null)_elapsed=positionMs;
        else if(_rebase)_rebase=false;
        else
        {
            var delta=positionMs-_lastPosition.Value;
            // VLC's interpolated time can move backwards by a few milliseconds.
            // Preserve that correction; treating it as a discontinuity adds drift.
            if(delta>=-2000&&delta<=wall+2000)_elapsed=Math.Max(0,_elapsed+delta);
            else if(playing)_elapsed+=Math.Min(wall,1000);
        }
        _lastPosition=positionMs;_lastTick=tickMs;
        return origin.AddMilliseconds(_elapsed);
    }
}
