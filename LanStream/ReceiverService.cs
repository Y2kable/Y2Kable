using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;

namespace Y2Kable.LanStream;

public sealed record ReceiverStatus(string State,string Detail,string StreamName="",int Width=0,int Height=0,int Fps=0,bool Audio=false,long Packets=0,long Dropped=0,DateTimeOffset? LastPacket=null,string SessionId="",int ContentWidth=0,int ContentHeight=0);

public sealed class ReceiverService:IDisposable {
 readonly string root;readonly bool loopbackOnly;readonly CancellationTokenSource lifetime=new();readonly object gate=new();readonly SemaphoreSlim slots=new(4);
 readonly List<Task> connections=[];Task? running;ReceiverOptions options=new();ReceiverIdentity? identity;Session? session;Activation? activation;int playbackPort;bool viewing;bool kidMode;string fingerprint="";
 public ReceiverStatus Status {get;private set;}=new("Starting","Starting AUX 3 receiver…");
 public event Action? Changed;
 public string Root=>root;
 public ReceiverService(string root,bool loopbackOnly=false){this.loopbackOnly=loopbackOnly;this.root=root;options=ReceiverOptions.Load(root);kidMode=Store.Read(Path.Combine(root,"aux3-kid-mode.json"),false);}
 public bool IsHidden {get{lock(gate)return options.HideInKidMode&&kidMode;}}
 public void SetKidMode(bool enabled){lock(gate){if(kidMode!=enabled){kidMode=enabled;try{Store.Write(Path.Combine(root,"aux3-kid-mode.json"),enabled);}catch(IOException){}catch(UnauthorizedAccessException){}}UpdateActivation();RefreshStatus();}Notify();}
 public Aux3ReceiverInfo? Announcement(){lock(gate){if(identity is null||fingerprint.Length!=64||Status.State=="Unavailable")return null;return new(identity.Id,string.IsNullOrWhiteSpace(options.FriendlyName)?Environment.MachineName:options.FriendlyName,Environment.MachineName,"",Wire.ControlPort,fingerprint,IsHidden?"Hidden in Kid Mode":session is null?"Available":"Busy");}}

