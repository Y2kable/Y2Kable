using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Y2Kable.AdminTools;

namespace Y2Kable.Server;

public static class PortalHost
{
    // The household server may be writing this same file during simultaneous startup.
    // Wait for sharing/lock contention only; never replace damaged settings or identity.
    public static HouseholdServerIdentity EnsureServerIdentity(FamilySettingsStore store)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return store.EnsureServerProfile(); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && deadline.Elapsed < TimeSpan.FromSeconds(15))
            { Thread.Sleep(100); }
        }
    }

    public static WebApplication Build(NetworkConfig config, IPortalOperations? operations = null, bool loopbackOnly = false)
    {
        operations ??= new PortalOperations(config);
        var operationGate = new SemaphoreSlim(1, 1);
        var jobs=new PortalJobs(Path.GetDirectoryName(config.FamilyPath)!);
        var store = new FamilySettingsStore(config.FamilyPath);
        var serverIdentity = EnsureServerIdentity(store);
        object PublicFamily(FamilySettings settings) => ToPublicFamily(settings, serverIdentity, FamilyPolicyReceipt.ReadLive(config.FamilyPath));
        object ServerInfo() => new { installationId = serverIdentity.InstallationId, profileId = serverIdentity.ProfileId,
            computerName = Environment.MachineName, role = "server" };
        var native=config.ClientConnectionsEnabled?new ClientConnectionHost(config,store,serverIdentity,loopbackOnly):null;
        var builder = WebApplication.CreateSlimBuilder();
        if(native is not null){builder.Services.AddSingleton(native);builder.Services.AddHostedService(_=>native.Discovery);}
        if(native is not null && !string.IsNullOrWhiteSpace(config.ClientStatePath))
            builder.Services.AddHostedService(_=>new FamilyAdminPipe(FamilyPipeProtocol.Name(config.ClientStatePath),store,serverIdentity,native.Connections));
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = 1024 * 1024; k.Listen(loopbackOnly?IPAddress.Loopback:IPAddress.Any, config.Port);
            if(native is not null)k.Listen(loopbackOnly?IPAddress.Loopback:IPAddress.Any,config.ClientPort,listen=>listen.UseHttps(native.Identity.Certificate)); });
        builder.Services.AddDataProtection().SetApplicationName("Y2Kable.HouseholdPortal")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(config.FamilyPath)!, "portal-browser-keys")));
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = "Y2Kable.HouseholdPortal";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.Cookie.Path = "/";
            o.ExpireTimeSpan = TimeSpan.FromDays(3650);
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnValidatePrincipal = c =>
            {
                if (store.Load().Pin?.Hash != c.Principal?.FindFirstValue("pin-version")) c.RejectPrincipal();
                return Task.CompletedTask;
            };
        });
        var app = builder.Build();
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        app.Lifetime.ApplicationStopped.Register(http.Dispose);
        if(native is not null)
        {
            app.Lifetime.ApplicationStarted.Register(()=>native.HttpsPort=app.Urls.Select(u=>new Uri(u)).Single(u=>u.Scheme=="https").Port);
            app.Use(async(c,next)=>
            {
                if(c.Request.Path.StartsWithSegments("/client/v1"))
                {
                    var limit=c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                    if(limit is {IsReadOnly:false})limit.MaxRequestBodySize=8192;
                    if(await native.HandleNative(c))return;
                }
                if(c.Request.IsHttps){c.Response.StatusCode=404;return;}
                await next(c);
            });
        }
        app.Use(async (c, next) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            c.Response.Headers["X-Content-Type-Options"] = "nosniff";
            c.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; frame-ancestors 'none'; form-action 'self'";
            if (!NetworkBoundary.ViewerRequest(c)) { c.Response.StatusCode = 403; return; }
            try { await next(c); }
            catch (InvalidOperationException ex) { c.Response.StatusCode = 409; await c.Response.WriteAsJsonAsync(new { error = ex.Message }); }
            catch (ArgumentException ex) { c.Response.StatusCode = 400; await c.Response.WriteAsJsonAsync(new { error = ex.Message }); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            { c.Response.StatusCode = 503; await c.Response.WriteAsJsonAsync(new { error = "Household settings are unavailable. Try again shortly." }); }
        });
        app.UseAuthentication();
        app.Use(async (c, next) =>
        {
            var p = c.Request.Path.Value;
            var publicRoute = p is "/" or "/brand-logo.png" or "/portal.css" or "/login.js" or "/portal/v1/access" or "/portal/v1/login" or "/.well-known/y2kable";
            if (!publicRoute && c.User.Identity?.IsAuthenticated != true) { c.Response.StatusCode = 401; return; }
            await next(c);
        });
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        IResult Asset(string file, string mime) => Results.File(Path.Combine(webRoot, file), mime);
        app.MapGet("/", (HttpContext c) => Asset(c.User.Identity?.IsAuthenticated == true ? "portal.html" : "login.html", "text/html"));
        app.MapGet("/brand-logo.png", () => Asset("brand-logo.png", "image/png"));
        app.MapGet("/portal.css", () => Asset("portal.css", "text/css"));
        app.MapGet("/login.js", () => Asset("login.js", "text/javascript"));
        app.MapGet("/portal.js", () => Asset("portal.js", "text/javascript"));
        app.MapGet("/.well-known/y2kable",()=>native is not null?Results.Ok(native.Description()):Results.NotFound());
        if(native is not null)native.MapAdmin(app);
        else app.MapGet("/portal/v1/devices",()=>Results.Ok(new{enabled=false,clients=Array.Empty<object>()}));
        app.MapGet("/portal/v1/access", (HttpContext c) => new { authenticated = c.User.Identity?.IsAuthenticated == true });
        app.MapPost("/portal/v1/login", async (HttpContext c, PortalLogin request) =>
        {
            var pin = store.Load().Pin;
            if (pin is null || !pin.Verify(request.Pin ?? "")) return Results.Json(new { error = "Incorrect PIN. Try again." }, statusCode: 401);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "household"), new Claim("pin-version", pin.Hash)], CookieAuthenticationDefaults.AuthenticationScheme);
            await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
            return Results.Ok(new { authenticated = true });
        });
        app.MapPost("/portal/v1/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.NoContent(); });
        app.MapGet("/portal/v1/family", () => PublicFamily(store.Load()));
        app.MapGet("/portal/v1/family/status", () => {
            var settings=store.Load(); var receipt=FamilyPolicyReceipt.ReadLive(config.FamilyPath);
            return Results.Ok(new { online=receipt is not null, applied=receipt?.ProfileId==serverIdentity.ProfileId && receipt.Revision==settings.Revision && receipt.Error is null && (!settings.Clients.Any(c=>c.Id==serverIdentity.ProfileId && c.LocalPlayback) || receipt.PlaybackMode=="Local"),
                receipt, revision=settings.Revision });
        });
        app.MapGet("/portal/v1/maintenance/status", () => Results.Ok(new {job=jobs.Current}));
        app.MapGet("/portal/v1/server", () => Results.Ok(ServerInfo()));
        app.MapPut("/portal/v1/family", (PortalFamilyUpdate request) =>
        {
            if (request.Clients is null || request.Clients.Length > 100) throw new ArgumentException("Supply up to 100 PC profiles.");
            var current = store.Load();
            var clients = request.Clients.Select(c =>
            {
                if (c is null || string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 100)
                    throw new ArgumentException("Give each PC profile a name of up to 100 characters.");
                var previous = current.Clients.SingleOrDefault(p => p.Id == c.Id);
                return new ClientFamilyPolicy(c.Id, c.Name.Trim(), c.KidMode, c.Bedtime,
                    FamilySettingsStore.ParseTime(c.Start ?? "").ToString("HH:mm"),
                    FamilySettingsStore.ParseTime(c.End ?? "").ToString("HH:mm"), previous?.ComputerName) {WebRoute=previous?.WebRoute,LocalPlayback=previous?.LocalPlayback==true,DirectPlay=previous?.LocalPlayback==true?null:c.DirectPlay,ChannelSettleMilliseconds=c.ChannelSettleMilliseconds};
            }).ToList();
            return Results.Ok(PublicFamily(store.Save(current with { Clients = clients }, request.ExpectedRevision)));
        });
        app.MapPut("/portal/v1/family/pin", async (HttpContext c, PortalPinUpdate request) =>
        {
            var current = store.Load();
            if (current.Pin is null || !current.Pin.Verify(request.CurrentPin ?? ""))
                throw new ArgumentException("The current PIN is incorrect.");
            if (!HouseholdPin.IsValid(request.NewPin ?? "")) throw new ArgumentException("Use 4–8 digits for the PIN.");
            if (request.NewPin != request.Confirmation) throw new ArgumentException("The new PINs do not match.");
            var saved = store.Save(current with { Pin = HouseholdPin.Create(request.NewPin!) }, request.ExpectedRevision);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "household"), new Claim("pin-version", saved.Pin!.Hash)], CookieAuthenticationDefaults.AuthenticationScheme);
            await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
            return Results.Ok(PublicFamily(saved));
        });
        app.MapGet("/portal/v1/dashboard", async (CancellationToken token) =>
        {
            AdminSnapshot? snapshot=null; string? error=null;
            try { snapshot=await operations.DashboardAsync(token); }
            catch(Exception ex) when(ex is HttpRequestException or IOException or TaskCanceledException or System.Text.Json.JsonException)
            {error=ex.Message;}
            var householdOnline=false;
            try { using var probe=await http.GetAsync(config.HouseholdServerUrl+"/api/v1/health",token);householdOnline=probe.IsSuccessStatusCode;}catch(HttpRequestException){}catch(TaskCanceledException){}
            return Results.Ok(new {server=Environment.MachineName,serverIdentity=ServerInfo(),mediaOnline=Y2Kable.ProgramContentCatalog.Load(config.ProgramCatalogRoot,config.MediaRoot).Any(p=>File.Exists(p.Path)),
                householdOnline, player=FamilyPolicyReceipt.ReadLive(config.FamilyPath), snapshot,error,
                warnings=(operations as PortalOperations)?.DashboardWarnings??[],clientConnections=native?.Status()});
        });
        async Task<IResult> Exclusive(Func<Task<IResult>> work)
        {
            if (!await operationGate.WaitAsync(0)) return Results.Conflict(new { error = "Another maintenance operation is running. Wait for it to finish." });
            try { return await work(); }
            catch (Exception ex) { return Results.Json(new { error = "Operation did not finish: " + ex.Message }, statusCode: 503); }
            finally { operationGate.Release(); }
        }
        app.MapPost("/portal/v1/maintenance/{action}", async (string action, PortalConfirmation request) =>
        {
            if (action is not ("rearm" or "rescan" or "playback" or "repair" or "server" or "player")) return Results.NotFound();
            if (action is "playback" or "repair" && !request.Confirmed) return Results.BadRequest(new { error = "Confirm this recovery operation first." });
            if(!await operationGate.WaitAsync(0))return Results.Conflict(new {error="Another maintenance operation is running."});
            try
            {
                var job=jobs.Start(action,async progress=> {try{return await operations.RunAsync(action,progress);}finally{operationGate.Release();}});
                return Results.Accepted("/portal/v1/maintenance/status",new {job});
            }
            catch {operationGate.Release();throw;}
        });
        app.MapPost("/portal/v1/cleanup/inspect", () => Exclusive(async () => Results.Ok(await operations.InspectAsync())));
        app.MapPost("/portal/v1/cleanup/forget", (PortalForget request) =>
        {
            if (!request.Confirmed || request.Paths is null || request.Paths.Length == 0)
                return Task.FromResult<IResult>(Results.BadRequest(new { error = "Select missing content and confirm forgetting first." }));
            return Exclusive(async () => { await operations.ForgetAsync(request.Paths); return Results.Ok(new { success = true, message = "Selected content forgotten. Video files were not deleted." }); });
        });
        app.MapPatch("/portal/v1/clients/{id}", (string id, PortalClientUpdate request) =>
        {
            var current = store.Load();
            var client = current.Clients.SingleOrDefault(x => x.Id == id);
            if (client is null) return Results.NotFound();
            var changed = client with { KidMode = request.KidMode, Bedtime = request.Bedtime, Start = request.Start, End = request.End };
            var clients = current.Clients.Select(x => x.Id == id ? changed : x).ToList();
            var saved = store.Save(current with { Clients = clients }, request.ExpectedRevision);
            return Results.Ok(PublicFamily(saved));
        });
        app.MapGet("/portal/v1/status", async (CancellationToken ct) =>
        {
            try
            {
                var channels = JsonNode.Parse(await http.GetStringAsync(config.TunarrBaseUrl + "/api/channels", ct))!.AsArray();
                return Results.Ok(new { server = Environment.MachineName, online = true, channels = channels.Count });
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            { return Results.Ok(new { server = Environment.MachineName, online = false, channels = 0 }); }
        });
        Y2Kable.Streaming.StreamRelay.Map(app, config.HouseholdServerUrl);
        return app;
    }
    private static object ToPublicFamily(FamilySettings settings, HouseholdServerIdentity serverIdentity, FamilyPolicyReceipt? receipt) => new { revision = settings.Revision, timeZoneId = settings.TimeZoneId,
        timeZoneLabel = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId).DisplayName, server = Environment.MachineName,
        serverIdentity = new { installationId = serverIdentity.InstallationId, profileId = serverIdentity.ProfileId, computerName = Environment.MachineName, role = "server" },
        clients = settings.Clients.Select(c => new { c.Id, c.Name, c.KidMode, c.Bedtime, c.Start, c.End, c.DirectPlay, c.LocalPlayback, c.ChannelSettleMilliseconds,
            computerName = c.Id == serverIdentity.ProfileId ? Environment.MachineName : c.ComputerName,
            isLocal = c.Id == serverIdentity.ProfileId, isServer = c.Id == serverIdentity.ProfileId,
            canRemove = c.Id != serverIdentity.ProfileId,
            online=c.Id==serverIdentity.ProfileId && receipt is not null,
            applied=c.Id==serverIdentity.ProfileId && receipt?.ProfileId==c.Id && receipt.Revision==settings.Revision && receipt.Error is null && (!c.LocalPlayback || receipt.PlaybackMode=="Local") }) };
}
public sealed record PortalLogin(string? Pin);
public sealed record PortalClientUpdate(string ExpectedRevision, bool KidMode, bool Bedtime, string Start, string End);
public sealed record PortalFamilyUpdate(string ExpectedRevision, ClientFamilyPolicy[] Clients);
public sealed record PortalPinUpdate(string ExpectedRevision, string? CurrentPin, string? NewPin, string? Confirmation);
public sealed record PortalConfirmation(bool Confirmed);
public sealed record PortalForget(bool Confirmed, string[] Paths);
