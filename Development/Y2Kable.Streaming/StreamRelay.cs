using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Y2Kable.Streaming;

// The authenticated LAN portal forwards to the one household gateway, rather than
// creating a second owner/cache or sending each LAN viewer directly to Tunarr.
public static class StreamRelay
{
    public static void Map(WebApplication app,string householdUrl)
    {
        var http=new HttpClient(new SocketsHttpHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(35)};
        app.Lifetime.ApplicationStopped.Register(http.Dispose);
        app.MapMethods(StreamGateway.Route+"/{channel}/{viewer}/{file?}",["GET","DELETE"],async(HttpContext c,string channel,string viewer,string? file)=>
        {
            if(!Guid.TryParse(channel,out _)||!Guid.TryParse(viewer,out _)||
                (c.Request.Method=="GET"&&(file is null||file.Contains('/')||file.Contains('%')))||
                (c.Request.Method=="DELETE"&&file is not null)){c.Response.StatusCode=400;return;}
            var target=$"{householdUrl.TrimEnd('/')}{StreamGateway.Route}/{channel}/{viewer}"+(file is null?"":"/"+Uri.EscapeDataString(file));
            try
            {
                using var request=new HttpRequestMessage(new HttpMethod(c.Request.Method),target);
                if(c.Request.Headers.TryGetValue("Range",out var range))request.Headers.TryAddWithoutValidation("Range",range.ToString());
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,c.RequestAborted);
                c.Response.StatusCode=(int)response.StatusCode;
                c.Response.ContentType=response.Content.Headers.ContentType?.ToString();
                c.Response.ContentLength=response.Content.Headers.ContentLength;
                foreach(var header in new[]{"X-Y2Kable-Delay-Seconds","Accept-Ranges","Content-Range"})
                {
                    if(response.Headers.TryGetValues(header,out var values)||response.Content.Headers.TryGetValues(header,out values))
                        c.Response.Headers[header]=values.ToArray();
                }
                await response.Content.CopyToAsync(c.Response.Body,c.RequestAborted);
            }
            catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException)
            {if(!c.Response.HasStarted)c.Response.StatusCode=503;}
        });
    }
}
