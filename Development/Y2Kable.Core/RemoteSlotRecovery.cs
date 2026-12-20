namespace Y2Kable.Core;
public enum RemoteSlotAction { Continue, NextScheduledItem, RetryProgramming, HoldFallback }
public static class RemoteSlotRecovery
{
    // Only decoded pictures count as startup progress. A real decoder error
    // can end a short intermission early, but never abort a pending open here.
    public static bool WarningDue(string kind,TimeSpan quiet,bool failed)
        => kind=="program" ? quiet>=TimeSpan.FromSeconds(60) : failed || quiet>=TimeSpan.FromSeconds(10);
    public static RemoteSlotAction Decide(long now,long stop,string kind,bool failed,long retryAt,bool timeshift=false)
    {
        // A healthy segment ends on the decoder clock. The broadcast deadline
        // bounds an unavailable slot so that a failure cannot hold the channel.
        if(!failed)return RemoteSlotAction.Continue;
        if(now>=stop)return RemoteSlotAction.NextScheduledItem;
        return kind=="program"&&now>=retryAt?RemoteSlotAction.RetryProgramming:RemoteSlotAction.HoldFallback;
    }
}
