using System.Globalization;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Y2Kable;

// Small player adapter: the household server owns playlists, retained segments and viewers.
public sealed class DelayedHlsServer(string householdServerUrl, TimeSpan delay) : IAsyncDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy=false }) { Timeout=TimeSpan.FromSeconds(35) };
    private readonly List<Task> _departures = new();
    private readonly object _tuneLock = new();
    private CancellationTokenSource _tune = new();
    private WebApplication? _app;
    private string? _localBaseUrl;
    private string _session="";
    private string _channel="";
    private string _mediaFile="stream.m3u8";
    private DateTimeOffset? _playbackOrigin;
    public DateTimeOffset? PlaybackOrigin {get{lock(_tuneLock)return _playbackOrigin;}}
    private long _playbackDelayTicks=delay.Ticks;
    public TimeSpan PlaybackDelay=>TimeSpan.FromTicks(Interlocked.Read(ref _playbackDelayTicks));
    public event Action<TimeSpan>? PlaybackDelayChanged;

    private ArchiveReadAhead? _archive;
    internal void EndArchive()
    {
        if(Interlocked.Exchange(ref _archive,null) is {} old)_=Task.Run(old.Dispose);
    }
    internal void ArchivePaused(bool paused)=>_archive?.SetPaused(paused);
    internal string BeginArchive(string source)
    {
        if(_localBaseUrl==null)return source;
        EndArchive();
        var file=new ArchiveReadAhead(source);
        Volatile.Write(ref _archive,file);
        return _localBaseUrl+"/view/"+file.Key;
    }
    private Task? _startup;
    public Task StartAsync() => _startup is null || _startup.IsFaulted ? _startup=StartCoreAsync() : _startup;
    private async Task StartCoreAsync()
    {
        var builder=WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Logging.ClearProviders();builder.Services.AddRouting();
        _app=builder.Build();
        _app.MapGet("/channel/{channelId}/{playlist}",async(HttpContext context,string channelId,string playlist)=>
        {
            var session=context.Request.Query["session"].ToString();
            CancellationToken token;string file;
            lock(_tuneLock)
            {
                if(session!=_session||channelId!=_channel||playlist is not("master.m3u8" or "media.m3u8"))return Results.StatusCode(410);
                token=_tune.Token;file=playlist=="master.m3u8"?playlist:_mediaFile;
            }
            using var request=CancellationTokenSource.CreateLinkedTokenSource(token,context.RequestAborted);
            try
            {
                var url=$"{householdServerUrl.TrimEnd('/')}/api/v1/live/{channelId}/{session}/{file}";
                using var response=await _http.GetAsync(url,request.Token);
                if(!response.IsSuccessStatusCode)return Results.StatusCode((int)response.StatusCode);
                var text=await response.Content.ReadAsStringAsync(request.Token);
                request.Token.ThrowIfCancellationRequested();
                if(playlist=="master.m3u8")
                {
                    var lines=text.Split('\n');
                    for(var i=0;i<lines.Length;i++)
                    {
                        if(lines[i].Length==0||lines[i].StartsWith('#'))continue;
                        var name=System.IO.Path.GetFileName(lines[i].Trim());
                        lock(_tuneLock)if(session==_session)_mediaFile=name;
                        lines[i]=$"/channel/{channelId}/media.m3u8?session={session}";
                    }
                    text=string.Join('\n',lines);
                }
                else if(response.Headers.TryGetValues("X-Y2Kable-Delay-Seconds",out var values)&&
                    double.TryParse(values.FirstOrDefault(),CultureInfo.InvariantCulture,out var seconds))
                {
                    var ticks=TimeSpan.FromSeconds(seconds).Ticks;
                    if(Interlocked.Exchange(ref _playbackDelayTicks,ticks)!=ticks)PlaybackDelayChanged?.Invoke(TimeSpan.FromTicks(ticks));
                }
                if(playlist!="master.m3u8") lock(_tuneLock) if(session==_session)_playbackOrigin ??= Y2Kable.Core.HlsProgramClock.Origin(text);
                request.Token.ThrowIfCancellationRequested();
                text=text.Replace("/api/v1/live/",householdServerUrl.TrimEnd('/')+"/api/v1/live/",StringComparison.Ordinal);
                context.Response.Headers.CacheControl="no-store";
                return Results.Text(text,"application/vnd.apple.mpegurl");
            }
            catch(OperationCanceledException){return Results.StatusCode(410);}
            catch(HttpRequestException){return Results.StatusCode(502);}
        });
        _app.MapMethods("/view/{key}",["GET","HEAD"],async (HttpContext context,string key)=>{
            var file=Volatile.Read(ref _archive);
            if(file==null||key!=file.Key){context.Response.StatusCode=410;return;}
            await file.Serve(context);
        });
        await _app.StartAsync();_localBaseUrl=_app.Urls.Single();
    }
    public string GetChannelUrl(string channelId)
    {
        CancelTune();
        lock(_tuneLock)
        {
            _playbackOrigin=null;_channel=channelId;_session=Guid.NewGuid().ToString("N");_mediaFile="stream.m3u8";
            return $"{_localBaseUrl}/channel/{channelId}/master.m3u8?session={_session}";
        }
    }
    public void CancelTune()
    {
        EndArchive();
        string channel,session;
        lock(_tuneLock)
        {
            _playbackOrigin=null;channel=_channel;session=_session;_session="";_channel="";
            _tune.Cancel();_tune.Dispose();_tune=new();
        }
        if(session.Length>0)
        {
            var departure=LeaveAsync(channel,session);
            lock(_tuneLock){_departures.RemoveAll(t=>t.IsCompleted);_departures.Add(departure);}
        }
    }
    private async Task LeaveAsync(string channel,string session)
    {
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var response=await _http.DeleteAsync($"{householdServerUrl.TrimEnd('/')}/api/v1/live/{channel}/{session}",timeout.Token);
        }
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or ObjectDisposedException){}
    }
    public async ValueTask DisposeAsync()
    {
        CancelTune();
        if(_app is not null){await _app.StopAsync();await _app.DisposeAsync();}
        Task[] departures;lock(_tuneLock)departures=_departures.ToArray();
        await Task.WhenAll(departures);_http.Dispose();_tune.Dispose();
    }
}
