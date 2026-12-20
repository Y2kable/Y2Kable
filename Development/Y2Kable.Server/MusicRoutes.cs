using System.IO;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Y2Kable.Core;

namespace Y2Kable.Server;

public static class MusicRoutes
{
    static readonly HttpClient archive=new(){Timeout=Timeout.InfiniteTimeSpan};
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/channels/{id}/music",(string id)=>Results.Ok(new MusicState(DateTimeOffset.UtcNow,new ChannelBrandingStore().Load(id)?.Music)));
        app.MapGet("/api/v1/music/{id}/{track}",Serve);
    }
    static async Task Serve(string id,string track,HttpContext context)
    {
        var broadcast=new ChannelBrandingStore().Load(id)?.Music;
        var song=broadcast?.Effective(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Tracks.FirstOrDefault(t=>t.Enabled&&t.Id==track);
        if(song is null){context.Response.StatusCode=404;return;}
        if(song.Archive is not {} source)
        {
            var path=new MusicFiles().Resolve(track);
            if(path is null){context.Response.StatusCode=404;return;}
            await Results.File(path,"application/octet-stream",enableRangeProcessing:true).ExecuteAsync(context);return;
        }
        source.Validate();
        using var request=new HttpRequestMessage(HttpMethod.Get,source.Url);
        if(System.Net.Http.Headers.RangeHeaderValue.TryParse(context.Request.Headers.Range,out var range))request.Headers.Range=range;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var response=await archive.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
            context.Response.StatusCode=(int)response.StatusCode;
            if(response.Content.Headers.ContentRange is {} contentRange)context.Response.Headers.ContentRange=contentRange.ToString();
            if(!response.IsSuccessStatusCode)return;
            context.Response.ContentType=response.Content.Headers.ContentType?.ToString()??"application/octet-stream";
            context.Response.ContentLength=response.Content.Headers.ContentLength;
            if(response.Headers.AcceptRanges.Contains("bytes"))context.Response.Headers.AcceptRanges="bytes";
            await response.Content.CopyToAsync(context.Response.Body,context.RequestAborted);
        }
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if(context.Response.HasStarted)context.Abort();
            else if(!context.RequestAborted.IsCancellationRequested)context.Response.StatusCode=502;
        }
    }
}
