using Y2Kable.AdminTools;
namespace Y2Kable.Server;

public sealed class ClientConnectionHost : IDisposable
{
    public ClientIdentity Identity {get;}
    public ClientConnections Connections {get;}
    public LanDiscovery Discovery {get;}
    public int HttpsPort {get;set;}
    private readonly int portalPort;private readonly string familyPath;private readonly FamilySettingsStore family;
    private readonly HouseholdServerIdentity server;
    private readonly ClientMediaRoutes media;
    public ClientConnectionHost(NetworkConfig config,FamilySettingsStore family,HouseholdServerIdentity server,bool loopbackOnly)
    {
        this.family=family;familyPath=config.FamilyPath;this.server=server;HttpsPort=config.ClientPort;portalPort=config.Port;
        var folder=string.IsNullOrWhiteSpace(config.ClientStatePath)
            ? Path.Combine(Path.GetDirectoryName(config.FamilyPath)!,"ClientConnections") : config.ClientStatePath;
        Identity=new(folder);Connections=new(family,server,folder);
        media=new(config,family);
        Discovery=new(config.DiscoveryPort,nonce=>Description(nonce),loopbackOnly);
    }
    public object Description(string? nonce=null)=>new{service="y2kable",protocolVersion=1,serverId=server.InstallationId,serverName=Environment.MachineName,
        clientPort=HttpsPort,portalPort,certificateSha256=Identity.Fingerprint,nonce,
        capabilities=new[]{"lan-connect-v1","aux3-directory-v1","pairing","pairing-recovery-v1","presence","family-policy","channels","guide","on-demand","streams","live-direct","live-buffered","branding"},heartbeatIntervalSeconds=10,offlineAfterSeconds=45};
    public object Status()=>new{enabled=true,serverName=Environment.MachineName,clientPort=HttpsPort,discoveryPort=Discovery.BoundPort,discoveryStatus=Discovery.Status,
        serverId=server.InstallationId,certificateSha256=Identity.Fingerprint,clients=Connections.PublicStatus(),pairing=Connections.PairingStatus()};

