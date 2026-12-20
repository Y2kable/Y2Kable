using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Y2Kable.LanStream;

public sealed record ReceiverOptions(bool Enabled=true,string FriendlyName="",bool HideInKidMode=false) {
 public static ReceiverOptions Load(string root)=>Store.Read(Path.Combine(root,"aux3-options.json"),new ReceiverOptions()) with{Enabled=true};
 public void Save(string root)=>Store.Write(Path.Combine(root,"aux3-options.json"),this with{FriendlyName=FriendlyName.Trim()[..Math.Min(80,FriendlyName.Trim().Length)]});
}
public sealed record ReceiverIdentity(string Id,string ProtectedCertificate) {
 public static ReceiverIdentity Load(string root) {
  var path=Path.Combine(root,"aux3-identity.json");if(File.Exists(path))return Store.Read<ReceiverIdentity>(path);
  using var rsa=RSA.Create(2048);var request=new CertificateRequest("CN=Y2Kable AUX 3",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
  request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
  using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(20));
  var result=new ReceiverIdentity(Guid.NewGuid().ToString("N"),PairedHostAccess.Protect(Convert.ToBase64String(cert.Export(X509ContentType.Pfx))));Store.Write(path,result);return result;
 }
 public X509Certificate2 Certificate()=>X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(PairedHostAccess.Unprotect(ProtectedCertificate)),null,X509KeyStorageFlags.UserKeySet);
}
public sealed record ReceiverAdvertisement(string Service,int Version,string Id,string Name,string ComputerName,int Port,string Fingerprint,string Status,string Nonce) {
 public string Address {get;init;}="";
 public string HouseholdId {get;init;}="";
 public bool Online {get;init;}=true;
 public Aux3ReceiverInfo Info()=>new(Id,Name,ComputerName,Address,Port,Fingerprint,Status,Version){HouseholdId=HouseholdId};
 public static ReceiverAdvertisement From(Aux3ReceiverInfo i)=>new("y2kable-aux3",i.Version,i.Id,i.Name,i.ComputerName,i.Port,i.Fingerprint,i.Status,""){Address=i.Address,HouseholdId=i.HouseholdId};
 public override string ToString()=>Name+" ("+ComputerName+") Â· "+Status;
}
public sealed record ReceiverPair(ReceiverAdvertisement Receiver,string ProtectedToken);
public sealed record StreamProfile(string Name="Gaming PC",string Mode="Application",string SourceId="",string SourceName="",string ReceiverId="",int Width=640,int Height=480,int Fps=60,bool Audio=true,string Encoder="Auto") {
 public bool Crop43 {get;init;}
 public int ContentWidth {get;init;}
 public int ContentHeight {get;init;}
 public void Validate(){if((ContentWidth!=0||ContentHeight!=0)&&(ContentWidth<2||ContentHeight<2||ContentWidth>Width||ContentHeight>Height))throw new IOException("Invalid stream content dimensions.");if(Name is null||Name.Length is <1 or >80||Width is <160 or >1920||Height is <120 or >1080||Width%2!=0||Height%2!=0||Fps is not(30 or 60)||Mode is not("Application" or "Display"))throw new IOException("Choose a valid source and a supported stream size.");}
}
public sealed record SenderPicturePreference(string Mode,string SourceId,string SourceName,bool Crop43);
public sealed record SenderSettings(string Id,ReceiverPair[] Receivers,StreamProfile[] Profiles) {
 public ReceiverAdvertisement? PreferredReceiver {get;init;}
 public StreamProfile? LastProfile {get;init;}
 public bool ResumeRequested {get;init;}
 public SenderPicturePreference[] PicturePreferences {get;init;}=[];
 public ServerAdvertisement[] Hosts {get;init;}=[];

 public static SenderSettings Load(string root) {
  var path=Path.Combine(root,"sender.json");if(File.Exists(path))return Store.Read<SenderSettings>(path);
  var result=new SenderSettings(Guid.NewGuid().ToString("N"),[],[]);Store.Write(path,result);return result;
 }
 public void Save(string root)=>Store.Write(Path.Combine(root,"sender.json"),this);
}
public static class Store {
 public static readonly JsonSerializerOptions Json=new(){PropertyNameCaseInsensitive=true,WriteIndented=true};
 public static T Read<T>(string path)=>JsonSerializer.Deserialize<T>(File.ReadAllText(path),Json)??throw new IOException("Empty AUX 3 settings.");
 public static T Read<T>(string path,T fallback)=>File.Exists(path)?Read<T>(path):fallback;
 public static void Write<T>(string path,T value){Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{File.WriteAllText(temp,JsonSerializer.Serialize(value,Json));File.Move(temp,path,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
 public static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
 public static string Fingerprint(X509Certificate2 cert)=>Convert.ToHexString(SHA256.HashData(cert.RawData));
 public static string Proof(string key,string challenge,string fingerprint,string id)=>Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.UTF8.GetBytes(challenge+"\n"+fingerprint+"\n"+id)));
 public static bool Equal(string a,string b)=>a.Length==b.Length&&CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a),Encoding.UTF8.GetBytes(b));
}
public static class LanAddresses {
 public static IEnumerable<(IPAddress Address,IPAddress Mask)> Interfaces()=>NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Tunnel).SelectMany(n=>n.GetIPProperties().UnicastAddresses).Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork).Select(a=>(a.Address,a.IPv4Mask));
 public static bool Local(IPAddress address) {
  if(IPAddress.IsLoopback(address))return true;if(address.AddressFamily!=AddressFamily.InterNetwork)return false;var b=address.GetAddressBytes();
  if(!(b[0]==10||b[0]==192&&b[1]==168||b[0]==172&&b[1] is >=16 and <=31||b[0]==169&&b[1]==254))return false;
  return Interfaces().Any(a=>{var ip=a.Address.GetAddressBytes();var mask=a.Mask.GetAddressBytes();return Enumerable.Range(0,4).All(i=>(b[i]&mask[i])==(ip[i]&mask[i]));});
 }
 public static IEnumerable<IPAddress> Broadcasts()=>Interfaces().Where(a=>!IPAddress.IsLoopback(a.Address)).Select(a=>new IPAddress(a.Address.GetAddressBytes().Zip(a.Mask.GetAddressBytes(),(ip,mask)=>(byte)(ip|~mask)).ToArray())).Append(IPAddress.Loopback).Distinct();
}
