using Y2Kable.Core;
namespace Y2Kable;
public sealed class PlaybackTimelineService:IDisposable
{
    public PlaybackTimelineService(Y2KableRuntimeConfig runtime){_ = runtime;}
    public Task<PlaybackTimeline> GetAsync(string id,DateTimeOffset from,DateTimeOffset to,CancellationToken token=default)
        =>ClientRuntime.GetAsync<PlaybackTimeline>($"playback/{id}?from={from.ToUnixTimeMilliseconds()}&to={to.ToUnixTimeMilliseconds()}",token);
    public void Dispose(){}
}
