using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
namespace Y2Kable.Server;

// Small request/reply discovery on the local subnet; clients use the reply's source IP.
public sealed class LanDiscovery(int port,Func<string,object> describe,bool loopbackOnly) : BackgroundService
{
    public int BoundPort {get;private set;}
    public string Status {get;private set;}="Starting";
    private readonly Queue<DateTimeOffset> requests=[];
    public static bool LocalAddress(IPAddress address)
    {
        if(IPAddress.IsLoopback(address))return true;
        if(address.AddressFamily!=AddressFamily.InterNetwork)return false;
        var bytes=address.GetAddressBytes();
        if(!(bytes[0]==10 || bytes[0]==192&&bytes[1]==168 || bytes[0]==172&&bytes[1] is >=16 and <=31 || bytes[0]==169&&bytes[1]==254))return false;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Tunnel))
        foreach(var unicast in nic.GetIPProperties().UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork))
        {
            var local=unicast.Address.GetAddressBytes();var mask=unicast.IPv4Mask.GetAddressBytes();
            if(Enumerable.Range(0,4).All(i=>(local[i]&mask[i])==(bytes[i]&mask[i])))return true;
        }
        return false;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while(!stoppingToken.IsCancellationRequested)
        {
        try
        {
            using var udp=new UdpClient(new IPEndPoint(loopbackOnly?IPAddress.Loopback:IPAddress.Any,port));
            BoundPort=((IPEndPoint)udp.Client.LocalEndPoint!).Port;Status="Listening";
            while(!stoppingToken.IsCancellationRequested)
            {
                var packet=await udp.ReceiveAsync(stoppingToken);
                if(packet.Buffer.Length>512||!LocalAddress(packet.RemoteEndPoint.Address))continue;
                var now=DateTimeOffset.UtcNow;while(requests.TryPeek(out var previous)&&now-previous>TimeSpan.FromSeconds(1))requests.Dequeue();
                if(requests.Count>=10)continue;
                try
                {
                    using var json=JsonDocument.Parse(packet.Buffer);var r=json.RootElement;
                    if(!r.TryGetProperty("service",out var service)||service.GetString()!="y2kable"||!r.TryGetProperty("protocolVersion",out var v)||!v.TryGetInt32(out var version)||version!=1||
                        !r.TryGetProperty("nonce",out var n)||n.ValueKind!=JsonValueKind.String)continue;
                    var nonce=n.GetString();if(nonce is null||nonce.Length!=32||!nonce.All(Uri.IsHexDigit))continue;
                    requests.Enqueue(now);
                    var response=JsonSerializer.SerializeToUtf8Bytes(describe(nonce),new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    await udp.SendAsync(response,packet.RemoteEndPoint,stoppingToken);
                }
                catch(JsonException){}catch(InvalidOperationException){}
            }
        }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){}
        catch(SocketException ex){Status="Retrying: "+ex.SocketErrorCode;}
        finally{if(Status=="Listening")Status="Stopped";}
        try { await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken); }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
        }
    }
}
