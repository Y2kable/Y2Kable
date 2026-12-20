using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Y2Kable.AdminTools;
namespace Y2Kable.Server;

public sealed record PairedClient(string Id,string ProfileId,string Name,string ComputerName,string TokenHash,DateTimeOffset PairedAt,DateTimeOffset? RevokedAt=null,string? EnrollmentId=null,string? EnrollmentProofHash=null,DateTimeOffset? RecoveryUntil=null,string? LastWebRoute=null,string? LastWebOverride=null);
public sealed record ClientPresence(DateTimeOffset SeenAt,string? AppliedRevision,string PlaybackState,string AppVersion,Aux3ReceiverInfo? Aux3=null);
public sealed record PairClientRequest(int ProtocolVersion,string ServerId,string Code,string Name,string ComputerName,string AppVersion,string? EnrollmentId=null,string? EnrollmentKey=null);
public sealed record ClientHeartbeat(int ProtocolVersion,string? AppliedRevision,string PlaybackState,string AppVersion,Aux3ReceiverInfo? Aux3=null,string? WebRoute=null,string? AppliedWebOverride=null);
public sealed record PairingGrant(string Code,DateTimeOffset ExpiresAt,bool KidMode,string? ExistingProfileId,string Id);
public sealed class PairingRejected(string code,string message):UnauthorizedAccessException(message){public string Code{get;}=code;}
public sealed record PairingResult(string ServerId,string ClientId,string ProfileId,string Token,int ProtocolVersion);

