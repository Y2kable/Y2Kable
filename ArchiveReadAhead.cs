using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace Y2Kable;

// One scheduled file, one selected route and one sequential producer. VLC still
// sees an ordinary seekable HTTP file. Its socket can stop draining on pause
// without freezing the producer or pinning a Host request indefinitely.
internal sealed class ArchiveReadAhead : IDisposable
{
    const int Block = 64 * 1024;
    const long MiB = 1024 * 1024;
    private readonly string source;
    private readonly long capacity;
    private static readonly HttpClient Http = new(new SocketsHttpHandler {
        UseCookies=false, ConnectTimeout=TimeSpan.FromSeconds(12),
        PooledConnectionLifetime=TimeSpan.FromMinutes(5), MaxResponseDrainSize=0
    }) {Timeout=Timeout.InfiniteTimeSpan};
    private readonly object gate = new();
    private readonly CancellationTokenSource closed = new();
    private readonly CancellationToken lifetime;
    private CancellationTokenSource? download, reader;
    private TaskCompletionSource changed = Signal();
    private FileStream? spool;
    private readonly List<Extent> spans = [];
    private readonly record struct Extent(long Start, long Offset, long Size)
    {
        public long End => Start + Size;
    }
    private long writeHead, frontier, demand, requiredThrough, length;
    private string? contentType, validator;
    private volatile bool paused;
    private bool bypass, producerWaiting;
    public readonly string Key = Guid.NewGuid().ToString("N");
    internal long Fetched {get;private set;}
    internal long Served {get;private set;}
    internal int Requests {get;private set;}
    public ArchiveReadAhead(string url,long bytes = 1024*MiB)
    {
        source=url;
        capacity=bytes;
        lifetime=closed.Token;
    }
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    void Pulse(){var old=changed;changed=Signal();old.TrySetResult();}
    public void SetPaused(bool value)
    {
        if(paused==value)return;
        paused=value;
        _=Task.Run(()=>{lock(gate)Pulse();});
    }
    public void Dispose()
    {
        if(lifetime.IsCancellationRequested)return;
        closed.Cancel();
        lock(gate){Pulse();spool?.Dispose();spool=null;spans.Clear();}
        closed.Dispose();
    }

