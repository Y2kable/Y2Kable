using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Y2Kable.AdminTools;
using Y2Kable.Core;
namespace Y2Kable.Server;

// Native viewers get read-only media APIs, never a general-purpose Tunarr proxy.
public sealed class ClientMediaRoutes(NetworkConfig config,FamilySettingsStore family):IDisposable
{
    readonly HttpClient http=new(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(40)};
    readonly StreamsEndpoints savedStreams = new(config.ContentSettingsRoot,"/client/v1/streams");
    readonly SemaphoreSlim catalogGate=new(1);
    readonly Dictionary<bool,(DateTime At,IReadOnlyList<Y2Kable.OnDemandCatalogItem> Items)> catalogs=[];
    Y2Kable.PlaybackTimelineService? timeline;
    Y2Kable.GuideDataService? guide;
    readonly ChannelBrandingStore branding=new(Path.Combine(config.ContentSettingsRoot,"Channel Branding"));
    JsonArray? channelCache;DateTime channelAt;
    public static string MediaId(string path)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.StartsWith("archive://",StringComparison.Ordinal)?path:Path.GetFullPath(path).ToUpperInvariant()))).ToLowerInvariant();
    public static string ViewerId(string client,string viewer)=>new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(client+":"+viewer))[..16]).ToString("N");
    ClientFamilyPolicy Policy(PairedClient d,out bool blocked){var s=family.Load();var p=s.Clients.Single(c=>c.Id==d.ProfileId);var now=TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,TimeZoneInfo.FindSystemTimeZoneById(s.TimeZoneId));blocked=FamilySettingsStore.IsWithinBedtime(p,TimeOnly.FromDateTime(now.DateTime));return p;}
    // Avoid reloading a full archive for every live media request.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,((DateTime,DateTime) Stamp,ChannelBranding? Blocks)> kidSchedules=new();
    bool BlockHidden(string id)
    {
        var stamp=(File.GetLastWriteTimeUtc(branding.PathFor(id)),File.GetLastWriteTimeUtc(ClockScheduleStore.FilePath(config.ProgramCatalogRoot,id)));
        if(!kidSchedules.TryGetValue(id,out var entry)||entry.Stamp!=stamp)
            kidSchedules[id]=entry=(stamp,branding.Load(id)?.KidBlockSchedule(id,config.ProgramCatalogRoot));
        return entry.Blocks?.HiddenForKidsAt(DateTimeOffset.UtcNow)==true;
    }
    async Task<List<(JsonObject Row,bool HideForKids)>> VisibleChannels(bool kids,CancellationToken ct,string? requestedId=null,bool live=true)
    {
        if(channelCache is null||DateTime.UtcNow-channelAt>TimeSpan.FromSeconds(3)){
            var fresh=await http.GetFromJsonAsync<JsonArray>(config.TunarrBaseUrl+"/api/channels",ct)??throw new IOException("Channels unavailable.");
            channelCache=fresh;channelAt=DateTime.UtcNow;
        }
        var visible=new List<(JsonObject,bool)>();
        foreach(var c in channelCache.OfType<JsonObject>()){
            var id=c["id"]!.GetValue<string>();if((requestedId!=null && id!=requestedId)||!Guid.TryParse(id,out _)||c["stealth"]?.GetValue<bool>()==true)continue;
            var file=Path.Combine(config.ChannelPolicyRoot,id+".json");
            var hide=File.Exists(file)&&(JsonNode.Parse(File.ReadAllText(file))?["hideDuringKidMode"]?.GetValue<bool>()??false);
            if(kids && (hide || live && BlockHidden(id)))continue;
            visible.Add((c,hide));
        }
        return visible;
    }
    async Task<JsonArray> Channels(bool kids,CancellationToken ct)
    {
        var visible=await VisibleChannels(kids,ct,live:false);
        var filler=new CommercialLibraryStore(Path.Combine(config.ContentSettingsRoot,"Commercials")).Load();
        var result=new JsonArray();
        foreach(var (row,hide) in visible){
            var id=row["id"]!.GetValue<string>();
            var settings=branding.Load(id);
            var schedule=settings?.KidBlockSchedule(id,config.ProgramCatalogRoot);
            if(kids && schedule?.HiddenForKidsAt(DateTimeOffset.UtcNow)==true)continue;
            var virtualProgram=settings?.Archive!=null || settings?.Weather!=null || settings?.Iptv!=null || settings?.Music?.Tracks.Length>0;
            result.Add(new JsonObject{
                ["kidBlocks"]=System.Text.Json.JsonSerializer.SerializeToNode(schedule,System.Text.Json.JsonSerializerOptions.Web),
                ["id"]=id,["remoteFiller"]=RemoteFillerSources.ForChannel(id,settings,filler,config.ProgramCatalogRoot).Count>0,
                ["music"]=settings?.Music!=null,["iptv"]=settings?.Iptv!=null,["weather"]=settings?.Weather!=null,["archive"]=settings?.Archive!=null,
                ["number"]=row["number"]?.DeepClone(),["name"]=row["name"]?.DeepClone(),["programCount"]=virtualProgram?1:row["programCount"]?.DeepClone(),
                ["stealth"]=false,["hideDuringKidMode"]=hide
            });
        }
        return result;
    }
    async Task<IReadOnlyList<Y2Kable.OnDemandCatalogItem>> Catalog(bool kids)
    {
        await catalogGate.WaitAsync();try{
            if(!catalogs.TryGetValue(kids,out var cached)||DateTime.UtcNow-cached.At>TimeSpan.FromSeconds(15)){
                var allowed=(await VisibleChannels(kids,CancellationToken.None,live:false)).Select(c=>c.Row["id"]!.GetValue<string>()).ToHashSet();
                var items=await Task.Run(()=>Y2Kable.OnDemandCatalogLoader.Load(kids,config.LegacyLibraryPath,config.ProgramCatalogRoot,config.MediaRoot,branding.Root,allowed));
                catalogs[kids]=cached=(DateTime.UtcNow,items);
            }return cached.Items;
        }finally{catalogGate.Release();}
    }
    static IEnumerable<Y2Kable.OnDemandCatalogItem> Leaves(IEnumerable<Y2Kable.OnDemandCatalogItem> items)=>items.SelectMany(i=>i.Children is {Count:>0}?Leaves(i.Children):[i]);
    static Y2Kable.OnDemandCatalogItem PublicItem(Y2Kable.OnDemandCatalogItem i)=>i with{Path=string.IsNullOrEmpty(i.Path)?"":MediaId(i.Path),Children=i.Children?.Select(PublicItem).ToArray()};
    readonly object pinGate=new();readonly Queue<DateTime> failures=new();
    bool VerifyMaintenancePin(string? value){
        lock(pinGate){var now=DateTime.UtcNow;while(failures.TryPeek(out var first)&&first<=now.AddMinutes(-2))failures.Dequeue();
        if(failures.Count>=6)return false;
        if(value is {Length:>0 and <=64}&&family.Load().Pin?.Verify(value)==true)return true;
        failures.Enqueue(now);return false;}
    }
    public async Task<bool> Handle(HttpContext c,PairedClient device)
    {
        var route=c.Request.Path.Value!["/client/v1/".Length..];
        if(route=="streams" || route.StartsWith("streams/")){
            Policy(device,out var streamsBlocked);if(streamsBlocked && route!="streams/manage" && !(c.Request.Method=="DELETE"&&route.StartsWith("streams/relay/"))){c.Response.StatusCode=403;return true;}
            await savedStreams.Handle(c,route.Length==7?"":route[8..],VerifyMaintenancePin);return true;
        }
        if(route=="review-toggle"){
            if(!HttpMethods.IsPost(c.Request.Method)){c.Response.StatusCode=405;return true;}
            if(c.Request.ContentLength is not (>0 and <=16384)){c.Response.StatusCode=413;return true;}
            var access=Policy(device,out var denied);
            if(denied){c.Response.StatusCode=403;return true;}
            try{
                var token=c.RequestAborted;
                var target=await c.Request.ReadFromJsonAsync<ReviewTarget>(token)??throw new ArgumentException();
                ArchiveWarning mark;
                if(target.CatalogId!=null){
                    var item=Leaves(await Catalog(access.KidMode)).FirstOrDefault(x=>MediaId(x.Path)==target.CatalogId)??throw new ArgumentException();
                    mark=ReviewTarget.Demand(item,branding);
                }else{
                    if(!Guid.TryParse(target.Channel,out _))throw new ArgumentException();
                    var row=(await VisibleChannels(access.KidMode,token,target.Channel)).SingleOrDefault().Row??throw new ArgumentException();
                    var when=DateTimeOffset.FromUnixTimeMilliseconds(target.At);
                    timeline??=new(Y2KableRuntimeConfig.Load(config.RuntimeConfigPath),config.ContentSettingsRoot);
                    var state=(await timeline.GetAsync(target.Channel,when.AddMinutes(-5),when.AddMinutes(5),token)).At(target.At);
                    if(state==null||state.Segment.Key!=target.Key)throw new ArgumentException();
                    mark=ReviewTarget.Current(state,row["name"]!.ToString());
                }
                bool marked=new ArchiveWarningHistory(config.ContentSettingsRoot).Toggle(device.Id,device.ComputerName,mark);
                await c.Response.WriteAsJsonAsync(marked,token);
            }catch(Exception ex)when(ex is IOException or ArgumentException or System.Text.Json.JsonException){c.Response.StatusCode=400;}
            return true;
        }
        if(route=="archive-warnings")
        {
            if (!HttpMethods.IsPost(c.Request.Method)) { c.Response.StatusCode=405; return true; }
            if (c.Request.ContentLength is not (>0 and <=65536)) { c.Response.StatusCode=413; return true; }
            try
            {
                var report=await c.Request.ReadFromJsonAsync<ArchiveWarning>(c.RequestAborted);
                if (report == null) throw new ArgumentException();
                new ArchiveWarningHistory(config.ContentSettingsRoot).Record(device.Id,device.ComputerName,report);
                c.Response.StatusCode=204;
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException)
            { c.Response.StatusCode=400; }
            return true;
        }
        if(route=="maintenance/offline-mode"){
            if(c.Request.Method=="GET"){
                await c.Response.WriteAsJsonAsync(new{enabled=HybridMaintenance.Enabled(branding.Root)},c.RequestAborted);
                return true;
            }
            if(c.Request.Method!="POST"){c.Response.StatusCode=405;return true;}
            var body=await c.Request.ReadFromJsonAsync<System.Text.Json.JsonElement>(c.RequestAborted);
            if(body.ValueKind!=System.Text.Json.JsonValueKind.Object||!body.TryGetProperty("pin",out var pin)||pin.ValueKind!=System.Text.Json.JsonValueKind.String||!VerifyMaintenancePin(pin.GetString())){c.Response.StatusCode=403;return true;}
            if(!body.TryGetProperty("enabled",out var enabled)||enabled.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)){c.Response.StatusCode=400;return true;}
            var message=await HybridMaintenance.RequestAsync(branding.Root,enabled.GetBoolean(),c.RequestAborted);await c.Response.WriteAsJsonAsync(new{message},c.RequestAborted);return true;
        }
        if(route is not ("channels" or "catalog" or "relay")&&!route.StartsWith("guide/")&&!route.StartsWith("playback/")&&!route.StartsWith("current/")&&!route.StartsWith("media/"))return false;
        if(c.Request.Method is not ("GET" or "HEAD" or "DELETE")||(c.Request.Method=="DELETE"&&route!="relay")){c.Response.StatusCode=405;return true;}
        var policy=Policy(device,out var blocked);
        if(blocked&&c.Request.Method!="DELETE"){c.Response.StatusCode=403;return true;}
        var ct=c.RequestAborted;
        if(route=="channels"){await c.Response.WriteAsJsonAsync(await Channels(policy.KidMode,ct),ct);return true;}
        if(route=="catalog"){await c.Response.WriteAsJsonAsync((await Catalog(policy.KidMode)).Select(PublicItem),ct);return true;}
        if(route.StartsWith("media/")){
            if(c.Request.Method=="DELETE"){c.Response.StatusCode=405;return true;}
            var id=route[6..];var item=Leaves(await Catalog(policy.KidMode)).FirstOrDefault(i=>!string.IsNullOrEmpty(i.Path)&&MediaId(i.Path)==id);
            if(item is null||!File.Exists(item.Path)){c.Response.StatusCode=404;return true;}
            await Results.File(item.Path,"application/octet-stream",enableRangeProcessing:true).ExecuteAsync(c);return true;
        }
        if(route.StartsWith("guide/")||route.StartsWith("current/")||route.StartsWith("playback/")){
            var id=route[(route.IndexOf('/')+1)..];var channel=(await VisibleChannels(policy.KidMode,ct,id)).SingleOrDefault().Row;
            if(channel is null){c.Response.StatusCode=403;return true;}
            var runtime=Y2KableRuntimeConfig.Load(config.RuntimeConfigPath);
            if(route.StartsWith("playback/")){
                if(!long.TryParse(c.Request.Query["from"],out var begin)||!long.TryParse(c.Request.Query["to"],out var end)||end<=begin||end-begin>TimeSpan.FromHours(12).TotalMilliseconds){c.Response.StatusCode=400;return true;}
                timeline??=new(runtime,config.ContentSettingsRoot);
                await c.Response.WriteAsJsonAsync(await timeline.GetAsync(id,DateTimeOffset.FromUnixTimeMilliseconds(begin),DateTimeOffset.FromUnixTimeMilliseconds(end),ct),ct);
            }else if(route.StartsWith("guide/")){
                if(!long.TryParse(c.Request.Query["from"],out var start)||!long.TryParse(c.Request.Query["to"],out var stop)||stop<=start||stop-start>TimeSpan.FromHours(12).TotalMilliseconds){c.Response.StatusCode=400;return true;}
                guide??=new(config.TunarrBaseUrl,TimeSpan.Zero,runtime,config.ContentSettingsRoot);
                var g=await guide.GetGuideAsync([(channel["number"]!.ToString(),channel["name"]!.GetValue<string>(),id)],DateTimeOffset.FromUnixTimeMilliseconds(start),DateTimeOffset.FromUnixTimeMilliseconds(stop));
                await c.Response.WriteAsJsonAsync(g.Single(),ct);
            }else{
                var delay=double.TryParse(c.Request.Query["delay"],System.Globalization.CultureInfo.InvariantCulture,out var d)&&double.IsFinite(d)?Math.Clamp(d,0,180):0;
                var settings=branding.Load(id);
                if(settings?.Iptv!=null||settings?.Weather!=null){
                    guide??=new(config.TunarrBaseUrl,TimeSpan.Zero,runtime,config.ContentSettingsRoot);var now=DateTimeOffset.Now;
                    var listing=(await guide.GetGuideAsync([(channel["number"]!.ToString(),channel["name"]!.ToString(),id)],now.AddMinutes(-1),now.AddHours(2))).Single().Programs.FirstOrDefault(p=>p.Start<=now&&p.Stop>now);
                    await c.Response.WriteAsJsonAsync(new Y2Kable.ProgramMetadata(listing?.DisplayTitle??"Live Broadcast","","",listing?.Description??"",(listing?.DisplayStart??listing?.Start??now).LocalDateTime,(listing?.DisplayStop??listing?.Stop??now.AddMinutes(1)).LocalDateTime),ct);return true;
                }
                timeline??=new(runtime,config.ContentSettingsRoot);
                var viewed=DateTimeOffset.Now-TimeSpan.FromSeconds(delay);
                var active=(await timeline.GetAsync(id,viewed.AddHours(-4),viewed.AddHours(8),ct)).At(viewed.ToUnixTimeMilliseconds());
                if(active?.Parent is not {} parent){c.Response.StatusCode=404;return true;}
                var current=new Y2Kable.ProgramMetadata(parent.ShowName,parent.Title,parent.EpisodeCode,parent.Description,
                    DateTimeOffset.FromUnixTimeMilliseconds(parent.AirtimeStart ?? parent.Start).LocalDateTime,DateTimeOffset.FromUnixTimeMilliseconds(parent.Stop).LocalDateTime){CropTo43=parent.CropTo43,UseItemTitle=parent.UseItemTitle};
                await c.Response.WriteAsJsonAsync(current,ct);
            }return true;
        }
        var path=c.Request.Query["path"].ToString();
        if(!ValidRelay(path,c.Request.Method,out var channelId)){c.Response.StatusCode=404;return true;}
        var archiveOnDemand=Regex.Match(path,@"^/api/v1/channels/([^/]+)/archive/([a-fA-F0-9]{64})/playback\?route=(?:host|direct)&onDemand=true$");
        if(channelId is not null && c.Request.Method!="DELETE" &&
            (await VisibleChannels(policy.KidMode,ct,channelId,live:!archiveOnDemand.Success)).Count==0){c.Response.StatusCode=403;return true;}
        if(archiveOnDemand.Success)
        {
            if(!Leaves(await Catalog(policy.KidMode)).Any(v=>v.ArchiveChannelId==archiveOnDemand.Groups[1].Value && v.ArchiveMediaId==archiveOnDemand.Groups[2].Value)){c.Response.StatusCode=403;return true;}
            var video=branding.Load(archiveOnDemand.Groups[1].Value)?.Archive?.Videos.FirstOrDefault(v=>!v.IsLibrary&&v.Id==archiveOnDemand.Groups[2].Value);
            if(video is null||!video.Enabled||!video.IncludeOnDemand||policy.KidMode&&video.Adult){c.Response.StatusCode=403;return true;}
        }
        var upstream=path.StartsWith("/stream/")?config.TunarrBaseUrl:config.HouseholdServerUrl;
        string? originalViewer=null,ownedViewer=null;
        var buffer=Regex.Match(path,@"^/api/v1/live/[^/]+/([a-fA-F0-9-]+)");
        if(buffer.Success){originalViewer=buffer.Groups[1].Value;ownedViewer=ViewerId(device.Id,originalViewer);path=path.Replace(originalViewer,ownedViewer,StringComparison.Ordinal);}
        var viewer=c.Request.Headers["X-Y2Kable-Viewer"].ToString();if(!Guid.TryParse(viewer,out _))viewer=device.Id;
        using var request=new HttpRequestMessage(new HttpMethod(c.Request.Method),upstream.TrimEnd('/')+path);
        request.Headers.UserAgent.ParseAdd("Y2Kable-Native/"+ViewerId(device.Id,viewer));
        if(c.Request.Headers.Range.Count>0)request.Headers.TryAddWithoutValidation("Range",c.Request.Headers.Range.ToString());
        if(c.Request.Headers.IfRange.Count>0)request.Headers.TryAddWithoutValidation("If-Range",c.Request.Headers.IfRange.ToString());
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        c.Response.StatusCode=(int)response.StatusCode;
        foreach(var key in new[]{"Content-Type","Content-Range","Accept-Ranges","ETag","Last-Modified","Cache-Control","X-Y2Kable-Delay-Seconds"}){
            if(response.Content.Headers.TryGetValues(key,out var values)||response.Headers.TryGetValues(key,out values))c.Response.Headers[key]=values.ToArray();
        }
        if(path.Split('?')[0].EndsWith(".m3u8")&&response.IsSuccessStatusCode){
            var text=await response.Content.ReadAsStringAsync(ct);
            if(originalViewer is not null)text=text.Replace(ownedViewer!,originalViewer,StringComparison.Ordinal);
            text=text.Replace(config.TunarrBaseUrl.TrimEnd('/'),"",StringComparison.Ordinal).Replace(config.HouseholdServerUrl.TrimEnd('/'),"",StringComparison.Ordinal);
            c.Response.ContentType="application/vnd.apple.mpegurl";await c.Response.WriteAsync(text,ct);
        }else{
            if(response.Content.Headers.ContentLength is {} length)c.Response.ContentLength=length;
            if(c.Request.Method!="HEAD")await response.Content.CopyToAsync(c.Response.Body,ct);
        }return true;
    }
    public static bool ValidRelay(string path,string method,out string? channel)
    {
        channel=null;if(method is not ("GET" or "HEAD" or "DELETE"))return false;
        var weather=Regex.Match(path,@"^/api/v1/weather/([a-fA-F0-9-]{36})/([a-zA-Z0-9_-]{1,16384})$");
        if(weather.Success){if(method!="GET"||!Guid.TryParse(weather.Groups[1].Value,out _))return false;try{WeatherRequest.Decode(weather.Groups[2].Value);channel=weather.Groups[1].Value;return true;}catch{return false;}}
        if(path.Length>600||path.Contains("..")||path.Contains('%')||path.Contains('\\')||path.Contains('#'))return false;
        var id="([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})";
        var direct=Regex.Match(path,"^/stream/channels/"+id+@"(?:\.m3u8\?mode=hls_direct_v2|/hls_direct_v2/([a-zA-Z0-9_-]+\.(?:m3u8|ts|vtt)|connection)(?:\?captionClock=[a-fA-F0-9-]+)?)$");
        if(direct.Success){channel=direct.Groups[1].Value;return method=="DELETE"?path.EndsWith("/connection"):!path.EndsWith("/connection");}
        var captions=Regex.Match(path,"^/stream/channels/"+id+@"/hls_direct_v2/captions\.json\?captionClock=[a-fA-F0-9-]{36}&positionMs=[0-9]{1,15}$");
        if(captions.Success){channel=captions.Groups[1].Value;return method is "GET" or "HEAD";}
        var live=Regex.Match(path,"^/api/v1/live/"+id+@"/[a-fA-F0-9-]{32,36}(?:/[a-zA-Z0-9_.-]+)?$");
        if(live.Success){channel=live.Groups[1].Value;return method=="DELETE"?path.Count(x=>x=='/')==5:path.Count(x=>x=='/')==6;}
        var music=Regex.Match(path,"^/api/v1/(?:channels/"+id+"/music|music/"+id+"/[a-f0-9]{64})$");
        if(music.Success){channel=music.Groups[1].Success?music.Groups[1].Value:music.Groups[2].Value;return method is "GET" or "HEAD";}
        var archive=Regex.Match(path,"^/api/v1/archive/"+id+"/[a-fA-F0-9-]+$");
        if(archive.Success){channel=archive.Groups[1].Value;return method is "GET" or "HEAD";}
        var iptv=Regex.Match(path,"^/api/v1/iptv/"+id+"/[a-f0-9]{32}/(?:live|[a-f0-9]{32})$");
        if(iptv.Success){channel=iptv.Groups[1].Value;return method is "GET" or "HEAD";}
        var archiveOnDemand=Regex.Match(path,"^/api/v1/channels/"+id+@"/archive/[a-fA-F0-9]{64}/playback\?route=(?:host|direct)&onDemand=true$");
        if(archiveOnDemand.Success){channel=archiveOnDemand.Groups[1].Value;return method is "GET" or "HEAD";}
        var external=Regex.Match(path,"^/api/v1/channels/"+id+"/(?:iptv|archive/(?:[a-fA-F0-9]{64}|[a-fA-F0-9-]{36})/playback)\\?route=(?:host|direct)$");
        if(external.Success){channel=external.Groups[1].Value;return method is "GET" or "HEAD";}
        var branding=Regex.Match(path,"^/api/v1/channels/"+id+"/(?:branding|iptv|weather)$");
        if(branding.Success){channel=branding.Groups[1].Value;return method is "GET" or "HEAD";}
        return (method is "GET" or "HEAD")&&Regex.IsMatch(path,@"^/api/v1/branding/images/[a-f0-9]{64}\.png$");
    }
    public void Dispose(){savedStreams.Dispose();http.Dispose();timeline?.Dispose();guide?.Dispose();catalogGate.Dispose();}
}
