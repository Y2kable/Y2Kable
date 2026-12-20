using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Y2Kable.Streaming;

public sealed record GatewayOptions(TimeSpan ViewerTimeout, TimeSpan IdleGrace, TimeSpan CacheLifetime,
    long ChannelCacheBytes = 64*1024*1024, long TotalCacheBytes = 256*1024*1024)
{
    public static GatewayOptions Default { get; } = new(TimeSpan.FromSeconds(45),TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(90));
}

public sealed class StreamGateway : IAsyncDisposable
{
    public const string Route = "/api/v1/live";
    private sealed class Channel(string id)
    {
        public string Id { get; } = id;
        public bool ReleasePending;
        public readonly SemaphoreSlim Gate = new(1);
        public readonly Dictionary<string,DateTimeOffset> Viewers = new();
        public readonly Dictionary<string,DateTimeOffset> Closed = new();
        public readonly Dictionary<string,Cached> Cache = new();
        public readonly Dictionary<string,(DateTimeOffset At,string Text)> Playlists = new();
        public string? Master;
        public double Delay;
        public DateTimeOffset? Epoch;
        public DateTimeOffset? EmptySince;
        public long Bytes;
    }
    private sealed record Cached(byte[] Data, string Mime, DateTimeOffset Expires);
    public sealed record Payload(byte[] Data, string Mime, double Delay, bool Range = false);
    private readonly Dictionary<string,Channel> _channels = new();
    private readonly System.Threading.Lock _sync = new();
    private readonly IStreamSource _source;
    private readonly TimeProvider _time;
    private readonly GatewayOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _sweep;
    private long _bytes;
    public event Action<Exception>? RequestFailed;

