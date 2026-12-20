using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Y2Kable.Core;
namespace Y2Kable;

public sealed record ServerAdvertisement(string Service,int ProtocolVersion,string ServerId,string ServerName,int ClientPort,string CertificateSha256,string[] Capabilities,string? Nonce=null)
{ public string Address {get;init;}="";public int PortalPort {get;init;}=9899;public override string ToString()=>ServerName+"  ("+Address+")"; }
public sealed record ConnectionSettings(ServerAdvertisement Server,string ProtectedToken,bool DirectPlay=true)
{
    // Public, stable PC identity for policy and presence; not an authorization secret.
    public string? ClientId {get;init;}
    public LanViewingPreferences? ViewingPreferences {get;init;}
}
public sealed record LanViewingPreferences(bool KidMode,bool Bedtime,string Start,string End);
public sealed record LanConnectRequest(int ProtocolVersion,string ServerId,string ClientId,string Name,string ComputerName,string AppVersion,LanViewingPreferences? ViewingPreferences=null);
public sealed record LanConnectResult(int ProtocolVersion,string ServerId,string ClientId,string ProfileId);

// Shared saved-pairing access. Does not start a viewer, playback bridge or service.
public static class PairedHostAccess
{
    public static ConnectionSettings? LoadSettings(string dataRoot)
    {
        Exception? failure=null;
        foreach(var path in new[]{Path.Combine(dataRoot,"connection.json"),Path.Combine(dataRoot,"connection.json")+".bak"})
        {
            if(!File.Exists(path))continue;
            try {
                var saved=JsonSerializer.Deserialize<ConnectionSettings>(File.ReadAllText(path))??throw new InvalidDataException("Empty connection settings.");
                using var validation=Configured(saved);
                var preferences=SavedConnectionPreferences.ReadFor(dataRoot,saved.Server.ServerId);
                return saved with {DirectPlay=preferences.DirectPlay??saved.DirectPlay,Server=saved.Server with {Address=preferences.Address??saved.Server.Address}};
            } catch(Exception ex) when(ex is IOException or JsonException or CryptographicException or FormatException or ArgumentException){failure=ex;}
        }
        if(failure is not null)throw new IOException("Your saved connection could not be read for this Windows user. The files were preserved; open Connection settings to retry. No files were reset.",failure);
        return null;
    }
    public static HttpClient Configured(ConnectionSettings settings,string? viewer=null)
    {
        if(settings.ClientId is null)return Pinned(settings.Server,Unprotect(settings.ProtectedToken),viewer);
        if(!Guid.TryParseExact(settings.ClientId,"N",out _))throw new InvalidDataException("Saved Client identity is invalid. Your settings were preserved.");
        var http=Pinned(settings.Server,viewer:viewer);
        http.DefaultRequestHeaders.Add("X-Y2Kable-Client",settings.ClientId);
        return http;
    }
    public static HttpClient Pinned(ServerAdvertisement server,string? token=null,string? viewer=null)
    {
        if(server.Service!="y2kable"||server.ProtocolVersion!=1||server.ClientPort is <1 or >65535||server.CertificateSha256 is not {Length:64}||!server.CertificateSha256.All(Uri.IsHexDigit)||string.IsNullOrWhiteSpace(server.ServerId)||server.Capabilities is null||!IPAddress.TryParse(server.Address,out _))throw new InvalidDataException("Invalid server advertisement.");
        var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert is not null&&Convert.ToHexString(SHA256.HashData(cert.RawData)).Equals(server.CertificateSha256,StringComparison.OrdinalIgnoreCase)}){BaseAddress=new($"https://{server.Address}:{server.ClientPort}/client/v1/"),Timeout=TimeSpan.FromSeconds(40)};
        if(token is not null)client.DefaultRequestHeaders.Authorization=new("Bearer",token);
        client.DefaultRequestHeaders.Add("X-Y2Kable-Protocol","1");if(viewer is not null)client.DefaultRequestHeaders.Add("X-Y2Kable-Viewer",viewer);return client;
    }
    static byte[] Entropy=>Encoding.UTF8.GetBytes("Y2Kable.Client.connection.v1");
    public static string Protect(string token)=>Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token),Entropy,DataProtectionScope.CurrentUser));
    public static string Unprotect(string token)=>Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(token),Entropy,DataProtectionScope.CurrentUser));
    public static async Task<IReadOnlyList<ServerAdvertisement>> DiscoverAsync(CancellationToken cancellationToken=default,int discoveryPort=9897)
    {
        var nonce=Guid.NewGuid().ToString("N");var bytes=JsonSerializer.SerializeToUtf8Bytes(new{service="y2kable",protocolVersion=1,nonce});
        var endpoints=new List<(IPAddress Local,IPAddress Broadcast)>{(IPAddress.Loopback,IPAddress.Loopback)};
        foreach(var n in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Tunnel))
        foreach(var a in n.GetIPProperties().UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.IsLoopback(a.Address))) {
            var ip=a.Address.GetAddressBytes();var mask=a.IPv4Mask.GetAddressBytes();
            if(mask.All(b=>b==255))continue;
            endpoints.Add((a.Address,new IPAddress(ip.Select((b,i)=>(byte)(b|~mask[i])).ToArray())));
        }
        async Task<List<ServerAdvertisement>> Probe(IPAddress local,IPAddress broadcast)
        {
            var found=new List<ServerAdvertisement>();
            try {
                using var udp=new UdpClient(new IPEndPoint(local,0));udp.EnableBroadcast=true;
                // Bind each request to its actual adapter, including with an active VPN.
                for(int attempt=0;attempt<2;attempt++) {
                    cancellationToken.ThrowIfCancellationRequested();
                    await udp.SendAsync(bytes,new IPEndPoint(broadcast,discoveryPort));
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(1600);
                    while(!timeout.IsCancellationRequested)try {
                        var reply=await udp.ReceiveAsync(timeout.Token);if(reply.Buffer.Length>4096)continue;
                        var s=JsonSerializer.Deserialize<ServerAdvertisement>(reply.Buffer,new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        if(s is {Service:"y2kable",ProtocolVersion:1}&&s.Nonce==nonce&& !string.IsNullOrEmpty(s.ServerId))found.Add(s with{Address=reply.RemoteEndPoint.Address.ToString()});
                    }catch(OperationCanceledException){break;}catch(JsonException){}
                }
            }catch(SocketException){}
            return found;
        }
        var replies=await Task.WhenAll(endpoints.Distinct().Select(e=>Probe(e.Local,e.Broadcast)));
        return replies.SelectMany(x=>x).OrderBy(s=>IPAddress.IsLoopback(IPAddress.Parse(s.Address))).DistinctBy(s=>s.ServerId).ToArray();
    }
}
