using System.Net.Http;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Y2Kable.Core;
namespace Y2Kable;
public sealed class WeatherSurface : Grid,IDisposable
{
    public readonly WebView2CompositionControl Browser=new(){Focusable=false,IsHitTestVisible=false};
    readonly System.Windows.Threading.DispatcherTimer health=new(){Interval=TimeSpan.FromSeconds(5)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromArgb(230,20,25,30)),Padding=new(16),VerticalAlignment=VerticalAlignment.Bottom,Visibility=Visibility.Collapsed};
    readonly CancellationTokenSource stopped=new();
    readonly HttpClient relayHttp=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(40)};
    bool viaHost;
    DateTimeOffset opened;bool checking;
    bool disposed,music;int volume=0;bool muted=true;
    public WeatherSurface(){Background=Brushes.Black;Children.Add(Browser);Children.Add(status);health.Tick+=async(_,_)=>await CheckHealth();}
    public async Task Open(WeatherChannel source,string dataRoot,string channel,string? household=null,string route="direct")
    {
        source.Validate();new ExternalStreamingSettings(route).Validate();viaHost=route=="host";if(viaHost&&string.IsNullOrWhiteSpace(household))throw new IOException("Weather host connection is missing.");await WeatherRuntime.Ensure();if(disposed)return;music=source.Music;var environment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(dataRoot,"Weather",channel,route),new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"+(viaHost?" --proxy-server=http://127.0.0.1:9 --proxy-bypass-list=weather.y2kable.invalid":"")));
        if(disposed)return;await Browser.EnsureCoreWebView2Async(environment);if(disposed)return;
        var web=Browser.CoreWebView2;web.Settings.AreDefaultContextMenusEnabled=false;web.Settings.AreDevToolsEnabled=false;web.Settings.IsStatusBarEnabled=false;
        web.SetVirtualHostNameToFolderMapping("weather.y2kable.invalid",WeatherChannel.Assets(),CoreWebView2HostResourceAccessKind.DenyCors);
        if(viaHost){
            web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested+=async(_,e)=>{
                if(Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var target)&&(target.Host=="weather.y2kable.invalid"||target.Scheme is "blob" or "data"))return;
                var deferral=e.GetDeferral();
                const string cors="Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, HEAD, POST, OPTIONS\r\nAccess-Control-Allow-Headers: Content-Type, Range\r\nCache-Control: no-store\r\n";
                try{
                    if(e.Request.Method=="OPTIONS"){e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(),204,"No Content",cors);return;}
                    string? body=null;
                    if(e.Request.Method=="POST"&&e.Request.Content is {} input){
                        var bytes=new byte[8193];var count=0;while(count<bytes.Length){var read=await input.ReadAsync(bytes.AsMemory(count),stopped.Token);if(read==0)break;count+=read;}
                        if(count>8192)throw new IOException("Weather query too large.");body=System.Text.Encoding.UTF8.GetString(bytes,0,count);
                    }
                    var sourceRequest=new WeatherRequest(e.Request.Uri,e.Request.Method,body,e.Request.Headers.Contains("Range")?e.Request.Headers.GetHeader("Range"):null);
                    var address=household!.TrimEnd('/')+"/api/v1/weather/"+channel+"/"+sourceRequest.Encode();
                    using var response=await relayHttp.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,stopped.Token);
                    if(!response.IsSuccessStatusCode)throw new IOException("Weather host could not retrieve this resource.");
                    const int limit=16*1024*1024;if(response.Content.Headers.ContentLength>limit)throw new IOException();
                    var output=new MemoryStream();await using(var stream=await response.Content.ReadAsStreamAsync(stopped.Token)){
                        var buffer=new byte[65536];while(true){var count=await stream.ReadAsync(buffer,stopped.Token);if(count==0)break;if(output.Length+count>limit){output.Dispose();throw new IOException();}output.Write(buffer,0,count);}
                    }
                    output.Position=0;var headers=cors+"Content-Type: "+(response.Content.Headers.ContentType?.ToString()??"application/octet-stream")+"\r\n";
                    if(response.Content.Headers.ContentRange is {} range)headers+="Content-Range: "+range+"\r\n";
                    if(response.Headers.AcceptRanges.Count>0)headers+="Accept-Ranges: "+string.Join(",",response.Headers.AcceptRanges)+"\r\n";
                    e.Response=web.Environment.CreateWebResourceResponse(output,(int)response.StatusCode,"OK",headers);
                }catch{
                    // Answer failures locally: never fall through to an internet request.
                    try{e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(),503,"Weather unavailable",cors);}catch{ }
                }
                finally{try{deferral.Dispose();}catch{ /* Browser may have closed during the request. */ }}
            };
        }
        web.ProcessFailed+=(_,_)=>{status.Text="Weather display stopped. Press LIVE to reload, or choose another channel.";status.Visibility=Visibility.Visible;};
        web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;web.NewWindowRequested+=(_,e)=>e.Handled=true;web.DownloadStarting+=(_,e)=>e.Cancel=true;
        web.NavigationStarting+=(_,e)=>{if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)||uri.Host!="weather.y2kable.invalid")e.Cancel=true;};
        web.IsMuted=true;
        web.NavigationCompleted+=async(_,_)=>{var desiredLevel=volume;var desiredMute=muted;volume=-1;await SetSound(Math.Max(0,desiredLevel),desiredMute);};
        opened=DateTimeOffset.UtcNow;health.Start();web.Navigate("https://weather.y2kable.invalid/index.html"+source.Query);
    }
    public async Task SetSound(int level,bool silent)
    {
        if(disposed||Browser.CoreWebView2 is not {} web)return;
        if(volume==level&&muted==silent)return;volume=level;muted=silent;web.IsMuted=silent||!music;
        if(!music)return;
        try{await web.ExecuteScriptAsync("(()=>{let s=document.querySelector('#ToggleMediaContainer .volume-slider input');if(s){s.value="+Math.Clamp(level,0,100)+";s.dispatchEvent(new Event('input',{bubbles:true}));}})()");}catch(Exception){/* A closing or failed browser must not interrupt the viewer. */}
    }
    async Task CheckHealth()
    {
        if(disposed||checking||Browser.CoreWebView2 is not {} web)return;checking=true;
        try{
            var json=await web.ExecuteScriptAsync("JSON.stringify({error:document.querySelector('.location-status')?.textContent||'',ready:!!document.querySelector('#current-weather-html .temp')?.textContent?.trim()})");
            if(disposed)return;var decoded=System.Text.Json.JsonSerializer.Deserialize<string>(json);if(decoded is null)return;using var data=System.Text.Json.JsonDocument.Parse(decoded);
            var message=data.RootElement.GetProperty("error").GetString()??"";
            if(message.Length==0&&!data.RootElement.GetProperty("ready").GetBoolean()&&DateTimeOffset.UtcNow-opened>TimeSpan.FromSeconds(60))message=viaHost?"Forecast unavailable through the host. Check internet access on the host and the channel location. Press LIVE to retry.":"Forecast unavailable. Check internet access on this PC and the channel location. Press LIVE to retry.";
            status.Text=message;status.Visibility=message.Length>0?Visibility.Visible:Visibility.Collapsed;
        }catch(Exception){if(!disposed){status.Text="Weather display unavailable. Press LIVE to retry.";status.Visibility=Visibility.Visible;}}
        finally{checking=false;}
    }
    public void Dispose(){if(disposed)return;disposed=true;stopped.Cancel();health.Stop();Browser.Dispose();relayHttp.Dispose();stopped.Dispose();Children.Clear();}
}
