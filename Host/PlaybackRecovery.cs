namespace Y2Kable;

// Use monotonic time for stall detection and retry deadlines.
internal sealed class PlaybackRecovery
{
    private long generation=long.MinValue,position=-1,frames=-1;
    private TimeSpan lastPicture,lastPosition,healthySince;
    private TimeSpan? lastAttempt;
    private bool initialized,wasPaused;
    public int Attempts {get;private set;}
    public bool Exhausted=>Attempts>=3;
    public bool Stalled {get;private set;}
    public void Reset(){initialized=false;Attempts=0;lastAttempt=null;wasPaused=false;Stalled=false;}
    public bool Observe(TimeSpan now,long mediaGeneration,long nextPosition,long nextFrames,bool paused,bool failed)
    {
        if(!initialized||generation!=mediaGeneration||paused||wasPaused){
            if(!initialized||paused||wasPaused)healthySince=now;
            initialized=true;generation=mediaGeneration;lastPicture=lastPosition=now;position=nextPosition;frames=nextFrames;
            wasPaused=paused;Stalled=false;return false;
        }
        if(nextFrames>frames)lastPicture=now;
        if(nextPosition>position)lastPosition=now;
        frames=nextFrames;position=nextPosition;
        var stalled=now-lastPicture>=TimeSpan.FromSeconds(15)||now-lastPosition>=TimeSpan.FromSeconds(15);
        Stalled=stalled;
        if(failed||stalled)healthySince=now;
        else if(nextFrames>0&&now-healthySince>=TimeSpan.FromSeconds(30))Attempts=0;
        var cooldown=TimeSpan.FromSeconds(5*(Attempts+1));
        if(Exhausted||(!stalled&&!failed)||(lastAttempt is {} previous&&now-previous<cooldown))return false;
        Attempts++;lastAttempt=now;lastPicture=lastPosition=healthySince=now;return true;
    }
}
