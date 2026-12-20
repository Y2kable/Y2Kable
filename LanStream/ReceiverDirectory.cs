using System.Net;
using System.Net.Http.Json;
namespace Y2Kable.LanStream;
public sealed class ReceiverDirectory {
 readonly SemaphoreSlim refresh=new(1);ServerAdvertisement[] hosts;long nextHostDiscovery;
 readonly Func<ServerAdvertisement[]>? savedClientHosts;
 public ServerAdvertisement[] Hosts=>hosts;
 public string Status {get;private set;}="Looking for Y2Kable receivers.";
 public ReceiverDirectory(ServerAdvertisement[]? hosts=null,Func<ServerAdvertisement[]>? savedClientHosts=null){this.hosts=hosts??[];this.savedClientHosts=savedClientHosts;}
 public async Task<ReceiverAdvertisement[]> Discover(CancellationToken token=default,ReceiverAdvertisement? preferred=null){
  await refresh.WaitAsync(token);try{
   var addresses=new List<IPAddress>();if(preferred is not null){
    if(IPAddress.TryParse(preferred.Address,out var saved)&&LanAddresses.Local(saved))addresses.Add(saved);
    try{using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(1500);addresses.AddRange((await Dns.GetHostAddressesAsync(preferred.ComputerName,deadline.Token)).Where(LanAddresses.Local));}catch(System.Net.Sockets.SocketException){}catch(OperationCanceledException)when(!token.IsCancellationRequested){}
   }
   async Task<ReceiverAdvertisement[]> Direct(){try{return await Wire.Discover(token,addresses);}catch(Exception ex)when(DiscoveryFailure(ex)&&!token.IsCancellationRequested){return [];}}
   var direct=Direct();
   async Task FindHosts(){
    if(Environment.TickCount64<nextHostDiscovery)return;
    try{
     // A connected Client already knows its Host, even when broadcasts are blocked.
     var known=savedClientHosts?.Invoke()??[];
     hosts=known.Concat(hosts).DistinctBy(h=>(h.ServerId,h.Address)).Take(20).ToArray();
     var found=await PairedHostAccess.DiscoverAsync(token);
     hosts=found.Concat(hosts).DistinctBy(h=>(h.ServerId,h.Address)).Take(20).ToArray();
    }catch(Exception ex)when(DiscoveryFailure(ex)&&!token.IsCancellationRequested){}
    finally{nextHostDiscovery=Environment.TickCount64+30000;}
   }
   await FindHosts();
   async Task<(ServerAdvertisement Host,bool Connected,ReceiverAdvertisement[] Rows)> Read(ServerAdvertisement host){try{
    if(!IPAddress.TryParse(host.Address,out var ip)||!LanAddresses.Local(ip))return(host,false,[]);
    using var client=PairedHostAccess.Pinned(host);using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(3000);
    // Saved Client advertisements may predate AUX 3. Ask the current Host directly.
    var rows=await client.GetFromJsonAsync<Aux3ReceiverInfo[]>("aux3/receivers",deadline.Token)??[];
    return(host,true,rows.Where(r=>r is not null&&r.Valid&&IPAddress.TryParse(r.Address,out var address)&&LanAddresses.Local(address)).Take(101).Select(ReceiverAdvertisement.From).ToArray());
   }catch(Exception ex)when(DiscoveryFailure(ex)&&!token.IsCancellationRequested){return(host,false,[]);}}
   var rosters=await Task.WhenAll(hosts.Select(Read));
   var result=rosters.SelectMany(r=>r.Rows).Concat(await direct).DistinctBy(r=>r.Id).OrderBy(r=>r.Name).ToArray();
   token.ThrowIfCancellationRequested();
   var connected=rosters.Where(r=>r.Connected).Select(r=>r.Host.ServerName).Distinct().ToArray();
   Status=result.Length>0?$"Found {result.Length} Y2Kable receiver(s).":connected.Length>0?
    "Connected to Host "+string.Join(", ",connected)+". No AUX 3 receivers are reporting. Open the updated Y2Kable Client on the receiving PC and check its Host connection.":
    hosts.Length>0?"Your saved Host's receiver list is unavailable. Checking the local network too. Make sure the Host is running and updated.":
    "No Host connection or receivers found. Sender will use this PC's saved Y2Kable Client connection automatically.";
   return result;
  }finally{refresh.Release();}
 }
 static bool DiscoveryFailure(Exception ex)=>ex is System.Net.Http.HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException or System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException or UnauthorizedAccessException or ArgumentException;
}
