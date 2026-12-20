using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Y2Kable.Core;
namespace Y2Kable;

public sealed record ClientPair(string ServerId,string ClientId,string ProfileId,string Token,int ProtocolVersion);
public sealed record RemotePolicy(int ProtocolVersion,string ServerId,string ClientId,string ProfileId,string Revision,string Name,bool KidMode,bool Bedtime,string Start,string End,string TimeZoneId,DateTimeOffset ServerTime,bool BedtimeBlocked) { public string? WebRoute {get;init;} public bool? DirectPlay {get;init;} public int? ChannelSettleMilliseconds {get;init;} }
public static class ClientRuntime
{
    public static string Version=>typeof(ClientRuntime).Assembly.GetName().Version?.ToString(4)??"unknown";
    public static string DataRoot {get;private set;}=Path.Combine(PortableDataPaths.LocalData(),"Y2Kable Client");
    public static bool Testing {get;private set;}
    public static string SettingsPath=>Path.Combine(DataRoot,"connection.json");
    public static ConnectionSettings? Settings {get;private set;}
    public static RemotePolicy? Policy {get;set;}
    public static DateTimeOffset LastPolicyAt {get;set;}
    public static string AppliedRevision {get;set;}="";
    public static string PlaybackState {get;set;}="idle";
    public static string Viewer {get;}=Guid.NewGuid().ToString("N");
    static HttpClient? remote;static WebApplication? bridge;static Task? closeTask;
    public static Y2KableRuntimeConfig Runtime {get;private set;}=null!;
    public static PlaybackSettings Playback=>new(Policy?.DirectPlay??Settings?.DirectPlay??true,Policy?.ChannelSettleMilliseconds is 0 or 500 or 1000 ? Policy.ChannelSettleMilliseconds.Value : 1000);
    public static void UseTestRoot(string root){DataRoot=Path.GetFullPath(root);Testing=true;}
    public static ConnectionSettings? LoadSettings()=>PairedHostAccess.LoadSettings(DataRoot);
    public static HttpClient Pinned(ServerAdvertisement server,string? token=null)=>PairedHostAccess.Pinned(server,token,Viewer);
    public static string Protect(string token)=>PairedHostAccess.Protect(token);
    public static string Unprotect(string token)=>PairedHostAccess.Unprotect(token);
    static void Save(ConnectionSettings settings)
    {
        Directory.CreateDirectory(DataRoot);var temp=SettingsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,JsonSerializer.Serialize(settings,new JsonSerializerOptions{WriteIndented=true}));
            // Preserve the former server separately when committing a replacement.
            if(File.Exists(SettingsPath)){
                try{var previous=JsonSerializer.Deserialize<ConnectionSettings>(File.ReadAllText(SettingsPath));if(previous is not null&&!SameServer(previous.Server,settings.Server))File.Copy(SettingsPath,SettingsPath+".previous",true);}catch(JsonException){}
            }
            // Keep a complete usable backup even on the very first pairing.
            File.Copy(temp,SettingsPath+".bak",true);
            File.Move(temp,SettingsPath,true);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
    public static void SavePlaybackMode(bool direct){var settings=(LoadSettings()??throw new IOException("Connect this Client to a Host first.")) with{DirectPlay=direct};if(File.Exists(SavedConnectionPreferences.FilePath(DataRoot))){var preferences=SavedConnectionPreferences.ReadFor(DataRoot,settings.Server.ServerId);(preferences with{DirectPlay=direct}).Save(DataRoot);}Save(settings);Settings=settings;}
    public static async Task<ServerAdvertisement> ManualAsync(string address)
    {
        var uri=PortalAddress(address);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ips=await Dns.GetHostAddressesAsync(uri.Host,timeout.Token);var ip=ips.FirstOrDefault(a=>a.AddressFamily==AddressFamily.InterNetwork)??throw new IOException("Server address could not be found.");
        using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(5)};
        var s=await client.GetFromJsonAsync<ServerAdvertisement>(new UriBuilder(uri){Host=ip.ToString(),Path="/.well-known/y2kable",Query=""}.Uri)??throw new IOException("This is not a Y2Kable Host.");
        var found=s with{Address=ip.ToString(),PortalPort=uri.Port};using var validation=Pinned(found);return found;
    }
    public static Uri PortalAddress(string address)
    {
        address=address.Trim();var explicitScheme=address.Contains("://");
        if(!Uri.TryCreate(explicitScheme?address:"http://"+address,UriKind.Absolute,out var uri)||uri.Scheme!="http"||uri.UserInfo.Length>0||string.IsNullOrWhiteSpace(uri.Host))throw new ArgumentException("Enter the server IP or its http://address:9899 portal address.");
        return new UriBuilder(uri){Port=!explicitScheme&&uri.IsDefaultPort?9899:uri.Port,Path="/",Query="",Fragment=""}.Uri;
    }
    public static Task<IReadOnlyList<ServerAdvertisement>> DiscoverAsync()=>PairedHostAccess.DiscoverAsync();
    public static async Task PairAsync(ServerAdvertisement server,string code,bool direct)
    {
        var parsed=PairingCode.Parse(code);
        var pending=LoadEnrollment();
        if(!parsed.Valid && !(code.Length==0&&pending is not null&&SameServer(pending.Server,server)))throw new PairingFailure("input",parsed.Message);
        if(pending is null||!SameServer(pending.Server,server)){
            pending=new(server,Guid.NewGuid().ToString("N"),Protect(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))),direct);
            try{WriteEnrollment(pending);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){throw new PairingFailure("local_save","This computer cannot save setup progress. Choose a writable Y2Kable location and retry. No pairing request was sent.",false,ex);}
        }
        ConnectionSettings candidate;
        if(pending.Candidate is not null)candidate=pending.Candidate;
        else{
            ClientPair pair;
            try{
                using var client=Pinned(server);
                using var response=await client.PostAsJsonAsync("pair",new{protocolVersion=1,serverId=server.ServerId,code=parsed.Digits??"",name=Environment.MachineName,computerName=Environment.MachineName,appVersion=Version,enrollmentId=pending.Id,enrollmentKey=Unprotect(pending.ProtectedKey)});
                await Ensure(response);pair=(await response.Content.ReadFromJsonAsync<ClientPair>())??throw new IOException("Empty pairing response.");
            }catch(ClientRequestFailure ex){throw new PairingFailure(ex.Code,ex.Message,false,ex);}
            catch(HttpRequestException ex)when(ex.StatusCode is not null){throw new PairingFailure("server_rejected",ex.Message,false,ex);}
            catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or IOException or JsonException){throw new PairingFailure("outcome_unknown",server.Capabilities.Contains("pairing-recovery-v1")?"The pairing response was interrupted. Choose Recover interrupted pairing; it checks the same attempt without creating another profile.":"The pairing response was interrupted. Check this computer in the server’s PC Controls before generating another code. This older server cannot recover an uncertain response automatically.",false,ex);}
            if(pair.ServerId!=server.ServerId||pair.ProtocolVersion!=1)throw new PairingFailure("identity","The response did not match the selected server. Your existing pairing was preserved.");
            try{candidate=new(server,Protect(pair.Token),direct);pending=pending with{Candidate=candidate};WriteEnrollment(pending);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException){throw new PairingFailure("local_save","The server accepted pairing, but this computer could not save it. Fix access to the Y2Kable data folder, then recover this same attempt. Do not generate another code.",false,ex);}
        }
        // First pairing is durable before connecting. Replacements keep the old connection until policy loading succeeds.
        bool first=LoadSettings() is null;
        if(first){try{Save(candidate);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){throw new PairingFailure("local_save","Pairing was accepted but could not be saved. Fix folder access and recover the interrupted pairing.",false,ex);}}
        try{await ConnectAsync(candidate);}
        catch(Exception ex){throw new PairingFailure("connection",first?"Pairing is saved. Connecting to the server failed: "+ex.Message+" Retry the saved connection; no new code is needed.":"The new pairing is saved as pending, but its connection failed: "+ex.Message+" Your previous server is still saved. Recover the pending pairing to retry.",first,ex);}
    }
    public sealed record Enrollment(ServerAdvertisement Server,string Id,string ProtectedKey,bool DirectPlay,ConnectionSettings? Candidate=null);
    public static string EnrollmentPath=>Path.Combine(DataRoot,"enrollment.json");
    public static Enrollment? LoadEnrollment()=>File.Exists(EnrollmentPath)?JsonSerializer.Deserialize<Enrollment>(File.ReadAllText(EnrollmentPath)):null;
    public static void AbandonEnrollment(){if(File.Exists(EnrollmentPath))File.Move(EnrollmentPath,EnrollmentPath+".previous",true);}
    static void WriteEnrollment(Enrollment pending){Directory.CreateDirectory(DataRoot);var temp=EnrollmentPath+".tmp";try{File.WriteAllText(temp,JsonSerializer.Serialize(pending));File.Move(temp,EnrollmentPath,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
    public static HttpClient Configured(ConnectionSettings settings)=>PairedHostAccess.Configured(settings,Viewer);
    public static async Task ConnectHostAsync(ServerAdvertisement server)
    {
        var saved=LoadSettings();
        if(saved?.Server.ServerId==server.ServerId&&!SameServer(saved.Server,server))
            throw new IOException("The saved Host's identity has changed. Restore the Host's original connection identity before reconnecting. Your settings were kept.");
        var id=LanClientIdentity.GetOrCreate(DataRoot,saved);
        var candidate=new ConnectionSettings(server,saved is not null&&SameServer(saved.Server,server)?saved.ProtectedToken:"",saved?.DirectPlay??true){ClientId=id,ViewingPreferences=saved?.ViewingPreferences};
        await ConnectAsync(candidate);
    }
    public static async Task ConnectAsync(ConnectionSettings settings)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Probe the exact pinned Host before registering or committing replacement settings.
        using var probe=Pinned(settings.Server);
        var identity=await probe.GetFromJsonAsync<ServerAdvertisement>("server",timeout.Token)??throw new IOException("Host unavailable.");
        if(!SameServer(identity,settings.Server)||identity.Capabilities is null||!identity.Capabilities.Contains("live-direct"))throw new IOException("This is not the selected compatible Y2Kable Host.");
        if(identity.Capabilities.Contains("lan-connect-v1")){
            var id=LanClientIdentity.GetOrCreate(DataRoot,settings);
            var request=new LanConnectRequest(1,settings.Server.ServerId,id,Environment.MachineName,Environment.MachineName,Version,settings.ViewingPreferences);
            using var response=await probe.PostAsJsonAsync("connect",request,timeout.Token);await Ensure(response);
            var result=await response.Content.ReadFromJsonAsync<LanConnectResult>(cancellationToken:timeout.Token)??throw new IOException("Empty Host connection response.");
            if(result.ProtocolVersion!=1||result.ServerId!=settings.Server.ServerId||result.ClientId!=id)throw new IOException("The Host returned a different Client identity. Your saved settings were kept.");
            settings=settings with{ClientId=result.ClientId,Server=settings.Server with{Capabilities=identity.Capabilities}};
        }else if(settings.ClientId is not null||string.IsNullOrEmpty(settings.ProtectedToken))
            throw new IOException("Update this Host to use automatic LAN connections. Your Client settings were kept.");
        var candidate=Configured(settings);
        try {
            var policy=await candidate.GetFromJsonAsync<RemotePolicy>("policy",timeout.Token)??throw new IOException("Client policy unavailable.");
            if(policy.ServerId!=settings.Server.ServerId||policy.ProtocolVersion!=1||settings.ClientId is not null&&policy.ClientId!=settings.ClientId)throw new IOException("The Host policy does not match this connection.");
            settings=settings with{ViewingPreferences=new(policy.KidMode,policy.Bedtime,policy.Start,policy.End)};
            Save(settings);var previous=remote;remote=candidate;candidate=null!;previous?.Dispose();
            closeTask=null;Settings=settings;Policy=policy;LastPolicyAt=DateTimeOffset.UtcNow;if(!Testing)Aux3Runtime.Get(DataRoot).SetKidMode(policy.KidMode);
            if(bridge is null)await StartBridge();
        }finally{candidate?.Dispose();}
    }
    public static async Task ReconnectAsync()
    {
        var saved=LoadSettings()??Settings??throw new IOException("Connect this Client to a Host first.");
        try{await ConnectAsync(saved);return;}catch(HttpRequestException ex)when(ex.StatusCode!=HttpStatusCode.Unauthorized){}catch(TaskCanceledException){}
        // Hostname fallback survives a DHCP address change even if broadcast discovery is blocked.
        try {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var ips=await Dns.GetHostAddressesAsync(saved.Server.ServerName,timeout.Token);
            foreach(var ip in ips.Where(ip=>ip.AddressFamily==AddressFamily.InterNetwork&&ip.ToString()!=saved.Server.Address).Take(3))
                try{await ConnectAsync(saved with{Server=saved.Server with{Address=ip.ToString()}});return;}
                catch(HttpRequestException ex)when(ex.StatusCode!=HttpStatusCode.Unauthorized){}catch(TaskCanceledException){}
        }catch(SocketException){}catch(OperationCanceledException){}
        var found=(await DiscoverAsync()).FirstOrDefault(s=>SameServer(s,saved.Server));
        if(found is null)throw new IOException("Your settings are saved. The Host is offline or unreachable. Retry, choose another Host, or connect manually.");
        await ConnectAsync(saved with{Server=found});
    }
    public static bool SameServer(ServerAdvertisement a,ServerAdvertisement b)=>a.ServerId==b.ServerId&&string.Equals(a.CertificateSha256,b.CertificateSha256,StringComparison.OrdinalIgnoreCase);
    public static async Task ReconnectAtAsync(ServerAdvertisement server)
    {
        var saved=Settings??LoadSettings()??throw new IOException("Connect this PC to a Host first.");
        if(!SameServer(server,saved.Server))throw new IOException("This is a different Host. Use Choose another Host to connect to it.");
        await ConnectAsync(saved with{Server=server});
    }
    public static async Task<T> GetAsync<T>(string route,CancellationToken ct=default){using var r=await remote!.GetAsync(route,ct);await Ensure(r);return (await r.Content.ReadFromJsonAsync<T>(cancellationToken:ct))??throw new IOException("Empty server response.");}
    public static async Task<RemotePolicy> HeartbeatAsync(){using var r=await remote!.PostAsJsonAsync("heartbeat",new{protocolVersion=1,appliedRevision=AppliedRevision,playbackState=PlaybackState,appVersion=Version,webRoute=Y2Kable.Core.ExternalStreamingSettings.Report(Path.Combine(DataRoot,"external-streaming.json"),Policy?.WebRoute),appliedWebOverride=Policy?.WebRoute,aux3=Testing?null:Aux3Runtime.Get(DataRoot).Announcement()});await Ensure(r);Policy=(await r.Content.ReadFromJsonAsync<RemotePolicy>())!;LastPolicyAt=DateTimeOffset.UtcNow;if(!Testing)Aux3Runtime.Get(DataRoot).SetKidMode(Policy.KidMode);
        var preferences=new LanViewingPreferences(Policy.KidMode,Policy.Bedtime,Policy.Start,Policy.End);
        if(Settings is {} settings&&settings.ViewingPreferences!=preferences){var updated=settings with{ViewingPreferences=preferences};Save(updated);Settings=updated;}
        if (!Testing && Settings is {} connected) ArchiveWarningReports.Flush(connected);
        return Policy;}
    static async Task Ensure(HttpResponseMessage r){if(r.IsSuccessStatusCode)return;string message="The server could not complete the request.",code="server_rejected";try{var j=await r.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>();message=j?["error"]?.GetValue<string>()??message;code=j?["code"]?.GetValue<string>()??code;}catch{}throw new ClientRequestFailure(code,message,r.StatusCode);}
    public static bool IsMediaId(string id)=>id.Length==64&&id.All(Uri.IsHexDigit);
    public static string MediaUrl(string id)=>IsMediaId(id)?Runtime.HouseholdServerUrl+"/media/"+id:throw new ArgumentException("Invalid media identity.");
    public static async Task<IReadOnlyList<OnDemandCatalogItem>> CatalogAsync(){try{return await GetAsync<OnDemandCatalogItem[]>("catalog");}catch(Exception ex){System.Windows.MessageBox.Show(ex.Message,"Library unavailable");return [];}}
    static async Task StartBridge()
    {
        var builder=WebApplication.CreateSlimBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");bridge=builder.Build();
        bridge.Run(async c=>{
            if(!IPAddress.IsLoopback(c.Connection.RemoteIpAddress!)||!IPAddress.TryParse(c.Request.Host.Host,out var host)||!IPAddress.IsLoopback(host)||c.Request.Headers.Origin.Count>0||c.Request.Headers.ContainsKey("Sec-Fetch-Site")||c.Request.Method is not ("GET" or "HEAD" or "DELETE")){c.Response.StatusCode=403;return;}
            var path=c.Request.Path.Value!;string route;
            if(path=="/api/channels")route="channels";
            else if(path.StartsWith("/media/")&&IsMediaId(path[7..]))route="media/"+path[7..];
            else if(path.StartsWith("/client/v1/streams/relay/"))route=path[11..];
            else route="relay?path="+Uri.EscapeDataString(path+c.Request.QueryString);
            try{
                using var request=new HttpRequestMessage(new HttpMethod(c.Request.Method),route);
                var agent=c.Request.Headers.UserAgent.ToString();
                request.Headers.Add("X-Y2Kable-Viewer",new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(Viewer+":"+agent))[..16]).ToString("N"));
                if(c.Request.Headers.Range.Count>0)request.Headers.TryAddWithoutValidation("Range",c.Request.Headers.Range.ToString());
                if(c.Request.Headers.IfRange.Count>0)request.Headers.TryAddWithoutValidation("If-Range",c.Request.Headers.IfRange.ToString());
                using var r=await remote!.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,c.RequestAborted);c.Response.StatusCode=(int)r.StatusCode;
                foreach(var key in new[]{"Content-Type","Content-Range","Accept-Ranges","ETag","Last-Modified","Cache-Control","X-Y2Kable-Delay-Seconds"})if(r.Content.Headers.TryGetValues(key,out var v)||r.Headers.TryGetValues(key,out v))c.Response.Headers[key]=v.ToArray();
                if(r.Content.Headers.ContentLength is {} length)c.Response.ContentLength=length;
                if(c.Request.Method!="HEAD")await r.Content.CopyToAsync(c.Response.Body,c.RequestAborted);
            }catch(OperationCanceledException){}catch(Exception){if(!c.Response.HasStarted)c.Response.StatusCode=503;else c.Abort();}
        });
        await bridge.StartAsync();var url=bridge.Urls.Single();var empty=Path.Combine(DataRoot,"No local library");
        Runtime=new(1,url,url,empty,empty,empty,Path.Combine(empty,"unused.exe"),Path.Combine(empty,"unused.ps1"),Environment.ProcessPath!,Path.Combine(empty,"unused-server.exe"));
    }
    public static Task CloseAsync()=>closeTask??=CloseCoreAsync();
    static async Task CloseCoreAsync(){try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));if(remote is not null)await remote.PostAsJsonAsync("disconnect",new{},timeout.Token);}catch{}if(bridge is not null){await bridge.StopAsync();await bridge.DisposeAsync();bridge=null;}remote?.Dispose();remote=null;}
}
