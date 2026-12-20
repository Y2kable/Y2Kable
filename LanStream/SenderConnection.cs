using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Y2Kable.LanStream;

public sealed class SenderConnection:IDisposable {
 readonly TcpClient client;readonly SslStream stream;public ReceiverAdvertisement Receiver {get;}
 SenderConnection(TcpClient client,SslStream stream,ReceiverAdvertisement receiver){this.client=client;this.stream=stream;Receiver=receiver;}
 static async Task<(SenderConnection Connection,Message Hello)> Open(ReceiverAdvertisement receiver,CancellationToken token){
  if(!IPAddress.TryParse(receiver.Address,out var ip)||!LanAddresses.Local(ip)||receiver.Port is <1 or >65535||receiver.Fingerprint.Length!=64)throw new IOException("Choose a receiver on the local network.");
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(8));token=deadline.Token;
  var tcp=new TcpClient{NoDelay=true};SslStream? ssl=null;try{await tcp.ConnectAsync(ip,receiver.Port,token);
   ssl=new SslStream(tcp.GetStream(),false,(_,cert,_,_)=>{if(cert is null)return false;using var copy=new X509Certificate2(cert);return Store.Equal(Store.Fingerprint(copy),receiver.Fingerprint);});
   await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="Y2Kable AUX 3",EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13},token);
   var hello=await Wire.Read(ssl,token);if(hello.Kind!="hello"||hello.Id!=receiver.Id||hello.Challenge.Length!=64)throw new IOException("Waiting for the selected receiver to return.");
   return(new(tcp,ssl,receiver),hello);
  }catch{ssl?.Dispose();tcp.Dispose();throw;}
 }
 public static async Task<SenderConnection> Connect(ReceiverAdvertisement receiver,string id,StreamProfile profile,CancellationToken token){
  if(receiver.Version<2)throw new IOException("Update this receiver to use automatic AUX 3 connections.");
  profile.Validate();var(c,_)=await Open(receiver,token);try{await Wire.Send(c.stream,new("connect"){Id=id,Name=Environment.MachineName},token);if((await Wire.Read(c.stream,token)).Kind!="connected")throw new IOException("Receiver is not ready.");await c.Prepare(profile,token);return c;}catch{c.Dispose();throw;}}
 public async Task<Message> Prepare(StreamProfile profile,CancellationToken token){profile.Validate();await Wire.Send(stream,new("prepare"){Profile=profile},token);return LastStatus=await Wire.Read(stream,token);}
 public Message LastStatus {get;private set;}=new("status");
 public async Task<Message> Poll(CancellationToken token){await Wire.Send(stream,new("status"),token);return LastStatus=await Wire.Read(stream,token);}
 public void Dispose(){stream.Dispose();client.Dispose();}
}
