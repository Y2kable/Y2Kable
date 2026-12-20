using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Y2Kable;
internal static class ConnectionChecks
{
    public static async Task Run(string path)
    {
        var input=JsonNode.Parse(File.ReadAllText(path))!;
        ClientRuntime.UseTestRoot(input["dataRoot"]!.GetValue<string>());
        var phase=input["phase"]!.GetValue<string>();var url=input["portal"]!.GetValue<string>();
        var results=new List<string>();
        void Check(bool ok,string message){if(!ok)throw new Exception(message);results.Add(message);File.WriteAllLines(path+".progress.txt",results);}
        if(phase=="preferences") {
            Directory.CreateDirectory(ClientRuntime.DataRoot);
            var ad=new ServerAdvertisement("y2kable",1,"fixture-server","Fixture",9898,new string('A',64),Array.Empty<string>()){Address="127.0.0.1"};
            var original=new ConnectionSettings(ad,ClientRuntime.Protect("fixture-token"),true);
            var originalJson=JsonSerializer.Serialize(original);File.WriteAllText(ClientRuntime.SettingsPath,originalJson);
            new SavedConnectionPreferences(ad.ServerId,"192.0.2.2",false).Save(ClientRuntime.DataRoot);
            var saved=ClientRuntime.LoadSettings()!;
            Check(saved.Server.Address=="192.0.2.2"&&!saved.DirectPlay,"Closed-client preferences applied on load");
            Check(saved.ProtectedToken==original.ProtectedToken&&saved.Server.CertificateSha256==ad.CertificateSha256,"Pairing token and certificate identity preserved");
            Check(File.ReadAllText(ClientRuntime.SettingsPath)==originalJson,"Reading preferences leaves original connection intact");
            ClientRuntime.SavePlaybackMode(true);Check(ClientRuntime.LoadSettings()!.DirectPlay,"Client's own playback picker can override Settings preference");
            new SavedConnectionPreferences("other-server","192.0.2.3",false).Save(ClientRuntime.DataRoot);
            Check(ClientRuntime.LoadSettings()!.Server.Address!="192.0.2.3","Other server preferences ignored");
            File.WriteAllText(SavedConnectionPreferences.FilePath(ClientRuntime.DataRoot),"broken");
            Check(ClientRuntime.LoadSettings()!=null,"Damaged optional preferences do not lock out client");
            File.WriteAllText(path+".result.json",JsonSerializer.Serialize(new{Success=true,Checks=results}));return;
        }
        foreach(var address in new[]{"192.0.2.10","192.0.2.10:9899","http://192.0.2.10:9899/","example-host"})Check(ClientRuntime.PortalAddress(address).Port==9899,"address accepted: "+address);
        if(phase=="pair"){
            using var parent=new HttpClient(new HttpClientHandler{UseProxy=false,CookieContainer=new()}){BaseAddress=new(url)};
            async Task<JsonNode> Post(string route,object body){using var req=new HttpRequestMessage(HttpMethod.Post,route){Content=JsonContent.Create(body)};req.Headers.Add("Origin",url.TrimEnd('/'));using var r=await parent.SendAsync(req);r.EnsureSuccessStatusCode();return JsonNode.Parse(await r.Content.ReadAsStringAsync())!;}
            await Post("/portal/v1/login",new{pin=input["testPin"]?.GetValue<string>() ?? throw new InvalidDataException("A temporary testPin is required for this check.")});var grant=await Post("/portal/v1/devices/pairing",new{kidMode=false});
            var ad=grant["server"]!.Deserialize<ServerAdvertisement>(new JsonSerializerOptions(JsonSerializerDefaults.Web))! with{Address="127.0.0.1"};
            await ClientRuntime.PairAsync(ad,grant["grant"]!["code"]!.GetValue<string>(),true);
            Check(File.Exists(ClientRuntime.SettingsPath+".bak"),"first pairing creates recovery backup");
            var saved=ClientRuntime.LoadSettings()!;
            Check(!File.ReadAllText(ClientRuntime.SettingsPath).Contains(ClientRuntime.Unprotect(saved.ProtectedToken)),"saved pairing token encrypted with Windows");
        }else if(phase=="offline"){
            var before=File.ReadAllText(ClientRuntime.SettingsPath);
            try{await ClientRuntime.ReconnectAsync();throw new Exception("Expected unavailable server");}catch(IOException ex){Check(ex.Message.Contains("settings are saved"),"offline server explained without asking for new pairing");}
            Check(File.ReadAllText(ClientRuntime.SettingsPath)==before,"offline startup preserves saved settings exactly");
            var w=new ConnectionWindow{Left=-20000,Top=-20000,WindowStartupLocation=System.Windows.WindowStartupLocation.Manual};w.Show();await Task.Delay(22000);
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);bitmap.Render(w);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));using(var file=File.Create(path+".png"))encoder.Save(file);
            Check(File.ReadAllText(ClientRuntime.SettingsPath)==before,"automatic UI retry preserves pairing");
            w.Hide();
        }else if(phase=="reconnect"){
            var saved=ClientRuntime.LoadSettings()!;var ad=await ClientRuntime.ManualAsync(url);
            Check(ClientRuntime.SameServer(ad,saved.Server),"server identity survives server and client process restarts");
            await ClientRuntime.ReconnectAtAsync(ad);
            Check(ClientRuntime.Settings!.ProtectedToken==saved.ProtectedToken,"changed endpoint reuses saved token without pairing code");
            try{await ClientRuntime.ReconnectAtAsync(ad with{CertificateSha256=new string('A',64)});throw new Exception("Unexpected fingerprint accepted");}catch(IOException){Check(true,"different server certificate refused");}
            File.WriteAllText(ClientRuntime.SettingsPath,"broken");
            Check(ClientRuntime.LoadSettings()!.ProtectedToken==saved.ProtectedToken,"damaged primary settings recover from backup");
            ClientRuntime.SavePlaybackMode(true);
            await ClientRuntime.ReconnectAsync();Check(ClientRuntime.Policy is not null,"ordinary saved connection reconnects");
        }
        var discovered=await ClientRuntime.DiscoverAsync();Check(discovered.Any(s=>s.Address==new Uri(url).Host),"physical LAN adapter discovery returns live server with VPN enabled");
        await ClientRuntime.CloseAsync();File.WriteAllText(path+".result.json",JsonSerializer.Serialize(new{Success=true,Checks=results}));
    }
}