    public async Task<bool> HandleNative(HttpContext context)
    {
        var path=context.Request.Path.Value??"";
        if(!path.StartsWith("/client/v1/",StringComparison.Ordinal))return false;
        context.Response.Headers.CacheControl="no-store";
        async Task Error(int status,string code,string message){if(context.Response.HasStarted){context.Abort();return;}context.Response.StatusCode=status;await context.Response.WriteAsJsonAsync(new{error=message,code});}
        if(!context.Request.IsHttps){await Error(426,"https_required","Client connections require HTTPS.");return true;}
        if(!string.IsNullOrEmpty(context.Request.Headers.Origin)||!LanDiscovery.LocalAddress(context.Connection.RemoteIpAddress!))
        {await Error(403,"local_client_required","This endpoint is for local-network Y2Kable clients.");return true;}
        if(context.Request.Method is "POST" && (!context.Request.HasJsonContentType()||context.Request.ContentLength>(path=="/client/v1/streams/manage"?16384:8192)))
        {await Error(400,"invalid_body","Use a small JSON request.");return true;}
        try
        {
            if(path=="/client/v1/server"&&context.Request.Method=="GET"){await context.Response.WriteAsJsonAsync(Description());return true;}
            if(path=="/client/v1/connect"&&context.Request.Method=="POST")
            {
                var request=await context.Request.ReadFromJsonAsync<Y2Kable.LanConnectRequest>()??throw new ArgumentException("Client identity is missing.");
                var bearer=context.Request.Headers.Authorization.ToString();
                await context.Response.WriteAsJsonAsync(Connections.ConnectLan(request,bearer.StartsWith("Bearer ",StringComparison.Ordinal)?bearer[7..]:null));return true;
            }
            if(path=="/client/v1/pair"&&context.Request.Method=="POST")
            {
                var request=await context.Request.ReadFromJsonAsync<PairClientRequest>()??throw new ArgumentException("Pairing request is missing.");
                await context.Response.WriteAsJsonAsync(Connections.Pair(request));return true;
            }
            if(path=="/client/v1/aux3/receivers"&&context.Request.Method=="GET"){
                var rows=Connections.Aux3Receivers().ToList();
                if(FamilyPolicyReceipt.ReadLive(familyPath)?.Aux3 is {Valid:true} local){
                    var address=context.Connection.LocalIpAddress;if(address?.IsIPv4MappedToIPv6==true)address=address.MapToIPv4();
                    if(address is not null)rows.Add(local with{Address=address.ToString(),HouseholdId=server.InstallationId,Name=family.Load().Clients.FirstOrDefault(c=>c.Id==server.ProfileId)?.Name??local.Name});
                }
                await context.Response.WriteAsJsonAsync(rows.DistinctBy(r=>r.Id).ToArray());return true;
            }
            var auth=context.Request.Headers.Authorization.ToString();
            var device=Connections.Authenticate(auth.StartsWith("Bearer ",StringComparison.Ordinal)?auth[7..]:null)
                ??Connections.IdentifyLan(context.Request.Headers["X-Y2Kable-Client"].ToString());
            if(device is null){await Error(400,"client_identity_required","Reconnect to send this PC's identity automatically.");return true;}
            if(context.Request.Headers["X-Y2Kable-Protocol"]!="1"){await Error(409,"protocol_mismatch","Use client protocol version 1.");return true;}
            if(path=="/client/v1/policy"&&context.Request.Method=="GET")await context.Response.WriteAsJsonAsync(Connections.Policy(device));
            else if(path=="/client/v1/heartbeat"&&context.Request.Method=="POST")
            {
                var update=await context.Request.ReadFromJsonAsync<ClientHeartbeat>()??throw new ArgumentException("Client status is missing.");
                Connections.Heartbeat(device,update,context.Connection.RemoteIpAddress?.MapToIPv4().ToString());await context.Response.WriteAsJsonAsync(Connections.Policy(device));
            }
            else if(path=="/client/v1/disconnect"&&context.Request.Method=="POST"){Connections.Disconnect(device);context.Response.StatusCode=204;}
            else if(!await media.Handle(context,device))await Error(404,"unsupported_capability","This client capability is not implemented by this server version.");
        }
        catch(PairingRejected ex){await Error(401,ex.Code,ex.Message);}
        catch(UnauthorizedAccessException ex){await Error(401,"credential_rejected",ex.Message);}
        catch(ArgumentException ex){await Error(400,"invalid_request",ex.Message);}
        catch(System.Text.Json.JsonException){await Error(400,"invalid_json","Invalid client request.");}
        catch(BadHttpRequestException ex){await Error(ex.StatusCode,"invalid_body","Invalid or oversized client request.");}
        catch(InvalidOperationException ex){await Error(409,"client_conflict",ex.Message);}
        catch(IOException){await Error(503,"storage_unavailable","Client settings are temporarily unavailable.");}
        catch(HttpRequestException){await Error(503,"upstream_unavailable","The television server is temporarily unavailable.");}
        catch(OperationCanceledException) when(!context.RequestAborted.IsCancellationRequested){await Error(504,"upstream_timeout","The television server did not answer in time.");}
        return true;
    }
    public void MapAdmin(WebApplication app)
    {
        app.MapGet("/portal/v1/devices",()=>Results.Ok(Status()));
        app.MapPost("/portal/v1/devices/pairing",(OpenPairing request)=>Results.Ok(new{grant=Connections.OpenPairing(request.KidMode,request.ProfileId),server=Description(),serverTime=DateTimeOffset.UtcNow}));
        app.MapPost("/portal/v1/devices/pairing/cancel",(CancelPairing request)=>{Connections.CancelPairing(request.Id);return Results.NoContent();});
        app.MapPost("/portal/v1/devices/{id}/revoke",(string id,PortalConfirmation request)=>
        {
            if(!request.Confirmed)return Results.BadRequest(new{error="Confirm disconnecting this client."});
            Connections.Revoke(id);return Results.Ok(new{success=true,message="Client access revoked. Its saved Family Controls profile was kept."});
        });
    }
    public void Dispose(){media.Dispose();Identity.Dispose();}
}
public sealed record OpenPairing(bool KidMode,string? ProfileId=null);
public sealed record CancelPairing(string? Id=null);