 public void Start(){running??=Task.Run(Run);}
 public void SetViewing(bool active,int localPlaybackPort=0){lock(gate){viewing=active;playbackPort=localPlaybackPort;activation?.Dispose();activation=null;UpdateActivation();RefreshStatus();}Notify();}
 void UpdateActivation(){if(IsHidden){activation?.Dispose();activation=null;return;}if(viewing&&playbackPort>0&&options.Enabled&&session is not null&&activation is null)activation=new Activation(session.Address,playbackPort,lifetime.Token);}
 void Notify(){try{Changed?.Invoke();}catch{} }
 async Task Run(){while(!lifetime.IsCancellationRequested){try{
   options=ReceiverOptions.Load(root);
   if(!options.Enabled){Status=new("Starting","Starting AUX 3 receiver…");WriteStatus();await Task.Delay(1000,lifetime.Token);continue;}
   identity=ReceiverIdentity.Load(root);using var certificate=identity.Certificate();fingerprint=Store.Fingerprint(certificate);using var enabled=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
   var listener=new TcpListener(loopbackOnly?IPAddress.Loopback:IPAddress.Any,Wire.ControlPort);using var discovery=new UdpClient(new IPEndPoint(loopbackOnly?IPAddress.Loopback:IPAddress.Any,Wire.DiscoveryPort));listener.Start(4);
   var accept=Accept(listener,certificate,enabled.Token);var ads=Advertise(discovery,Store.Fingerprint(certificate),enabled.Token);
   try{while(!lifetime.IsCancellationRequested){lock(gate){options=ReceiverOptions.Load(root);UpdateActivation();RefreshStatus();}WriteStatus();Notify();await Task.Delay(500,lifetime.Token);
   }}finally{enabled.Cancel();listener.Stop();discovery.Close();lock(gate){activation?.Dispose();activation=null;session=null;}try{await Task.WhenAll(accept,ads);}catch(OperationCanceledException){}catch(SocketException){}catch(ObjectDisposedException){}}
  }catch(Exception ex)when(ex is IOException or SocketException or CryptographicException or JsonException or UnauthorizedAccessException or OperationCanceledException){
   if(lifetime.IsCancellationRequested)break;Status=new("Unavailable","AUX 3: "+ex.Message);WriteStatus();Notify();try{await Task.Delay(3000,lifetime.Token);}catch(OperationCanceledException){}
  }} }
 void RefreshStatus(){if(!options.Enabled){Status=new("Starting","Starting AUX 3 receiver…");return;}var a=activation;var p=session?.Profile;
     Status=p is null?new("Waiting","Ready. Choose this PC in Stream Sender."):new(a is null?"Prepared":a.LastPacket is {} last&&DateTimeOffset.UtcNow-last<TimeSpan.FromSeconds(3)?"Receiving":"Waiting",a is null?"Stream ready. Select AUX 3 to watch.":a.LastPacket is {} received&&DateTimeOffset.UtcNow-received<TimeSpan.FromSeconds(3)?"Receiving "+p.Name+" Â· "+p.Width+" Ã— "+p.Height+" Â· "+p.Fps+" FPS target":"AUX 3 selected. Waiting for video.",p.Name,p.Width,p.Height,p.Fps,p.Audio,a?.Packets??0,a?.Dropped??0,a?.LastPacket,session?.Generation??"",p.ContentWidth,p.ContentHeight);
    }
 void WriteStatus(){try{Store.Write(Path.Combine(root,"aux3-status.json"),new{Updated=DateTimeOffset.UtcNow,Status,Receiver=Announcement()});}catch(IOException){}catch(UnauthorizedAccessException){} }
 async Task Accept(TcpListener listener,System.Security.Cryptography.X509Certificates.X509Certificate2 cert,CancellationToken token){try{while(!token.IsCancellationRequested){var client=await listener.AcceptTcpClientAsync(token);if(!LanAddresses.Local(((IPEndPoint)client.Client.RemoteEndPoint!).Address)||!slots.Wait(0)){client.Dispose();continue;}var task=Handle(client,cert,token);lock(connections){connections.RemoveAll(t=>t.IsCompleted);connections.Add(task);}}}catch(SocketException)when(token.IsCancellationRequested){} }
 async Task Advertise(UdpClient udp,string fingerprint,CancellationToken token){int replies=0;long second=0;while(!token.IsCancellationRequested){var packet=await udp.ReceiveAsync(token);if(packet.Buffer.Length>512||!LanAddresses.Local(packet.RemoteEndPoint.Address))continue;long now=Environment.TickCount64/1000;if(now!=second){second=now;replies=0;}if(replies>=10)continue;
   try{using var doc=JsonDocument.Parse(packet.Buffer);var q=doc.RootElement;if(q.GetProperty("service").GetString()!="y2kable-aux3"||q.GetProperty("version").GetInt32() is not (1 or 2))continue;var nonce=q.GetProperty("nonce").GetString();if(nonce is null||nonce.Length!=32||!nonce.All(Uri.IsHexDigit))continue;
    string name=string.IsNullOrWhiteSpace(options.FriendlyName)?Environment.MachineName:options.FriendlyName;
    var ad=new ReceiverAdvertisement("y2kable-aux3",2,identity!.Id,name,Environment.MachineName,Wire.ControlPort,fingerprint,IsHidden?"Hidden in Kid Mode":session is null?"Available":"Busy",nonce);replies++;await udp.SendAsync(JsonSerializer.SerializeToUtf8Bytes(ad,Store.Json),packet.RemoteEndPoint,token);
   }catch(Exception ex)when(ex is JsonException or InvalidOperationException or KeyNotFoundException){}
  }}
 async Task Handle(TcpClient client,System.Security.Cryptography.X509Certificates.X509Certificate2 cert,CancellationToken stopping){Session? owned=null;SslStream? ssl=null;using var ownedClient=client;using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stopping);timeout.CancelAfter(TimeSpan.FromSeconds(8));
  try{client.NoDelay=true;ssl=new SslStream(client.GetStream(),false);await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=cert,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13},timeout.Token);
   string challenge=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),fingerprint=Store.Fingerprint(cert);
   await Wire.Send(ssl,new("hello"){Id=identity!.Id,Challenge=challenge},timeout.Token);var request=await Wire.Read(ssl,timeout.Token);
   if(!Guid.TryParse(request.Id,out _)||request.Name.Length>80)throw new IOException("Invalid sender identity.");
   if(request.Kind!="connect")throw new IOException("Update Stream Sender to use automatic AUX 3 connections.");
   string authenticatedId=request.Id;await Wire.Send(ssl,new("connected"){Id=identity.Id},timeout.Token);timeout.CancelAfter(Timeout.InfiniteTimeSpan);
   while(!stopping.IsCancellationRequested){request=await Wire.Read(ssl,stopping);
    if(request.Kind=="prepare"){
     request.Profile?.Validate();if(request.Profile is null)throw new IOException("Missing stream information.");
     lock(gate){if(session is not null&&session!=owned)throw new IOException("Receiver is busy with another sender.");activation?.Dispose();activation=null;playbackPort=0;owned=session=new Session(authenticatedId,request.Profile,((IPEndPoint)client.Client.RemoteEndPoint!).Address,Guid.NewGuid().ToString("N"));UpdateActivation();RefreshStatus();}
    }else if(request.Kind=="stop")return;else if(request.Kind!="status")throw new IOException("Unknown stream command.");
    Message response;lock(gate){var a=owned is not null&&ReferenceEquals(owned,session)?activation:null;response=new("status"){Active=a is not null,Port=a?.Port??0,Key=a?.Key??"",Epoch=a?.Epoch??"",Packets=a?.Packets??0,Dropped=a?.Dropped??0};}await Wire.Send(ssl,response,stopping);
   }
  }catch(Exception ex)when(ex is IOException or SocketException or AuthenticationException or OperationCanceledException or JsonException or CryptographicException or UnauthorizedAccessException){if(ssl?.IsAuthenticated==true&&!stopping.IsCancellationRequested){try{using var replyTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(1));string reason=ex.Message=="Receiver is busy with another sender."?ex.Message:"Connection interrupted. Waiting for this receiver to become available.";await Wire.Send(ssl,new("error"){Error=reason},replyTimeout.Token);}catch(Exception replyError)when(replyError is IOException or OperationCanceledException or ObjectDisposedException){}}
   // Connection loss releases only this sender's lease.
  }
  finally{ssl?.Dispose();lock(gate){if(owned is not null&&ReferenceEquals(session,owned)){activation?.Dispose();activation=null;session=null;RefreshStatus();}}slots.Release();Notify();}
 }
 public void Dispose(){lifetime.Cancel();lock(gate){activation?.Dispose();activation=null;} }
 sealed record Session(string Id,StreamProfile Profile,IPAddress Address,string Generation);
 sealed class Activation:IDisposable {
  readonly UdpClient input=new(new IPEndPoint(IPAddress.Any,0)),output=new(AddressFamily.InterNetwork);readonly CancellationTokenSource stop;readonly byte[] key=RandomNumberGenerator.GetBytes(32);
  public int Port=>((IPEndPoint)input.Client.LocalEndPoint!).Port;public string Key=>Convert.ToBase64String(key);public string Epoch {get;}=Guid.NewGuid().ToString("N");
  public long Packets, Dropped;long lastPacketTicks;public DateTimeOffset? LastPacket {get{long ticks=Interlocked.Read(ref lastPacketTicks);return ticks==0?null:new DateTimeOffset(ticks,TimeSpan.Zero);}}
  public Activation(IPAddress sender,int localPort,CancellationToken token){stop=CancellationTokenSource.CreateLinkedTokenSource(token);input.Client.ReceiveBufferSize=262144;_ = Read(sender,localPort);}
  async Task Read(IPAddress sender,int localPort){using var cipher=new MediaCipher(key);try{while(true){var packet=await input.ReceiveAsync(stop.Token);if(!packet.RemoteEndPoint.Address.Equals(sender))continue;var data=cipher.Decrypt(packet.Buffer);if(data is null)continue;Packets++;Dropped=cipher.Dropped;Interlocked.Exchange(ref lastPacketTicks,DateTimeOffset.UtcNow.Ticks);await output.SendAsync(data,new IPEndPoint(IPAddress.Loopback,localPort),stop.Token);}}catch(Exception ex)when(ex is OperationCanceledException or ObjectDisposedException or SocketException){}finally{output.Dispose();}}
  public void Dispose(){stop.Cancel();input.Dispose();}
 }
}
