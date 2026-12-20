using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using LibVLCSharp.Shared;
namespace Y2Kable;
internal static class ClientChecks
{
    public static async Task Run(string path)
    {
        var input=JsonNode.Parse(File.ReadAllText(path))!;var url=input["portal"]!.GetValue<string>();
        ClientRuntime.UseTestRoot(input["dataRoot"]!.GetValue<string>());Directory.CreateDirectory(ClientRuntime.DataRoot);
        var evidence=new List<string>();void Pass(string message){evidence.Add(message);File.WriteAllLines(path+".progress.txt",evidence);}
        void Assert(bool condition,string message){if(!condition)throw new Exception(message);Pass(message);}
        var discovered=await ClientRuntime.DiscoverAsync();Assert(discovered.Any(s=>s.Capabilities.Contains("live-direct")),"Installed server discovered over UDP with playback capability");
        using var parent=new HttpClient(new HttpClientHandler{UseProxy=false,CookieContainer=new()}){BaseAddress=new(url),Timeout=TimeSpan.FromSeconds(60)};
        async Task<JsonNode> Post(string route,object body){using var req=new HttpRequestMessage(HttpMethod.Post,route){Content=JsonContent.Create(body)};req.Headers.Add("Origin",url.TrimEnd('/'));using var r=await parent.SendAsync(req);r.EnsureSuccessStatusCode();return JsonNode.Parse(await r.Content.ReadAsStringAsync())!;}
        await Post("/portal/v1/login",new{pin=input["testPin"]?.GetValue<string>() ?? throw new InvalidDataException("A temporary testPin is required for this check.")});
        var grant=await Post("/portal/v1/devices/pairing",new{kidMode=false});
        var ad=grant["server"]!.Deserialize<ServerAdvertisement>(new JsonSerializerOptions(JsonSerializerDefaults.Web))! with{Address="127.0.0.1"};
        await ClientRuntime.PairAsync(ad,grant["grant"]!["code"]!.GetValue<string>(),true);Pass("Pairing and encrypted connection");
        var settings=ClientRuntime.LoadSettings()!;Assert(!File.ReadAllText(ClientRuntime.SettingsPath).Contains(ClientRuntime.Unprotect(settings.ProtectedToken)),"Saved credential protected by Windows");
        await ClientRuntime.ConnectAsync(settings);Pass("Reconnect from saved settings");
        var channels=await ClientRuntime.GetAsync<JsonArray>("channels");Assert(channels.Count>1,"Live channel directory");
        var channel=channels.OfType<JsonObject>().First(c=>c["programCount"]?.GetValue<int>()>0);var id=channel["id"]!.GetValue<string>();
        var current=await ClientRuntime.GetAsync<ProgramMetadata>("current/"+id);Assert(!string.IsNullOrEmpty(current.ShowName),"Live metadata resolves on server");
        var now=DateTimeOffset.UtcNow.AddDays(1);var guide=await ClientRuntime.GetAsync<GuideChannel>($"guide/{id}?from={now.ToUnixTimeMilliseconds()}&to={now.AddHours(2).ToUnixTimeMilliseconds()}");Assert(guide.Programs.Count>0,"Next-day guide data");
        var catalog=await ClientRuntime.GetAsync<OnDemandCatalogItem[]>("catalog");
        IEnumerable<OnDemandCatalogItem> Leaves(IEnumerable<OnDemandCatalogItem> xs)=>xs.SelectMany(x=>x.Children is {Count:>0}?Leaves(x.Children):[x]);
        var movie=Leaves(catalog).First(i=>ClientRuntime.IsMediaId(i.Path));Assert(!System.Text.RegularExpressions.Regex.IsMatch(JsonSerializer.Serialize(catalog), @"[a-zA-Z]:\\\\"),"Catalog does not expose server media paths");
        using var local=new HttpClient(new SocketsHttpHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(30)};
        using(var r=new HttpRequestMessage(HttpMethod.Get,ClientRuntime.MediaUrl(movie.Path))){r.Headers.Range=new(0,1023);using var res=await local.SendAsync(r);Assert(res.StatusCode==HttpStatusCode.PartialContent&&(await res.Content.ReadAsByteArrayAsync()).Length==1024,"On Demand byte-range seeking");}
        if(input["guiOnly"]?.GetValue<bool>()!=true){
        LibVLCSharp.Shared.Core.Initialize();using var vlc=new LibVLC("--vout=dummy","--aout=dummy","--audio-language=eng,en,any","--no-osd");
        using var a=new MediaPlayer(vlc);using var b=new MediaPlayer(vlc);
        async Task Ready(MediaPlayer player,string label){var watch=Stopwatch.StartNew();while(watch.Elapsed<TimeSpan.FromSeconds(45)){using var m=player.Media;if(m?.Statistics.DecodedVideo>5&&m.Statistics.DecodedAudio>0){Pass(label);return;}if(player.State==VLCState.Error)throw new Exception(label+": VLC error");await Task.Delay(250);}throw new Exception(label+": no decoded audio/video");}
        void Play(MediaPlayer p,string target,string? agent=null){using var m=new Media(vlc,target,FromType.FromLocation);if(agent is not null)m.AddOption(":http-user-agent="+agent);if(!p.Play(m))throw new IOException("VLC rejected playback");}
        await using(var first=new DirectPlaySession(ClientRuntime.Runtime.TunarrBaseUrl,(_,_)=>{}))
        await using(var second=new DirectPlaySession(ClientRuntime.Runtime.TunarrBaseUrl,(_,_)=>{})){
            Play(a,await first.SwitchToAsync(id),first.UserAgent);await Ready(a,"Direct client A decodes video and audio");
            Play(b,await second.SwitchToAsync(id),second.UserAgent);await Ready(b,"Direct client B shares the channel");
            await Task.Run(a.Stop);await first.LeaveAsync();using var before=b.Media;var count=before!.Statistics.DecodedVideo;await Task.Delay(7000);using var after=b.Media;Assert(after!.Statistics.DecodedVideo>count,"Closing A leaves B playing");
            var other=channels.OfType<JsonObject>().First(c=>c["id"]!.GetValue<string>()!=id&&c["programCount"]?.GetValue<int>()>0)["id"]!.GetValue<string>();
            Play(a,await first.SwitchToAsync(other),first.UserAgent);await Ready(a,"Client A changes channel independently");
            await Task.Run(a.Stop);await first.LeaveAsync();await Task.Run(b.Stop);await second.LeaveAsync();
        }
        await using(var buffered=new DelayedHlsServer(ClientRuntime.Runtime.HouseholdServerUrl,TimeSpan.FromSeconds(30))){await buffered.StartAsync();Play(a,buffered.GetChannelUrl(id));await Ready(a,"Server-decoded buffered playback");await Task.Run(a.Stop);buffered.CancelTune();}
        Play(a,ClientRuntime.MediaUrl(movie.Path));await Ready(a,"On Demand decodes over network");
        for(int i=0;i<30&&!a.IsSeekable;i++)await Task.Delay(200);Assert(a.IsSeekable,"Network On Demand is seekable");a.Time=60000;await Task.Delay(2500);Assert(a.Time>=55000,"On Demand seek reaches requested position");await Task.Run(a.Stop);
        }
        ClientRuntime.AppliedRevision=ClientRuntime.Policy!.Revision;await ClientRuntime.HeartbeatAsync();Pass("Policy acknowledgement sent");
        using var native=ClientRuntime.Pinned(settings.Server,ClientRuntime.Unprotect(settings.ProtectedToken));
        foreach(var bad in new[]{"/api/channels/"+id+"/sessions","/api/v1/family","/api/v1/media/../../server-config.json"}){
            using var denied=await native.GetAsync("relay?path="+Uri.EscapeDataString(bad));Assert(!denied.IsSuccessStatusCode,"Denied forbidden relay path "+bad);
        }
        await using(var captionSession=new DirectPlaySession(ClientRuntime.Runtime.TunarrBaseUrl,(_,_)=>{})){
            await captionSession.SwitchToAsync(id);
            using var captionHttp=new HttpClient(new SocketsHttpHandler{UseProxy=false});captionHttp.DefaultRequestHeaders.UserAgent.ParseAdd(captionSession.UserAgent);
            var captionClock=Guid.NewGuid().ToString();
            var captionRoot=ClientRuntime.Runtime.TunarrBaseUrl+"/stream/channels/"+id+"/hls_direct_v2/";
            await captionHttp.GetStringAsync(captionRoot+"stream.m3u8?captionClock="+captionClock);
            var captionWindow=await captionHttp.GetFromJsonAsync<JsonObject>(captionRoot+"captions.json?captionClock="+captionClock+"&positionMs=0");
            Assert(captionWindow?["cues"] is JsonArray,"Live subtitle clock and caption data pass through paired connection");
        }
        var setup=new ConnectionWindow(true){ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=0,WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
        setup.Show();await Task.Delay(300);setup.UpdateLayout();
        var setupBitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(610,580,96,96,System.Windows.Media.PixelFormats.Pbgra32);setupBitmap.Render((System.Windows.Media.Visual)setup.Content);
        var setupEncoder=new System.Windows.Media.Imaging.PngBitmapEncoder();setupEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(setupBitmap));using(var setupFile=File.Create(path+".setup.png"))setupEncoder.Save(setupFile);
        typeof(ConnectionWindow).GetField("launched",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(setup,true);setup.Close();
        var window=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=0,Width=960,Height=720,WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        object? Field(string name)=>typeof(MainWindow).GetField(name,flags)!.GetValue(window);
        typeof(MainWindow).GetField("_volumeMuted",flags)!.SetValue(window,true);
        window.Show();var start=Stopwatch.StartNew();
        while(start.Elapsed<TimeSpan.FromSeconds(45)){
            if(Field("_player") is MediaPlayer guiPlayer&&guiPlayer.State==VLCState.Playing){using var m=guiPlayer.Media;if(m?.Statistics.DecodedVideo>5)break;}await Task.Delay(250);
        }
        Assert(Field("_player") is MediaPlayer ui&&ui.State==VLCState.Playing,"Full WPF client starts and plays live TV");
        var showGuide=(Task)typeof(MainWindow).GetMethod("ShowGuideAsync",flags)!.Invoke(window,null)!;await showGuide;
        Assert(((System.Windows.FrameworkElement)window.FindName("GuideOverlay")).Visibility==System.Windows.Visibility.Visible,"Existing guide opens in client");
        await Task.Delay(700);window.UpdateLayout();
        Assert(((IReadOnlyList<GuideChannel>)Field("_guideChannels")!).Count>0,"Guide listings populate all visible channels");
        Assert(((System.Windows.Controls.TextBlock)window.FindName("GuideSelectedShowText")).Text!="LOADING GUIDE…","Guide metadata finishes loading");
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(960,720,96,96,System.Windows.Media.PixelFormats.Pbgra32);bitmap.Render((System.Windows.Media.Visual)window.Content);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));using(var fs=File.Create(path+".guide.png"))encoder.Save(fs);
        typeof(MainWindow).GetMethod("HideGuide",flags)!.Invoke(window,null);
        typeof(MainWindow).GetMethod("StartOnDemandPlayback",flags)!.Invoke(window,[movie,0L]);await Task.Delay(6500);
        Assert((bool)Field("_onDemandPlaying")!,"Client window starts selected On Demand item");
        typeof(MainWindow).GetMethod("ApplyOnDemandInfo",flags)!.Invoke(window,null);
        Assert(((System.Windows.Controls.TextBlock)window.FindName("EpisodeLineText")).Text==movie.Title,"On Demand info stays attached to selected title");
        var fam=JsonNode.Parse(await parent.GetStringAsync("/portal/v1/family"))!;
        var serverClock=TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,TimeZoneInfo.FindSystemTimeZoneById(ClientRuntime.Policy!.TimeZoneId));
        using(var request=new HttpRequestMessage(HttpMethod.Patch,"/portal/v1/clients/"+ClientRuntime.Policy.ProfileId){Content=JsonContent.Create(new{expectedRevision=fam["revision"]!.GetValue<string>(),kidMode=true,bedtime=true,start=serverClock.AddMinutes(-2).ToString("HH:mm"),end=serverClock.AddMinutes(2).ToString("HH:mm")})}){
            request.Headers.Add("Origin",url.TrimEnd('/'));using var response=await parent.SendAsync(request);response.EnsureSuccessStatusCode();
        }
        await (Task)typeof(MainWindow).GetMethod("RefreshFamilyPolicyAsync",flags)!.Invoke(window,[true])!;
        await Task.Delay(1500);Assert((bool)Field("_kidModeEnabled")!&&(bool)Field("_bedtimeBlocked")!,"Client applies server Kid Mode and bedtime");
        using(var forbidden=await native.GetAsync("media/"+movie.Path))Assert(forbidden.StatusCode==HttpStatusCode.Forbidden,"Server also denies playback during bedtime");
        window.ExitResident();await Task.Delay(3000);
        await ClientRuntime.CloseAsync();Pass("Client disconnect completed without channel-wide shutdown");File.WriteAllLines(path+".passed.txt",evidence);
    }
}
