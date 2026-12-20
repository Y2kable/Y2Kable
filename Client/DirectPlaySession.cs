using System.Diagnostics;
using System.IO;
using System.Net.Http;



namespace Y2Kable;

// One viewer of a shared Tunarr Direct Play session.
public sealed class DirectPlaySession : IAsyncDisposable
{
    public string UserAgent { get; } = "Y2Kable-Direct/" + Guid.NewGuid().ToString("N");
    private readonly SemaphoreSlim _gate = new(1);
    private string? _currentChannel;
    private readonly HashSet<string> _used = [];
    private readonly HttpClient _http;
    private readonly Action<string,object> _log;
    private int _disposed;
    private bool _started;
    private readonly DirectPlaylistClock _clock=new();
    public DateTimeOffset? PlaybackOrigin=>_clock.Origin;
    public string? CaptionLocation { get; private set; }
    private readonly string _baseUrl;
    public DirectPlaySession(string tunarrUrl, Action<string,object> log)
    {
        _log=log;
        _http=new(){BaseAddress=new Uri(tunarrUrl),Timeout=TimeSpan.FromSeconds(35)};
        _baseUrl=tunarrUrl.TrimEnd('/');
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }
    public async Task<string> SwitchToAsync(string channel, CancellationToken token = default)
    {
        if (!Guid.TryParse(channel, out _)) throw new ArgumentException("Invalid channel.");
        await _gate.WaitAsync(token);
        var callerToken=token;
        using var startup=CancellationTokenSource.CreateLinkedTokenSource(token);
        startup.CancelAfter(TimeSpan.FromSeconds(45));token=startup.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (_disposed != 0) throw new ObjectDisposedException(nameof(DirectPlaySession));
            if (_currentChannel is not null && _currentChannel != channel) { await ReleaseAsync(_currentChannel); _currentChannel = null; }
            token.ThrowIfCancellationRequested();
            _clock.Reset(); CaptionLocation=null;
            _started=true; _used.Add(channel); _currentChannel=channel;
            _log("channel-selected",new{channel});
            // The direct-copy master can contain only #EXTM3U + version (no variant).
            // Bootstrap the requested session, then open its real media playlist.
            _ = await _http.GetStringAsync($"/stream/channels/{channel}.m3u8?mode=hls_direct_v2", token);
            token.ThrowIfCancellationRequested();
            var mediaPath=$"/stream/channels/{channel}/hls_direct_v2/stream.m3u8";
            var ready=Stopwatch.StartNew();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var response=await _http.GetAsync(mediaPath, token);
                var text=await response.Content.ReadAsStringAsync();
                if(response.IsSuccessStatusCode && text.Split('\n').Count(l=>l.StartsWith("#EXTINF:"))>=2)break;
                if(ready.Elapsed>TimeSpan.FromSeconds(35))throw new IOException("Tunarr has not provided the first direct-play segments yet.");
                await Task.Delay(200, token);
            }
            _log("media-playlist-ready",new{channel});
            token.ThrowIfCancellationRequested();
            // Open the master only when it advertises a subtitle rendition.
            // Legacy servers/channels retain the established media-playlist path.
            var masterPath=$"/stream/channels/{channel}/hls_direct_v2/master.m3u8";
            using var master=await _http.GetAsync(masterPath, token);
            if(master.IsSuccessStatusCode) {
                var contents=await master.Content.ReadAsStringAsync(token);
                if(contents.Contains("TYPE=SUBTITLES",StringComparison.Ordinal) && contents.Contains("#EXT-X-STREAM-INF:",StringComparison.Ordinal))
                    {
                    CaptionLocation=_baseUrl+mediaPath+"?captionClock="+Guid.NewGuid().ToString();
                    return await _clock.Open(CaptionLocation,UserAgent,token);
                }
            }
            return await _clock.Open(_baseUrl+mediaPath,UserAgent,token);
        }
        catch (Exception failure)
        {
            if (_currentChannel == channel)
            {
                try { await ReleaseAsync(channel); } catch (Exception ex) { _log("cleanup-error", new { error=ex.GetType().Name }); }
                _currentChannel = null;
            }
            if(failure is OperationCanceledException && !callerToken.IsCancellationRequested)throw new TimeoutException("The channel took too long to respond.",failure);
            throw;
        }
        finally { _gate.Release(); }
    }
    public async Task LeaveAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed != 0 || _currentChannel is null) return;
            var channel = _currentChannel; _currentChannel = null; _clock.Reset();
            try { await ReleaseAsync(channel); } catch (Exception ex) { _log("cleanup-error", new { error=ex.GetType().Name }); }
        }
        finally { _gate.Release(); }
    }
    private async Task ReleaseAsync(string channel)
    {
        // The server identifies this player's requests by its unique user agent.
        // Leaving releases only that viewer; shared sessions belong to Tunarr.
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var released = await _http.DeleteAsync($"/stream/channels/{channel}/hls_direct_v2/connection",deadline.Token);
        if (released.StatusCode != System.Net.HttpStatusCode.NotFound)
            released.EnsureSuccessStatusCode();
        _log("viewer-released", new { channel });
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref _disposed,1)!=0)return;
        await _gate.WaitAsync();
        try
        {
            if(_started&&_currentChannel is {} current)foreach(var channel in new[]{current})
                try { await ReleaseAsync(channel); } catch(Exception ex){_log("cleanup-error",new{channel,error=ex.GetType().Name});}
        }
        finally{await _clock.DisposeAsync();_http.Dispose();_gate.Release();}
    }
}