    // Coalesce adjacent writes. Split overlaps at physical wrap, retaining
    // the untouched suffix. Never index a partial or failed disk write.
    void Append(long start,ReadOnlySpan<byte> data)
    {
        if(spool==null)
        {
            var temp=Path.GetTempPath();
            if(new DriveInfo(Path.GetPathRoot(temp)!).AvailableFreeSpace<capacity+1024*MiB)
                throw new IOException("Insufficient temporary space.");
            spool=new(Path.Combine(temp,"Y2Kable-view-"+Key+".tmp"),FileMode.CreateNew,
                FileAccess.ReadWrite,FileShare.Read,1,FileOptions.RandomAccess|FileOptions.DeleteOnClose);
        }
        if(writeHead+data.Length>capacity)writeHead=0;
        var end=writeHead+data.Length;
        for(int i=spans.Count-1;i>=0;i--){
            var s=spans[i];
            if(s.Offset>=end||s.Offset+s.Size<=writeHead)continue;
            spans.RemoveAt(i);
            if(s.Offset<writeHead)spans.Insert(i,s with{Size=writeHead-s.Offset});
            if(s.Offset+s.Size>end)spans.Insert(i,new(s.Start+end-s.Offset,end,s.Offset+s.Size-end));
        }
        RandomAccess.Write(spool.SafeFileHandle,data,writeHead);
        if(spans.Count>0 && spans[^1] is var last && last.End==start && last.Offset+last.Size==writeHead)
            spans[^1]=last with{Size=last.Size+data.Length};
        else spans.Add(new(start,writeHead,data.Length));
        if(spans.Count>4096)spans.RemoveAt(0);
        writeHead=end;
        Fetched+=data.Length;
    }
    async Task<int> Read(long at,Memory<byte> buffer,CancellationToken token)
    {
        while(true)
        {
            token.ThrowIfCancellationRequested();
            Task wait;
            lock(gate)
            {
                token.ThrowIfCancellationRequested();
                demand=at;
                if(length>0 && at>=length)return 0;
                foreach(var s in spans)
                    if(at>=s.Start && at<s.End){
                        int count=(int)Math.Min(s.End-at,buffer.Length);
                        var n=RandomAccess.Read(spool!.SafeFileHandle,buffer.Span[..count],s.Offset+at-s.Start);
                        if(n==0)throw new IOException("Short spool read.");
                        Served+=n;
                        demand=at+n;
                        if(producerWaiting && frontier-demand<LookAhead)Pulse();
                        return n;
                    }
                // A failed speculative read must never invalidate previously received bytes.
                if(bypass)throw new IOException("Use the original route.");
                // An older response can still drain cached bytes during a seek.
                // Its read cursor must never throttle an outstanding cache miss.
                requiredThrough=at;
                if(download==null || at<frontier || at-frontier>Block*2)
                {
                    // An index probe or a seek outside retained bytes replaces
                    // the old read, never the cache. Don't fetch past a cached span.
                    download?.Cancel();
                    frontier=at;producerWaiting=false;
                    var stop=spans.Where(s=>s.Start>at).Select(s=>s.Start).DefaultIfEmpty(long.MaxValue).Min();
                    var job=download=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                    _=Task.Run(()=>Fill(at,stop,job));
                }
                else Pulse();
                wait=changed.Task;
            }
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
    }
    long LookAhead=>Math.Min(capacity/2,paused?512*MiB:4*MiB);
    async ValueTask WaitForSpace(long at,CancellationToken token)
    {
        while(true){
            Task wait;
            lock(gate){
                token.ThrowIfCancellationRequested();
                producerWaiting=at>requiredThrough && at-demand>=LookAhead;
                if(!producerWaiting)return;
                wait=changed.Task;
            }
            await wait.WaitAsync(token);
        }
    }
    async Task Fill(long at,long stop,CancellationTokenSource job)
    {
        var token=job.Token;
        var buffer=new byte[Block];
        try
        {
            for(int attempt=0;;attempt++)
            {
                try
                {
                    await WaitForSpace(at,token);
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                    using var req=new HttpRequestMessage(HttpMethod.Get,source);
                    req.Headers.Range=new RangeHeaderValue(at,stop==long.MaxValue?null:stop-1);
                    req.Headers.UserAgent.ParseAdd("VLC/3.0.23 LibVLC/3.0.23");
                    deadline.CancelAfter(TimeSpan.FromSeconds(25));
                    lock(gate)Requests++;
                    using var reply=await Http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
                    var info=reply.Content.Headers;
                    if(reply.StatusCode!=HttpStatusCode.PartialContent ||
                        info.ContentRange is not {Unit:"bytes",From:long first,To:long last,Length:long total} ||
                        first!=at || last<first || last>=total || info.ContentEncoding.Count!=0 ||
                        (info.ContentLength is long size && size!=last-first+1))throw new InvalidDataException();
                    lock(gate){
                        token.ThrowIfCancellationRequested();
                        var tag=reply.Headers.ETag?.ToString()??info.LastModified?.ToString("R");
                        if(length>0 && (total!=length || validator!=null && tag!=null && tag!=validator)){
                            spans.Clear();
                            throw new InvalidDataException("The upstream file changed.");
                        }
                        length=total;validator??=tag;contentType=info.ContentType?.MediaType;
                    }
                    stop=Math.Min(stop,total);
                    var responseEnd=Math.Min(stop,last+1);
                    using var input=await reply.Content.ReadAsStreamAsync(deadline.Token);
                    while(at<responseEnd){
                        deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                        await WaitForSpace(at,token);
                        deadline.CancelAfter(TimeSpan.FromSeconds(20));
                        var n=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,responseEnd-at)),deadline.Token);
                        if(n==0)throw new EndOfStreamException();
                        lock(gate){
                            token.ThrowIfCancellationRequested();
                            Append(at,buffer.AsSpan(0,n));
                            frontier=at+=n;
                            Pulse();
                        }
                    }
                    if(at>=stop)break;
                    // Respect hosts that reply with a smaller range. Avoid
                    // speculative chains on servers that only return tiny slices.
                    if(last-first+1<Block)break;
                    attempt=-1;
                }
                catch(Exception e) when (attempt==0 && !token.IsCancellationRequested && at<stop &&
                    (e is HttpRequestException or OperationCanceledException or IOException)){
                    await Task.Delay(180,token);
                }
            }
        }
        catch(Exception e){
            lock(gate)if(!token.IsCancellationRequested){
                bypass=true;
                System.Diagnostics.Trace.WriteLine("Archive read-ahead suspended: "+e.GetType().Name);
            }
        }
        finally{
            lock(gate){
                if(download==job){download=null;producerWaiting=false;Pulse();}
                job.Dispose();
            }
        }
    }

    public async Task Serve(HttpContext c)
    {
        using var request=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted,lifetime);
        var token=request.Token;
        long at=0,stop=long.MaxValue;
        var partial=c.Request.Headers.ContainsKey("Range");
        if(partial){
            if(!RangeHeaderValue.TryParse(c.Request.Headers.Range.ToString(),out var range) ||
                range.Unit!="bytes" || range.Ranges.Count!=1 || range.Ranges.First().From is not long from)
            {c.Response.Redirect(source);return;}
            at=from;
            if(range.Ranges.First().To is long to && to<long.MaxValue)stop=to+1;
        }
        // A single avformat input replaces its previous HTTP range when
        // seeking. TCP disconnect can lag the replacement by many reads.
        // The outgoing reader must never restart the producer at its old offset.
        if(!HttpMethods.IsHead(c.Request.Method)){
            lock(gate){
                if(reader!=null)_=reader.CancelAsync();
                reader=request;
            }
        }
        try{
            var buffer=new byte[Block];
            int n=await Read(at,buffer.AsMemory(0,(int)Math.Min(Block,stop-at)),token);
            long size;
            lock(gate){size=length;c.Response.ContentType=contentType??"application/octet-stream";}
            if(at>=size){c.Response.StatusCode=416;c.Response.Headers.ContentRange="bytes */"+size;return;}
            stop=Math.Min(stop,size);
            c.Response.Headers.CacheControl="no-store";
            c.Response.Headers.AcceptRanges="bytes";
            c.Response.ContentLength=stop-at;
            if(partial){c.Response.StatusCode=206;c.Response.Headers.ContentRange=$"bytes {at}-{stop-1}/{size}";}
            if(HttpMethods.IsHead(c.Request.Method))return;
            while(n>0){
                await c.Response.Body.WriteAsync(buffer.AsMemory(0,n),token);
                at+=n;
                if(at==stop)return;
                n=await Read(at,buffer.AsMemory(0,(int)Math.Min(Block,stop-at)),token);
            }
        }
        catch(Exception){
            if(token.IsCancellationRequested||c.Response.HasStarted)c.Abort();
            else {c.Response.Clear();c.Response.Redirect(source);}
        }
        finally{lock(gate)if(reader==request)reader=null;}
    }
}