public sealed class ClientConnections
{
    public const int ProtocolVersion=1;
    private readonly object gate=new();
    private readonly FamilySettingsStore family;
    private readonly HouseholdServerIdentity identity;
    private readonly string path;
    private List<PairedClient> devices;
    private readonly Dictionary<string,ClientPresence> presence=[];
    private PairingGrant? grant;private int attempts;
    private readonly Func<DateTimeOffset> clock;
    public ClientConnections(FamilySettingsStore family,HouseholdServerIdentity identity,string folder,Func<DateTimeOffset>? clock=null)
    {
        this.family=family;this.identity=identity;this.clock=clock??(()=>DateTimeOffset.UtcNow);
        Directory.CreateDirectory(folder);path=Path.Combine(folder,"clients.json");
        devices=File.Exists(path)?JsonSerializer.Deserialize<List<PairedClient>>(File.ReadAllText(path))??throw new InvalidDataException("Client identities are unavailable."):[];
        if(devices.Any(d=>!Guid.TryParse(d.Id,out _)||d.TokenHash is null||d.TokenHash.Length!=64||!d.TokenHash.All(Uri.IsHexDigit))||devices.Select(d=>d.Id).Distinct().Count()!=devices.Count)
            throw new InvalidDataException("Client identity file is invalid; it was preserved.");
    }
    private void Save()
    {
        var temp=path+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(devices,new JsonSerializerOptions{WriteIndented=true}));
        if(File.Exists(path))File.Replace(temp,path,path+".bak");else File.Move(temp,path);
    }
    private static string Limited(string? value,string field,int max=100)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>max||value.Any(char.IsControl))throw new ArgumentException($"Invalid {field}.");
        return value.Trim();
    }
    public PairingGrant OpenPairing(bool kidMode,string? profileId)
    {
        lock(gate)
        {
            var settings=family.Load();
            if(settings.Pin is null)throw new InvalidOperationException("Set the household PIN before pairing a client.");
            if(profileId is not null && (profileId==identity.ProfileId||!settings.Clients.Any(c=>c.Id==profileId)))throw new ArgumentException("Select an existing client profile, never the server PC.");
            if(profileId is not null && devices.Any(d=>d.ProfileId==profileId&&d.RevokedAt is null))throw new InvalidOperationException("That profile already has a paired client. Disconnect it first.");
            attempts=0;return grant=new(RandomNumberGenerator.GetInt32(1_000_000).ToString("D6"),clock().AddMinutes(15),kidMode,profileId,Guid.NewGuid().ToString("N"));
        }
    }
    public void CancelPairing(string? id){lock(gate){if(id is not null&&grant?.Id==id)grant=null;}}
    public object PairingStatus(){lock(gate)return new{active=grant is not null&&grant.ExpiresAt>clock()&&attempts<8,expiresAt=grant?.ExpiresAt,id=grant?.Id,serverTime=clock(),attemptsRemaining=Math.Max(0,8-attempts)};}
    public PairingResult Pair(PairClientRequest request)
    {
        lock(gate)
        {
            if(request.ProtocolVersion!=ProtocolVersion)throw new InvalidOperationException("Unsupported client protocol. Update the client before pairing.");
            if(request.ServerId!=identity.InstallationId)throw new ArgumentException("This is a different Y2Kable server.");
            byte[]? proof=null;
            if(request.EnrollmentId is not null || request.EnrollmentKey is not null){
                if(!Guid.TryParseExact(request.EnrollmentId,"N",out _)||request.EnrollmentKey?.Length!=64||!request.EnrollmentKey.All(Uri.IsHexDigit))throw new ArgumentException("Invalid enrollment identity.");
                proof=Convert.FromHexString(request.EnrollmentKey);
                var previous=devices.SingleOrDefault(d=>d.EnrollmentId==request.EnrollmentId);
                if(previous is not null){
                    if(previous.RevokedAt is not null||previous.RecoveryUntil<=clock()||previous.ComputerName!=request.ComputerName||previous.EnrollmentProofHash is null||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(previous.EnrollmentProofHash),SHA256.HashData(proof))||!family.Load().Clients.Any(c=>c.Id==previous.ProfileId))
                        throw new PairingRejected("enrollment_unavailable","This enrollment cannot be recovered. Check this computer in PC Controls before pairing again.");
                    var recovered=EnrollmentToken(previous.Id,proof);
                    if(!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(previous.TokenHash),SHA256.HashData(Encoding.UTF8.GetBytes(recovered))))throw new InvalidDataException("Enrollment identity is inconsistent.");
                    return new(identity.InstallationId,previous.Id,previous.ProfileId,recovered,ProtocolVersion);
                }
            }
            if(grant is null)throw new PairingRejected("pairing_closed","This pairing code is no longer active. Generate a new code in the server portal.");
            if(clock()>=grant.ExpiresAt)throw new PairingRejected("pair_code_expired","The pairing code expired. Generate a new code in the server portal.");
            if(attempts>=8)throw new PairingRejected("pair_attempt_limit","This code reached its attempt limit. Generate a new code in the server portal.");
            attempts++;
            if(request.Code?.Length!=6||!request.Code.All(char.IsAsciiDigit)||!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(request.Code),Encoding.ASCII.GetBytes(grant.Code)))
                throw new PairingRejected("pair_code_invalid","The server did not accept that code. Check the current six-digit code in its portal.");
            var name=Limited(request.Name,"client name");var machine=Limited(request.ComputerName,"computer name");Limited(request.AppVersion,"app version",40);
            var settings=family.Load();
            if(settings.Clients.Count>=100&&grant.ExistingProfileId is null)throw new InvalidOperationException("The household already has 100 profiles.");
            var id=request.EnrollmentId??Guid.NewGuid().ToString("N");var profileId=grant.ExistingProfileId??"client-"+id;
            if(devices.Any(d=>d.Id==id))throw new InvalidOperationException("That enrollment identity is already in use. Start a new pairing attempt.");
            if(grant.ExistingProfileId is null&&settings.Clients.Any(c=>c.Id==profileId&&c.ComputerName!=machine))throw new InvalidOperationException("That profile belongs to another computer. Start a new pairing attempt.");
            if(profileId==identity.ProfileId)throw new InvalidOperationException("The server identity cannot be assigned to a client.");
            if(grant.ExistingProfileId is not null && (!settings.Clients.Any(c=>c.Id==profileId)||devices.Any(d=>d.ProfileId==profileId&&d.RevokedAt is null)))throw new InvalidOperationException("The selected profile changed. Open a new pairing code.");
            var token=proof is null?id+"."+Convert.ToHexString(RandomNumberGenerator.GetBytes(32)):EnrollmentToken(id,proof);
            var device=new PairedClient(id,profileId,name,machine,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))),clock(),EnrollmentId:request.EnrollmentId,EnrollmentProofHash:proof is null?null:Convert.ToHexString(SHA256.HashData(proof)),RecoveryUntil:proof is null?null:clock().AddMinutes(15));
            var clients=settings.Clients.Select(c=>c.Id==profileId?c with{ComputerName=machine}:c).ToList();
            if(grant.ExistingProfileId is null&&!clients.Any(c=>c.Id==profileId))clients.Add(new(profileId,name,KidMode:grant.KidMode,ComputerName:machine));
            // Persist settings before granting a credential; a crash can leave an unpaired profile, never an ungoverned credential.
            family.Save(settings with{Clients=clients},settings.Revision);
            devices.Add(device);
            try{Save();}catch{devices.Remove(device);grant=null;throw;}
            grant=null;presence[id]=new(clock(),null,"idle",request.AppVersion);
            return new(identity.InstallationId,id,profileId,token,ProtocolVersion);
        }
    }
    // LAN connection is automatic. This registers an identity for parental policy and
    // presence, not a grant of administrative access. Legacy credentials remain readable.
    public Y2Kable.LanConnectResult ConnectLan(Y2Kable.LanConnectRequest request,string? legacyToken=null)
    {
        lock(gate)
        {
            if(request.ProtocolVersion!=ProtocolVersion||request.ServerId!=identity.InstallationId)
                throw new ArgumentException("This is not the selected compatible Y2Kable Host.");
            if(!Guid.TryParseExact(request.ClientId,"N",out _))throw new ArgumentException("Invalid Client identity.");
            var name=Limited(request.Name,"client name");var machine=Limited(request.ComputerName,"computer name");Limited(request.AppVersion,"app version",40);
            var previous=Authenticate(legacyToken)??devices.SingleOrDefault(d=>d.Id==request.ClientId);
            var settings=family.Load();
            if(previous is not null){
                if(!settings.Clients.Any(c=>c.Id==previous.ProfileId))throw new InvalidOperationException("This PC's saved policy profile is unavailable. Restore its profile in PC Controls; its identity was kept.");
                if(previous.RevokedAt is not null){
                    var before=devices;devices=devices.Select(d=>d.Id==previous.Id?d with{RevokedAt=null}:d).ToList();
                    try{Save();}catch{devices=before;throw;}
                }
                presence[previous.Id]=new(clock(),null,"idle",request.AppVersion);
                return new(ProtocolVersion,identity.InstallationId,previous.Id,previous.ProfileId);
            }
            var profileId="client-"+request.ClientId;
            if(profileId==identity.ProfileId)throw new ArgumentException("The Host profile cannot be assigned to a Client.");
            var profile=settings.Clients.SingleOrDefault(c=>c.Id==profileId);
            if(profile is null){
                if(settings.Clients.Count>=100)throw new InvalidOperationException("The household already has 100 PC profiles.");
                var prefs=request.ViewingPreferences;
                profile=new(profileId,name,KidMode:prefs?.KidMode??false,Bedtime:prefs?.Bedtime??false,Start:prefs?.Start??"22:00",End:prefs?.End??"07:00",ComputerName:machine);
                family.Save(settings with{Clients=[..settings.Clients,profile]},settings.Revision);
            }
            // Retain the old record schema for older admin tools. No token is issued.
            var device=new PairedClient(request.ClientId,profileId,name,machine,Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),clock());
            devices.Add(device);try{Save();}catch{devices.Remove(device);throw;}
            presence[device.Id]=new(clock(),null,"idle",request.AppVersion);
            return new(ProtocolVersion,identity.InstallationId,device.Id,device.ProfileId);
        }
    }
    public PairedClient? IdentifyLan(string? id)
    {
        lock(gate){
            if(!Guid.TryParseExact(id,"N",out _))return null;
            return devices.FirstOrDefault(d=>d.Id==id&&d.RevokedAt is null&&family.Load().Clients.Any(c=>c.Id==d.ProfileId));
        }
    }
    public PairedClient? Authenticate(string? token)
    {
        lock(gate)
        {
            if(token is null||token.Length!=97||token[32]!='.')return null;
            var device=devices.FirstOrDefault(d=>d.Id==token[..32]&&d.RevokedAt is null);
            if(device is null||!family.Load().Clients.Any(c=>c.Id==device.ProfileId))return null;
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(device.TokenHash),SHA256.HashData(Encoding.UTF8.GetBytes(token)))?device:null;
        }
    }
    private string EnrollmentToken(string id,byte[] proof)=>id+"."+Convert.ToHexString(HMACSHA256.HashData(proof,Encoding.UTF8.GetBytes("Y2Kable enrollment v1:"+identity.InstallationId+":"+id)));
    public object Policy(PairedClient device)
    {
        var settings=family.Load();var policy=settings.Clients.SingleOrDefault(c=>c.Id==device.ProfileId)??throw new UnauthorizedAccessException("This profile was removed.");
        var now=clock();var local=TimeZoneInfo.ConvertTime(now,TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId));
        return new{protocolVersion=ProtocolVersion,serverId=identity.InstallationId,clientId=device.Id,profileId=policy.Id,revision=settings.Revision,
            name=policy.Name,policy.WebRoute,policy.DirectPlay,policy.ChannelSettleMilliseconds,policy.KidMode,policy.Bedtime,policy.Start,policy.End,settings.TimeZoneId,serverTime=now,
            bedtimeBlocked=FamilySettingsStore.IsWithinBedtime(policy,TimeOnly.FromDateTime(local.DateTime)),heartbeatIntervalSeconds=10,offlineAfterSeconds=45};
    }
    public void Heartbeat(PairedClient device,ClientHeartbeat update,string? remoteAddress=null)
    {
        if(update.ProtocolVersion!=ProtocolVersion)throw new InvalidOperationException("Unsupported client protocol.");
        if(update.AppliedRevision?.Length>100||update.PlaybackState is not ("idle" or "live" or "on-demand" or "paused" or "blocked" or "error" or "aux"))throw new ArgumentException("Invalid client status.");
        var version=Limited(update.AppVersion,"app version",40);
        var receiver=update.Aux3;
        if(receiver is not null && (!receiver.Valid||remoteAddress is null))receiver=null;
        lock(gate){
            var index=devices.FindIndex(d=>d.Id==device.Id && d.RevokedAt is null);
            if(index<0)return;
            var saved=devices[index];
            if(update.WebRoute is "host" or "direct" && update.AppliedWebOverride is null or "host" or "direct" &&
                (saved.LastWebRoute!=update.WebRoute || saved.LastWebOverride!=update.AppliedWebOverride)){
                devices[index]=saved with{LastWebRoute=update.WebRoute,LastWebOverride=update.AppliedWebOverride};
                try{Save();}catch{devices[index]=saved;throw;}
            }
            presence[device.Id]=new(clock(),update.AppliedRevision,update.PlaybackState,version,receiver is null?null:receiver with{Address=remoteAddress!,HouseholdId=identity.InstallationId,ComputerName=device.ComputerName});
        }
    }
    public Aux3ReceiverInfo[] Aux3Receivers(){lock(gate){var settings=family.Load();return devices.Where(d=>d.RevokedAt is null&&settings.Clients.Any(c=>c.Id==d.ProfileId)).Select(d=>{
        presence.TryGetValue(d.Id,out var seen);return seen is not null&&clock()-seen.SeenAt<TimeSpan.FromSeconds(45)&&seen.Aux3 is {} a ? a with{Name=settings.Clients.First(c=>c.Id==d.ProfileId).Name}:null;
    }).OfType<Aux3ReceiverInfo>().ToArray();}}
    public void Disconnect(PairedClient device){lock(gate)presence.Remove(device.Id);}
    public void Revoke(string id)
    {
        lock(gate)
        {
            var previous=devices;var device=devices.SingleOrDefault(d=>d.Id==id)??throw new ArgumentException("Client not found.");
            devices=devices.Select(d=>d.Id==id?d with{RevokedAt=clock()}:d).ToList();
            try{Save();}catch{devices=previous;throw;}
            presence.Remove(id);
        }
    }
    public object[] PublicStatus()
    {
        lock(gate)
        {
            var settings=family.Load();
            return devices.Where(d=>d.RevokedAt is null&&settings.Clients.Any(c=>c.Id==d.ProfileId)).Select(d=>
            {
                presence.TryGetValue(d.Id,out var seen);var online=seen is not null&&clock()-seen.SeenAt<TimeSpan.FromSeconds(45);
                var policy=settings.Clients.First(c=>c.Id==d.ProfileId);
                return (object)new{id=d.Id,profileId=d.ProfileId,name=d.Name,computerName=d.ComputerName,pairedAt=d.PairedAt,online,lastSeen=seen?.SeenAt,webRoute=d.LastWebRoute,appliedWebOverride=d.LastWebOverride,
                    applied=online&&seen?.AppliedRevision==settings.Revision && d.LastWebOverride==policy.WebRoute && (policy.WebRoute==null||d.LastWebRoute==policy.WebRoute) && (policy.ChannelSettleMilliseconds is null || Version.TryParse(seen?.AppVersion,out var pixelVersion) && pixelVersion>=new Version(0,2,10)) && (policy.DirectPlay is null || Version.TryParse(seen?.AppVersion,out var version) && version>=new Version(0,1,3)),playbackState=online?seen?.PlaybackState:null,appVersion=seen?.AppVersion};
            }).ToArray();
        }
    }
}
