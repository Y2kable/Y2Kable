using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Y2Kable.LanStream;

public sealed record Message(string Kind) {
 public string Id {get;init;}="";public string Name {get;init;}="";public string Challenge {get;init;}="";public string Proof {get;init;}="";public string Token {get;init;}="";public string Error {get;init;}="";
 public StreamProfile? Profile {get;init;}
 public bool Active {get;init;} public int Port {get;init;} public string Key {get;init;}="";public string Epoch {get;init;}="";
 public long Packets {get;init;} public long Dropped {get;init;}
}
public static class Wire {
 public const int DiscoveryPort=29903,ControlPort=29904,MaxMessage=16384;
 public static async Task Send(Stream stream,Message value,CancellationToken cancellation) {
  byte[] body=JsonSerializer.SerializeToUtf8Bytes(value,Store.Json);if(body.Length>MaxMessage)throw new IOException("Control message too large.");
  var length=new byte[4];BinaryPrimitives.WriteInt32BigEndian(length,body.Length);await stream.WriteAsync(length,cancellation);await stream.WriteAsync(body,cancellation);await stream.FlushAsync(cancellation);
 }
 public static async Task<Message> Read(Stream stream,CancellationToken cancellation) {
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(8));
  var header=new byte[4];await stream.ReadExactlyAsync(header,timeout.Token);int size=BinaryPrimitives.ReadInt32BigEndian(header);if(size is <2 or >MaxMessage)throw new IOException("Invalid control message length.");
  var body=new byte[size];await stream.ReadExactlyAsync(body,timeout.Token);var value=JsonSerializer.Deserialize<Message>(body,Store.Json)??throw new IOException("Invalid control message.");
  if(value.Kind is null||value.Id is null||value.Name is null||value.Challenge is null||value.Proof is null||value.Token is null||value.Key is null||value.Epoch is null||value.Error is null)throw new IOException("Invalid control message.");
  if(value.Kind=="error")throw new IOException(value.Error.Length<=200?value.Error:"The receiver refused this connection.");return value;
 }
 public static async Task<ReceiverAdvertisement[]> Discover(CancellationToken cancel=default,IEnumerable<IPAddress>? rememberedAddresses=null) {
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);timeout.CancelAfter(TimeSpan.FromSeconds(2));using var udp=new UdpClient(new IPEndPoint(IPAddress.Any,0)){EnableBroadcast=true};
  var nonce=Guid.NewGuid().ToString("N");var request=JsonSerializer.SerializeToUtf8Bytes(new{service="y2kable-aux3",version=1,nonce});var found=new Dictionary<string,ReceiverAdvertisement>();
  foreach(var address in LanAddresses.Broadcasts().Concat(rememberedAddresses??[]).Where(LanAddresses.Local).Distinct())try{await udp.SendAsync(request,new IPEndPoint(address,DiscoveryPort),timeout.Token);}catch(SocketException){}
  try{while(true){var packet=await udp.ReceiveAsync(timeout.Token);if(packet.Buffer.Length>2048||!LanAddresses.Local(packet.RemoteEndPoint.Address))continue;
   try{var ad=JsonSerializer.Deserialize<ReceiverAdvertisement>(packet.Buffer,Store.Json);if(ad is {Service:"y2kable-aux3",Version:1 or 2,Port:>0 and <=65535,Fingerprint.Length:64}&&ad.Nonce==nonce&&Guid.TryParse(ad.Id,out _)&&ad.Fingerprint.All(Uri.IsHexDigit))found[ad.Id]=ad with{Address=packet.RemoteEndPoint.Address.ToString()};}catch(JsonException){}
  }}catch(OperationCanceledException)when(!cancel.IsCancellationRequested){}
  return found.Values.OrderBy(a=>a.Name).ToArray();
 }
}
// One fresh key per receiving activation. A monotonically increasing sequence is
// the GCM nonce; dropping old packets avoids replay and avoids a reordering queue.
public sealed class MediaCipher:IDisposable {
 readonly AesGcm aes;ulong sent,received;public long Dropped {get;private set;}
 public MediaCipher(byte[] key){aes=new(key,16);}
 public byte[] Encrypt(ReadOnlySpan<byte> payload){if(payload.Length>1316)throw new ArgumentOutOfRangeException(nameof(payload));if(sent==ulong.MaxValue)throw new IOException("Renew the stream session.");var data=new byte[payload.Length+28];"Y2K3"u8.CopyTo(data);BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(4,8),++sent);aes.Encrypt(data.AsSpan(0,12),payload,data.AsSpan(12,payload.Length),data.AsSpan(12+payload.Length,16));return data;}
 public byte[]? Decrypt(ReadOnlySpan<byte> packet){if(packet.Length is <29 or >1344||!packet[..4].SequenceEqual("Y2K3"u8))return null;ulong seq=BinaryPrimitives.ReadUInt64BigEndian(packet.Slice(4,8));if(seq<=received)return null;var result=new byte[packet.Length-28];try{aes.Decrypt(packet[..12],packet.Slice(12,result.Length),packet[^16..],result);}catch(CryptographicException){return null;}if(received>0)Dropped+=(long)Math.Min((ulong)long.MaxValue,seq-received-1);received=seq;return result;}
 public void Dispose()=>aes.Dispose();
}
