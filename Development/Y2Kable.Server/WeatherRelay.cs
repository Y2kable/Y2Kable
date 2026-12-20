using System.IO;
using System.Net.Http;
using System.Net;
using Y2Kable.Core;
namespace Y2Kable.Server;

public sealed class WeatherRelay:IDisposable
{
    readonly HttpClient http;
    readonly SemaphoreSlim slots=new(12);
    public WeatherRelay(HttpClient? client=null)=>http=client??new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All}){Timeout=TimeSpan.FromSeconds(30)};
    public void Map(WebApplication app,ChannelBrandingStore store)=>app.MapGet("/api/v1/weather/{channel}/{resource}",async(HttpContext c,string channel,string resource)=>{
        if(!Guid.TryParse(channel,out _)||store.Load(channel)?.Weather is null){c.Response.StatusCode=404;return;}
        WeatherRequest source;
        try{source=WeatherRequest.Decode(resource);}catch(Exception e)when(e is ArgumentException or FormatException or System.Text.Json.JsonException){c.Response.StatusCode=400;return;}
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);deadline.CancelAfter(TimeSpan.FromSeconds(35));var entered=false;
        try{
            await slots.WaitAsync(deadline.Token);entered=true;
            var uri=source.Validate();
            for(int redirect=0;redirect<5;redirect++){
                using var request=new HttpRequestMessage(new HttpMethod(source.Method),uri);
                request.Headers.UserAgent.ParseAdd("Y2Kable-Weather/0.3.3");
                if(source.Body is not null)request.Content=new StringContent(source.Body,System.Text.Encoding.UTF8,"application/json");
                if(source.Range is not null)request.Headers.TryAddWithoutValidation("Range",source.Range);
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
                if((int)response.StatusCode is >=300 and <400){
                    if(response.Headers.Location is null)throw new IOException();
                    uri=(source with{Url=new Uri(uri,response.Headers.Location).AbsoluteUri}).Validate();continue;
                }
                c.Response.Headers.CacheControl="no-store";
                if(!response.IsSuccessStatusCode){c.Response.StatusCode=(int)response.StatusCode;return;}
                const int maximum=16*1024*1024;
                if(response.Content.Headers.ContentLength>maximum)throw new IOException();
                using var body=new MemoryStream();await using var input=await response.Content.ReadAsStreamAsync(deadline.Token);var buffer=new byte[65536];
                while(true){var count=await input.ReadAsync(buffer,deadline.Token);if(count==0)break;if(body.Length+count>maximum)throw new IOException();body.Write(buffer,0,count);}
                c.Response.StatusCode=(int)response.StatusCode;c.Response.ContentType=response.Content.Headers.ContentType?.ToString()??"application/octet-stream";
                if(response.Content.Headers.ContentRange is {} range)c.Response.Headers.ContentRange=range.ToString();
                if(response.Headers.AcceptRanges.Count>0)c.Response.Headers.AcceptRanges=response.Headers.AcceptRanges.ToArray();
                await c.Response.Body.WriteAsync(body.GetBuffer().AsMemory(0,(int)body.Length),deadline.Token);return;
            }
            throw new IOException();
        }catch(Exception e)when(e is HttpRequestException or IOException or OperationCanceledException or ArgumentException){if(!c.Response.HasStarted&&!c.RequestAborted.IsCancellationRequested){c.Response.StatusCode=502;await c.Response.WriteAsync("Weather data unavailable.");}}
        finally{if(entered)slots.Release();}
    });
    public void Dispose(){http.Dispose();slots.Dispose();}
}