    public StreamGateway(IStreamSource source, TimeProvider? time = null, GatewayOptions? options = null)
    {
        _source=source; _time=time??TimeProvider.System; _options=options??GatewayOptions.Default;
        _sweep=SweepLoop();
    }
    private DateTimeOffset Now => _time.GetUtcNow();
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(Route+"/{channel}/{viewer}/{file}", async (HttpContext c,string channel,string viewer,string file) =>
        {
            try
            {
                var result=await GetAsync(channel,viewer,file,c.RequestAborted);
                c.Response.Headers.CacheControl="no-store";
                c.Response.Headers["X-Y2Kable-Delay-Seconds"]=result.Delay.ToString(CultureInfo.InvariantCulture);
                return Results.Bytes(result.Data,result.Mime,enableRangeProcessing:result.Range);
            }
            catch(OperationCanceledException) { return Results.StatusCode(c.RequestAborted.IsCancellationRequested?499:504); }
            catch(ArgumentException) { return Results.BadRequest(); }
            catch(KeyNotFoundException) { return Results.StatusCode(410); }
            catch(Exception ex) when(ex is IOException or HttpRequestException or InvalidOperationException)
            { RequestFailed?.Invoke(ex); return Results.Text("Video is temporarily unavailable.",statusCode:503); }
        });
        app.MapDelete(Route+"/{channel}/{viewer}",(string channel,string viewer) =>
        {
            if(!ValidId(channel)||!ValidId(viewer))return Results.BadRequest();
            Leave(channel,viewer);return Results.NoContent();
        });
    }
    private static bool ValidId(string value) => Guid.TryParse(value,out _);
    public async Task<Payload> GetAsync(string id,string viewer,string file,CancellationToken requestToken=default)
    {
        if(!ValidId(id)||!ValidId(viewer))throw new ArgumentException("Invalid viewer or channel.");
        id=Guid.Parse(id).ToString();viewer=Guid.Parse(viewer).ToString("N");
        var channel=RegisterViewer(id,viewer,file);
        // Work belongs to the channel, not to the HTTP connection. A cancelled viewer cannot
        // cancel another viewer's cold start or cache fill. The channel operation has its own timeout.
        var work=GetSharedAsync(id,channel,file);
        var payload=await work.WaitAsync(requestToken);
        TouchViewer(channel,viewer);
        if(payload.Mime=="application/vnd.apple.mpegurl")
            return payload with {Data=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(payload.Data).Replace("{viewer}",viewer,StringComparison.Ordinal))};
        return payload;
    }
    // Keep all shared-state lock lifetimes in synchronous methods. No monitor ownership
    // is carried in an async state machine or across an I/O continuation.
    private Channel RegisterViewer(string id,string viewer,string file)
    {
        Channel channel;
        lock(_sync)
        {
            if(!_channels.TryGetValue(id,out channel!))
            {
                if(file!="master.m3u8" || _channels.Count>=512)throw new KeyNotFoundException();
                _channels[id]=channel=new(id);
            }
            ExpireViewers(channel);
            if(channel.Closed.ContainsKey(viewer) || (file!="master.m3u8" && !channel.Viewers.ContainsKey(viewer)))throw new KeyNotFoundException();
            channel.Viewers[viewer]=Now; channel.EmptySince=null;
        }
        return channel;
    }
    private void TouchViewer(Channel channel,string viewer)
    {
        lock(_sync)
        {
            if(!channel.Viewers.ContainsKey(viewer))throw new KeyNotFoundException();
            channel.Viewers[viewer]=Now;
        }
    }
    private void RequireViewers(Channel channel)
    {
        lock(_sync) { if(channel.Viewers.Count==0)throw new KeyNotFoundException(); }
    }
    private void ReserveBytes(int size)
    {
        lock(_sync)
        {
            if(_bytes+size>_options.TotalCacheBytes)throw new IOException("Stream cache is full.");
            _bytes+=size;
        }
    }
    private Channel[] Channels(bool expire=false)
    {
        lock(_sync)
        {
            var channels=_channels.Values.ToArray();
            if(expire)foreach(var channel in channels)ExpireViewers(channel);
            return channels;
        }
    }
    private bool SweepChannel(Channel channel)
    {
        lock(_sync)
        {
            var empty=channel.Viewers.Count==0&&channel.EmptySince is {} since&&Now-since>=_options.IdleGrace;
            PruneCache(channel,empty);
            if(empty){channel.Master=null;channel.Playlists.Clear();return channel.ReleasePending;}
            return false;
        }
    }
    private async Task<Payload> GetSharedAsync(string id,Channel channel,string file)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));var token=timeout.Token;
        await channel.Gate.WaitAsync(token);
        try
        {
            RequireViewers(channel);
            PruneCache(channel);
            if(file.StartsWith("r-",StringComparison.Ordinal))
            {
                if(!channel.Cache.TryGetValue(file,out var resource))throw new KeyNotFoundException();
                channel.Cache[file]=resource with {Expires=Now+_options.CacheLifetime};
                return new(resource.Data,resource.Mime,channel.Delay,true);
            }
            TunarrStreamSource.ValidateFile(file);
            if(!file.EndsWith(".m3u8",StringComparison.Ordinal))throw new KeyNotFoundException();
            channel.ReleasePending=true;
            channel.Master??=await _source.OpenAsync(id,token);
            if(file=="master.m3u8")
            {
                var master=RewriteReferences(channel.Master,reference=>
                {
                    var name=TunarrStreamSource.ReferenceFile(reference,id);
                    if(!name.EndsWith(".m3u8",StringComparison.Ordinal))throw new IOException("Unsupported master resource.");
                    return $"{Route}/{id}/{{viewer}}/{name}";
                });
                return Text(master,channel.Delay);
            }
            // Coalesce viewer polls; this is a short response cache, not a producer keepalive.
            if(channel.Playlists.TryGetValue(file,out var recent) && Now-recent.At<TimeSpan.FromSeconds(1))return Text(recent.Text,channel.Delay);
            var full=await _source.ReadPlaylistAsync(id,file,token);
            // A cold playlist often has only two short segments. Give the first
            // response a small, bounded opportunity to include a third so VLC
            // can reach its next playlist reload without running dry.
            if(channel.Playlists.Count==0)
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                while(full.Split('\n').Count(line=>line.StartsWith("#EXTINF:",StringComparison.Ordinal))<3 &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(started)<TimeSpan.FromSeconds(3))
                {
                    await Task.Delay(250,token);
                    RequireViewers(channel);
                    full=await _source.ReadPlaylistAsync(id,file,token);
                }
            }
            if(full.Contains("#EXT-X-KEY:",StringComparison.Ordinal)||full.Contains("#EXT-X-MAP:",StringComparison.Ordinal))
                throw new IOException("This prototype requires Tunarr's MPEG-TS HLS output.");
            var epochLine=full.Split('\n').FirstOrDefault(l=>l.StartsWith("#EXT-X-PROGRAM-DATE-TIME:"));
            if(epochLine is null || !DateTimeOffset.TryParse(epochLine[25..],CultureInfo.InvariantCulture,out var epoch))
                throw new IOException("The stream has no playback clock.");
            if(channel.Epoch!=epoch)
            {
                channel.Delay=LivePlaybackClock.Resolve(_source.ClockPath(id),epoch,Now,TimeSpan.FromSeconds(30)).TotalSeconds;
                channel.Epoch=epoch;
            }
            var window=LivePlaylist.Rewrite(full,new Uri($"http://127.0.0.1/stream/channels/{id}/hls/{file}"),Now-TimeSpan.FromSeconds(channel.Delay));
            var generation=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(epoch.ToString("O"))))[..16];
            var names=window.Split('\n',StringSplitOptions.RemoveEmptyEntries).Where(l=>!l.StartsWith('#'))
                .Select(l=>TunarrStreamSource.ReferenceFile(l,id)).Distinct().ToArray();
            // Secure every advertised segment before publishing its playlist. Another consumer's
            // Tunarr cleanup cannot delete bytes already held here. Cache is bounded, never encoded.
            var protectedKeys=names.Select(name=>$"r-{generation}-{name}").ToHashSet(StringComparer.Ordinal);
            foreach(var name in names)
            {
                var key=$"r-{generation}-{name}";
                if(channel.Cache.TryGetValue(key,out var existing))
                { channel.Cache[key]=existing with {Expires=Now+_options.CacheLifetime};continue; }
                var data=await _source.ReadSegmentAsync(id,name,token);
                MakeCacheRoom(channel,protectedKeys,data.Length);
                if(channel.Bytes+data.Length>_options.ChannelCacheBytes)throw new IOException("Channel cache is full.");
                ReserveBytes(data.Length);
                channel.Bytes+=data.Length;
                channel.Cache[key]=new(data,Mime(name),Now+_options.CacheLifetime);
            }
            window=RewriteReferences(window,reference=>$"{Route}/{id}/{{viewer}}/r-{generation}-{TunarrStreamSource.ReferenceFile(reference,id)}");
            channel.Playlists[file]=(Now,window);
            return Text(window,channel.Delay);
        }
        catch(Exception ex) when(ex is IOException or HttpRequestException)
        {
            channel.Master=null;channel.Playlists.Clear();throw;
        }
        finally {channel.Gate.Release();}
    }
    private static Payload Text(string text,double delay)=>new(Encoding.UTF8.GetBytes(text),"application/vnd.apple.mpegurl",delay);
    private static string Mime(string name)=>Path.GetExtension(name) switch {".vtt"=>"text/vtt",".aac"=>"audio/aac",_=>"video/mp2t"};
    private static string RewriteReferences(string text,Func<string,string> rewrite)=>string.Join('\n',text.Split('\n').Select(raw=>
    {
        var line=raw.Trim();
        if(line.Length==0)return line;
        return !line.StartsWith('#')?rewrite(line):Regex.Replace(line,"URI=\"([^\"]+)\"",m=>"URI=\""+rewrite(m.Groups[1].Value)+"\"");
    }));
    public void Leave(string id,string viewer)
    {
        id=Guid.Parse(id).ToString();viewer=Guid.Parse(viewer).ToString("N");
        lock(_sync)
        {
            if(!_channels.TryGetValue(id,out var channel))
            {
                if(_channels.Count>=512)return;
                _channels[id]=channel=new(id);
            }
            channel.Viewers.Remove(viewer);channel.Closed[viewer]=Now;
            if(channel.Viewers.Count==0)channel.EmptySince??=Now;
        }
    }
    private void ExpireViewers(Channel channel)
    {
        foreach(var id in channel.Viewers.Where(p=>Now-p.Value>=_options.ViewerTimeout).Select(p=>p.Key).ToArray())
        {channel.Viewers.Remove(id);channel.Closed[id]=Now;}
        foreach(var id in channel.Closed.Where(p=>Now-p.Value>TimeSpan.FromMinutes(2)).Select(p=>p.Key).ToArray())channel.Closed.Remove(id);
        if(channel.Viewers.Count==0)channel.EmptySince??=Now;
    }
    private void MakeCacheRoom(Channel channel,HashSet<string> protectedKeys,int required)
    {
        // The time-based retention is a maximum, not a requirement to keep
        // stale windows until they fill the cache and stall a healthy channel.
        // Never evict a segment in the playlist we are about to publish.
        lock(_sync){
            foreach(var item in channel.Cache.Where(p=>!protectedKeys.Contains(p.Key)).OrderBy(p=>p.Value.Expires).ToArray()){
                if(channel.Bytes+required<=_options.ChannelCacheBytes&&_bytes+required<=_options.TotalCacheBytes)break;
                channel.Cache.Remove(item.Key);channel.Bytes-=item.Value.Data.LongLength;_bytes-=item.Value.Data.LongLength;
            }
        }
    }
    private void PruneCache(Channel channel,bool all=false)
    {
        foreach(var id in channel.Cache.Where(p=>all||p.Value.Expires<=Now).Select(p=>p.Key).ToArray())
        {
            var size=channel.Cache[id].Data.LongLength;channel.Cache.Remove(id);channel.Bytes-=size;
            lock(_sync)_bytes-=size;
        }
    }
    public async Task SweepAsync()
    {
        var channels=Channels(expire:true);
        foreach(var c in channels)
        {
            if(!await c.Gate.WaitAsync(0))continue;
            try
            {
                if(SweepChannel(c))
                {
                    // Serialize the departure with this channel's next join. It
                    // releases only this gateway connection, never other viewers.
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    try{await _source.ReleaseAsync(c.Id,timeout.Token);}
                    catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException)
                    {if(!_stop.IsCancellationRequested)RequestFailed?.Invoke(ex);}
                    finally{c.ReleasePending=false;}
                }
            }
            finally{c.Gate.Release();}
        }
    }
    private async Task SweepLoop()
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(5));
        try{while(await timer.WaitForNextTickAsync(_stop.Token))await SweepAsync();}
        catch(OperationCanceledException) when(_stop.IsCancellationRequested){}
    }
    public (int Viewers,long CachedBytes) Snapshot()
    {lock(_sync)return(_channels.Values.Sum(c=>c.Viewers.Count),_bytes);}
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();await _sweep;
        var channels=Channels();
        foreach(var c in channels){await c.Gate.WaitAsync();try{PruneCache(c,true);}finally{c.Gate.Release();}}
        _source.Dispose();_stop.Dispose();
    }
}
