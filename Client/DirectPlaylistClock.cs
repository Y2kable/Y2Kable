using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Y2Kable.Core;
namespace Y2Kable;

// Only the small playlist passes through here. Video still uses the existing
// session/connection identity and original segment routes, without transcoding.
internal sealed class DirectPlaylistClock : IAsyncDisposable
{
    private WebApplication? _app;
    private readonly HttpClient _http=new(){Timeout=TimeSpan.FromSeconds(10)};
    private readonly object _gate=new();
    private string? _url;
    private string _session="";
    private DateTimeOffset? _origin;
    public DateTimeOffset? Origin { get {lock(_gate)return _origin;} }
    public async Task<string> Open(string url,string userAgent,CancellationToken token)
    {
        if(_app is null)
        {
            var builder=WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Logging.ClearProviders();builder.Services.AddRouting();
            _app=builder.Build();
            _app.MapGet("/{session}/stream.m3u8",async(HttpContext context,string session)=>
            {
                string? upstream;lock(_gate){if(session!=_session)return Results.StatusCode(410);upstream=_url;}
                if(upstream is null)return Results.StatusCode(410);
                try
                {
                    using var request=new HttpRequestMessage(HttpMethod.Get,upstream);
                    request.Headers.UserAgent.ParseAdd(userAgent);
                    using var response=await _http.SendAsync(request,context.RequestAborted);
                    if(!response.IsSuccessStatusCode)return Results.StatusCode((int)response.StatusCode);
                    var text=await response.Content.ReadAsStringAsync(context.RequestAborted);
                    lock(_gate){if(session!=_session)return Results.StatusCode(410);_origin??=HlsProgramClock.Origin(text);}
                    var source=new Uri(upstream);
                    var lines=text.Split('\n');
                    for(var i=0;i<lines.Length;i++)
                        if(lines[i].Trim().Length>0&&!lines[i].StartsWith('#'))lines[i]=new Uri(source,lines[i].Trim()).AbsoluteUri;
                    context.Response.Headers.CacheControl="no-store";
                    return Results.Text(string.Join('\n',lines),"application/vnd.apple.mpegurl");
                }
                catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested){return Results.StatusCode(410);}
                catch(OperationCanceledException){return Results.StatusCode(504);}
                catch(HttpRequestException){return Results.StatusCode(502);}
            });
            await _app.StartAsync(token);
        }
        lock(_gate){_url=url;_origin=null;_session=Guid.NewGuid().ToString("N");return _app.Urls.Single()+"/"+_session+"/stream.m3u8";}
    }
    public void Reset(){lock(_gate){_url=null;_origin=null;_session="";}}
    public async ValueTask DisposeAsync(){Reset();if(_app is not null)await _app.DisposeAsync();_http.Dispose();}
}
