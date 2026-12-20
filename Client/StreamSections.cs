using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
namespace Y2Kable;

// Each producer file becomes one finite HLS presentation. Encoded segments are
// retained locally through the existing authenticated upstream routes.
internal sealed class StreamSections : IAsyncDisposable
{
    internal sealed record Part(long End,string ProgramId,long ScheduledStart,long MediaStart,string Url);
    private sealed record Segment(long Sequence,long Start,double Seconds,long SourceStart,long End,string Id,string Url);
    private readonly SortedDictionary<long,Segment> segments=[];
    private readonly object gate=new();
    // Keep bytes already consumed by this viewer. A retained URL alone is not
    // a rewind buffer: upstream cleanup may have removed its file meanwhile.
    private RetainedSegmentStore cache=new();
    private readonly Dictionary<long,Task<byte[]>> downloads=[];
    private readonly HashSet<long> advertised=[];
    private const int SegmentLimit=64*1024*1024;
    private readonly SemaphoreSlim openGate=new(1);
    private CancellationTokenSource? opening;private long generation;
    private readonly HttpClient http=new(){Timeout=Timeout.InfiniteTimeSpan};
    private readonly TimeSpan startupTimeout,refreshTimeout;
    public event Action<string>? Trace;
    public bool NeedsReconnect {get;private set;}
    public bool HasNext {get{lock(gate)return Current is {} p&&segments.Values.Any(s=>s.End>p.End);}}
    public StreamSections(TimeSpan? startupTimeout=null,TimeSpan? refreshTimeout=null)
    {this.startupTimeout=startupTimeout??TimeSpan.FromSeconds(45);this.refreshTimeout=refreshTimeout??TimeSpan.FromSeconds(12);}
    private WebApplication? app;private string? source;private string session="";private string agent="";
    public long? FirstMediaStart {get;private set;}
    private long? initialSequence;private double? startOffset;private bool sourceEnded;
    private CancellationTokenSource? stop;private Task? poll;
    public Part? Current {get;private set;}
    public async Task<string> Open(string url,string userAgent,CancellationToken token=default)
    {
        var revision=Interlocked.Read(ref generation);
        await openGate.WaitAsync(token);
        try{
        if(revision!=Interlocked.Read(ref generation))throw new OperationCanceledException();
        opening=CancellationTokenSource.CreateLinkedTokenSource(token);token=opening.Token;
        await Reset();source=url;agent=userAgent;session=Guid.NewGuid().ToString("N");
        if(app is null){var builder=WebApplication.CreateSlimBuilder();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Logging.ClearProviders();app=builder.Build();
            app.MapGet("/{key}/{end:long}/{first:long}.m3u8",(HttpContext context,string key,long end,long first)=>{lock(gate){context.Response.Headers.CacheControl="no-store";if(key!=session||NeedsReconnect)return Results.StatusCode(410);return Results.Text(Playlist(end,first),"application/vnd.apple.mpegurl");}});
            app.MapGet("/{key}/segment/{sequence:long}.ts",ReadSegment);
            await app.StartAsync(token);
        }
        await Refresh(token,startupTimeout);
        lock(gate){if(segments.Count==0)return url;
            // A playlist window contains retained history and producer lookahead.
            // Start at its requested live position, never blindly at oldest media.
            var available=segments.Values.ToArray();
            var last=available[^1];
            Segment first;
            if(startOffset is {} offset) {
                var total=available.Sum(s=>s.Seconds)*1000;
                var target=Math.Clamp(offset>=0?offset*1000:total+offset*1000,0,Math.Max(0,total-1));
                first=available[0];double elapsed=0;
                foreach(var candidate in available){if(elapsed>target)break;first=candidate;elapsed+=candidate.Seconds*1000;}
            } else {
                // Tunarr Direct has no EXT-X-START. Use broadcast time, bounded
                // by three ready segments so a cold stream has a safe buffer.
                var ready=available.TakeLast(3).Sum(s=>s.Seconds)*1000;
                var scheduled=Math.Min(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),last.SourceStart+last.Seconds*1000-ready);
                first=available.LastOrDefault(s=>s.SourceStart<=scheduled)??available[0];
            }
            // Producer dates may go backward when the next file is encoded
            // ahead of broadcast. Only sequence numbers determine retained order.
            initialSequence=first.Sequence;
            foreach(var key in segments.Keys.Where(k=>k<first.Sequence).ToArray())segments.Remove(key);
            Current=MakePart(first);FirstMediaStart=Current.MediaStart;}
        Trace?.Invoke($"opened part={Current.End} program={Current.ProgramId} sequence={initialSequence}");
        stop=new();poll=Poll(stop.Token);return Current.Url;
        }finally{opening?.Dispose();opening=null;openGate.Release();}
    }
    private Part MakePart(Segment s)=>new(s.End,s.Id,s.SourceStart,s.Start,$"{app!.Urls.Single()}/{session}/{s.End}/{s.Sequence}.m3u8");
    public async Task<Part?> Next(CancellationToken token=default)
    {
        var previous=Current?.End;var key=session;
        for(int i=0;i<50;i++){
            lock(gate){if(key!=session||Current is null||NeedsReconnect)return null;var next=segments.Values.FirstOrDefault(s=>s.End>previous);if(next is not null){Current=MakePart(next);Trace?.Invoke($"next part={Current.End} program={Current.ProgramId} sequence={next.Sequence}");return Current;}}
            await Task.Delay(200,token);
        }return null;
    }
    public DateTimeOffset? Time(long position){lock(gate)return Current is {} p?DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(p.End-1,p.ScheduledStart+Math.Max(0,position))):null;}
    private async Task Poll(CancellationToken token)
    {
        var failures=0;var lastReport=DateTime.MinValue;
        while(!token.IsCancellationRequested){
            try{await Task.Delay(1000,token);await Refresh(token,refreshTimeout);await BufferAdvertised(token);if(failures>0)Trace?.Invoke($"poll recovered failures={failures}");failures=0;if(NeedsReconnect)return;}
            catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
            catch(Exception ex) when(ex is HttpRequestException or IOException or InvalidOperationException or TimeoutException or OperationCanceledException){
                failures++;if(DateTime.UtcNow-lastReport>TimeSpan.FromSeconds(30)){Trace?.Invoke($"poll retry error={ex.GetType().Name} status={(ex as HttpRequestException)?.StatusCode} failures={failures}");lastReport=DateTime.UtcNow;}
            }
        }
    }
    private async Task Refresh(CancellationToken token,TimeSpan deadline)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(deadline);
        try{await RefreshCore(timeout.Token,0);}
        catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new TimeoutException("The channel took too long to respond.");}
    }
    private async Task RefreshCore(CancellationToken token,int depth)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,source);if(agent.Length>0)request.Headers.UserAgent.ParseAdd(agent);
        using var response=await http.SendAsync(request,token);response.EnsureSuccessStatusCode();var text=await response.Content.ReadAsStringAsync(token);
        if(!text.Contains("#EXTINF:")&&text.Contains("#EXT-X-STREAM-INF:")){
            var variant=text.Split('\n',StringSplitOptions.TrimEntries).FirstOrDefault(l=>l.Length>0&&!l.StartsWith('#'));
            if(variant is not null){if(depth>=3)throw new InvalidOperationException("Too many nested channel playlists.");source=new Uri(new Uri(source!),variant).AbsoluteUri;await RefreshCore(token,depth+1);return;}
        }
        long? time=null;double duration=0;string? tag=null;long sequence=0;
        var incoming=new List<Segment>();
        lock(gate){foreach(var raw in text.Split('\n')){var line=raw.Trim();
            if(line.StartsWith("#EXT-X-START:")){
                var option=line[13..].Split(',').FirstOrDefault(p=>p.StartsWith("TIME-OFFSET="));
                if(option is not null&&double.TryParse(option[12..],CultureInfo.InvariantCulture,out var offset)&&double.IsFinite(offset))startOffset=offset;
            }
            else if(line.StartsWith("#EXT-X-MEDIA-SEQUENCE:"))long.TryParse(line[22..],out sequence);
            else if(line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:")&&DateTimeOffset.TryParse(line[25..],out var at))time=at.ToUnixTimeMilliseconds();
            else if(line.StartsWith("#EXTINF:"))double.TryParse(line[8..].Split(',')[0],CultureInfo.InvariantCulture,out duration);
            else if(line.StartsWith("#Y2KABLE-PRESENTATION:"))tag=line[22..];
            else if(line.Length>0&&!line.StartsWith('#')){
                var fields=tag?.Split(',');if(duration>0&&double.IsFinite(duration)&&time is {} start&&fields?.Length>=3&&long.TryParse(fields[0],out var from)&&long.TryParse(fields[1],out var end))
                    incoming.Add(new(sequence,start,duration,from,end,fields[2],new Uri(new Uri(source!),line).AbsoluteUri));
                time=null;tag=null;sequence++;
            }
        }
        // A restarted producer can reuse sequence numbers. Never splice those
        // bytes into the old presentation; ask the player to open a new session.
        if(incoming.Any(s=>segments.TryGetValue(s.Sequence,out var old)&&(s.End!=old.End||s.Id!=old.Id||Math.Abs(s.SourceStart-old.SourceStart)>50))||
            (incoming.Count>0&&segments.Count>0&&incoming[^1].Sequence<segments.First().Key&&incoming[^1].End>segments.Last().Value.End)){
            NeedsReconnect=true;Trace?.Invoke("producer restarted; reconnect required");return;
        }
        advertised.Clear();foreach(var s in incoming)advertised.Add(s.Sequence);
        foreach(var s in incoming)if(initialSequence is null||s.Sequence>=initialSequence)segments[s.Sequence]=s;
        sourceEnded=text.Contains("#EXT-X-ENDLIST");
        // Never renumber a presentation currently being consumed by VLC.
        while(segments.Count>4096&&Current is {} current&&segments.First().Value.End<current.End)segments.Remove(segments.First().Key);
        }
    }
    private async Task<IResult> ReadSegment(HttpContext context,string key,long sequence)
    {
        try{
            var bytes=await RetainSegment(key,sequence,context.RequestAborted);
            if(bytes is null)return Results.StatusCode(410);
            context.Response.Headers.CacheControl="no-store";
            return Results.Bytes(bytes,"video/mp2t",enableRangeProcessing:true);
        }catch(OperationCanceledException){return Results.StatusCode(504);}
        catch(Exception ex) when(ex is HttpRequestException or IOException){Trace?.Invoke($"segment failed sequence={sequence} error={ex.GetType().Name}");return Results.StatusCode(502);}
    }
    private async Task BufferAdvertised(CancellationToken token)
    {
        long[] pending;string key;
        lock(gate){key=session;pending=advertised.Where(n=>segments.ContainsKey(n)&&!cache.Contains(n)).Order().ToArray();}
        // Capture the moving server window while paused too. Metadata polling
        // alone does not retain Normal-mode media after the server cache expires.
        foreach(var sequence in pending){token.ThrowIfCancellationRequested();await RetainSegment(key,sequence,token);}
    }
    private async Task<byte[]?> RetainSegment(string key,long sequence,CancellationToken token)
    {
        Task<byte[]> pending;RetainedSegmentStore retained;
        lock(gate){if(key!=session||NeedsReconnect)return null;retained=cache;}
        if(await retained.Read(sequence,token) is {} saved)return saved;
        lock(gate){
            if(key!=session||NeedsReconnect||!segments.TryGetValue(sequence,out var segment))return null;
            if(!downloads.TryGetValue(sequence,out pending!))downloads[sequence]=pending=FetchSegment(segment.Url,agent,stop?.Token??CancellationToken.None);
        }
        try{
            var bytes=await pending.WaitAsync(token);
            lock(gate){if(key!=session)return null;}
            await retained.Store(sequence,bytes,token);
            lock(gate){if(key!=session)return null;}
            return bytes;
        }finally{lock(gate){if(key==session&&pending.IsCompleted)downloads.Remove(sequence);}}
    }
    private async Task<byte[]> FetchSegment(string url,string userAgent,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(refreshTimeout);
        for(var attempt=0;;attempt++){
            try{
                using var request=new HttpRequestMessage(HttpMethod.Get,url);if(userAgent.Length>0)request.Headers.UserAgent.ParseAdd(userAgent);
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>SegmentLimit)throw new IOException("Video segment is too large.");
                await using var input=await response.Content.ReadAsStreamAsync(deadline.Token);using var output=new MemoryStream();var buffer=new byte[65536];
                int count;while((count=await input.ReadAsync(buffer,deadline.Token))>0){if(output.Length+count>SegmentLimit)throw new IOException("Video segment is too large.");output.Write(buffer,0,count);}
                if(output.Length==0)throw new IOException("Empty video segment.");return output.ToArray();
            }catch(HttpRequestException ex) when(attempt<2&&!deadline.IsCancellationRequested&&ex.StatusCode is not (System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)){
                await Task.Delay(250*(attempt+1),deadline.Token);
            }
        }
    }
    private string Playlist(long end,long first)
    {
        var entries=segments.Values.Where(s=>s.End==end&&s.Sequence>=first).ToArray();
        if(entries.Length==0)return "#EXTM3U\n#EXT-X-ENDLIST\n";
        var text=new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-PLAYLIST-TYPE:EVENT\n#EXT-X-START:TIME-OFFSET=0,PRECISE=YES\n#EXT-X-MEDIA-SEQUENCE:0\n");
        text.AppendLine("#EXT-X-TARGETDURATION:"+(int)Math.Ceiling(entries.Max(s=>s.Seconds)));
        foreach(var s in entries){text.AppendLine("#EXTINF:"+s.Seconds.ToString("0.000000",CultureInfo.InvariantCulture)+",");text.AppendLine($"{app!.Urls.Single()}/{session}/segment/{s.Sequence}.ts");}
        if(sourceEnded||segments.Values.Any(s=>s.End>end))text.AppendLine("#EXT-X-ENDLIST");return text.ToString();
    }
    public bool Completed(long position){lock(gate){
        if(Current is not {} current)return false;
        var entries=segments.Values.Where(s=>s.End==current.End&&s.SourceStart>=current.ScheduledStart).ToArray();
        var complete=sourceEnded||segments.Values.Any(s=>s.End>current.End);
        return complete&&entries.Length>0&&position>=entries.Sum(s=>s.Seconds)*1000-1500;
    }}
    public void Cancel(){Interlocked.Increment(ref generation);opening?.Cancel();stop?.Cancel();lock(gate){Current=null;session="";}}
    public Part? Seek(long target,out long position){lock(gate){
        position=0;var item=segments.Values.LastOrDefault(s=>s.SourceStart<=target&&s.End>target);if(item is null)return null;
        // Open at the target segment, not at the beginning of an old file.
        // VLC probes early segments before applying start-time on EVENT HLS.
        if(!cache.Contains(item.Sequence)&&!advertised.Contains(item.Sequence))return null;
        Current=MakePart(item);position=Math.Max(0,target-item.SourceStart);return Current;
    }}
    public async Task Reset(){if(stop is not null){stop.Cancel();if(poll is not null)await poll;stop.Dispose();stop=null;poll=null;}RetainedSegmentStore old;lock(gate){old=cache;cache=new();segments.Clear();downloads.Clear();advertised.Clear();initialSequence=null;startOffset=null;sourceEnded=false;NeedsReconnect=false;Current=null;FirstMediaStart=null;source=null;session="";}await old.DisposeAsync();}
    public async ValueTask DisposeAsync(){await Reset();await cache.DisposeAsync();if(app is not null)await app.DisposeAsync();http.Dispose();}
}
