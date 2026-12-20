using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Y2Kable;
using Y2Kable.AdminTools;
using Y2Kable.Contracts;
using Y2Kable.Core;

if(args.FirstOrDefault()=="--apply-channel-package")
{
    try
    {
        if(args.Length is <3 or >4)throw new ArgumentException("Choose a channel package and action.");
        if(args[2]=="general-filler"){
            await GeneralFillerPackage.InstallAsync(args[1]);
            return;
        }
        using var manager=new ChannelManagerService();
        await manager.ApplyChannelEditionAsync(args[1],args[2],args.ElementAtOrDefault(3));
    }
    catch(Exception error){Console.Error.WriteLine(error.Message);Environment.ExitCode=1;}
    return;
}
var builder = WebApplication.CreateSlimBuilder(args);
var runtimeConfig = Y2KableRuntimeConfig.Load();
builder.Services.AddHostedService<Y2Kable.Server.DaypartClockWorker>();

builder.Services.AddHostedService<Y2Kable.Server.SchedulerEventWorker>();
builder.Services.AddHostedService<Y2Kable.Server.HybridMaintenanceWorker>();
builder.Services.AddHostedService<Y2Kable.Server.ArchiveBreakWorker>();
builder.Services.AddHostedService<Y2Kable.Server.LocalBreakWorker>();
var serverIdentity = new FamilySettingsStore().EnsureServerProfile();
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("Y2KABLE_SERVER_URLS") ?? runtimeConfig.HouseholdServerUrl);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.WriteIndented = true);
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .SetIsOriginAllowed(origin => Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback)
    .AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
await using var streams = new Y2Kable.Streaming.StreamGateway(new Y2Kable.Streaming.TunarrStreamSource(runtimeConfig.TunarrBaseUrl));
streams.Map(app);
app.UseCors();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (Exception ex)
    {
        context.Response.StatusCode = ex is ArgumentException ? 400 : ex is InvalidOperationException ? 409 : 500;
        await context.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});

app.MapGet("/", () => Results.Redirect("/api/v1/health"));
app.MapGet("/api/v1/health", () => new ServerHealthContract("online", "Y2Kable Household Server",
    Environment.MachineName, true, DateTimeOffset.Now));

app.MapGet("/api/v1/dashboard", async (CancellationToken token) =>
{
    using var service = new TunarrAdminService();
    return Results.Ok(await service.GetSnapshotAsync(token));
});
app.MapGet("/api/v1/server", () => Results.Ok(new { installationId = serverIdentity.InstallationId,
    profileId = serverIdentity.ProfileId, computerName = Environment.MachineName, role = "server" }));

app.MapGet("/api/v1/programs", () => Results.Ok(ProgramInventory.Load(includeArchive:true).Select(row => new
{
    id = row.Edit.ProgramId,
    row.Name,
    row.SourceLabel,
    files = row.Available,
    missing = row.Missing,
    row.Enabled,
    row.Status,
    kind = row.Edit.MediaKind,
    includeOnDemand = row.Edit.IncludeOnDemand,
    revision = row.Edit.ArchiveRevision ?? row.Edit.Revision?.ToString("O"),
    channels = row.Edit.EffectiveChannels
})));

app.MapGet("/api/v1/channels", async (CancellationToken token) =>
{
    using var service = new TunarrAdminService();
    var snapshot = await service.GetSnapshotAsync(token);
    return Results.Ok(snapshot.Channels);
});

app.MapGet("/api/v1/channels/{id}/branding", async (string id, CancellationToken token) =>
{
    var value = new ChannelBrandingStore().Load(id) ?? new ChannelBranding("",TimeZoneInfo.Local.Id,null,[]);
    var ads = new CommercialLibraryStore().Load().Items.Select(i=>i.TunarrId).OfType<string>().ToHashSet();
    // Bumpers must stay unbranded even if an externally edited lineup invalidated
    // its saved network spans. Their registered media identities remain known.
    foreach(var bumper in value.Scheduled.Select(n=>n.OpeningBumper).OfType<NetworkBumper>().Concat(ProgramBumperCatalog.ForChannel(id)))ads.Add(bumper.TunarrId);
    if(value?.Archive is {} archived)return Results.Ok(value with{Commercials=CommercialTimeline.Build(archived.Origin,archived.Lineup,archived.Commercials.ToHashSet()),Networks=new NetworkTimeline(archived.Origin,archived.Lineup.Sum(ClockScheduleStore.Duration),archived.Networks??[])});
    if(value is not null)
    {
        using var http=new HttpClient{BaseAddress=new Uri(runtimeConfig.TunarrBaseUrl),Timeout=TimeSpan.FromSeconds(5)};
        var channel=await http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}",token);
        var programming=await http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}/programming",token);
        if(channel?["startTime"] is {} start && programming?["lineup"] is JsonArray lineup && programming["totalPrograms"]?.GetValue<int>()==lineup.Count)
        {
            var clock=ClockScheduleStore.Load(runtimeConfig.ProgramCatalogRoot,id);
            value=value with{Commercials=CommercialTimeline.Build(start.GetValue<long>(),lineup,ads),
                Networks=clock?.Networks is {} spans && clock.LineupHash==ClockScheduleStore.Hash(lineup)
                    ? new NetworkTimeline(start.GetValue<long>(),lineup.Sum(ClockScheduleStore.Duration),spans) : null};
        }
    }
    return value is null ? Results.NotFound() : Results.Ok(value);
});
Y2Kable.Server.MusicRoutes.Map(app);
using var savedStreams = new Y2Kable.Server.StreamsEndpoints(Path.GetDirectoryName(new ChannelBrandingStore().Root)!, "/api/v1/streams");
app.MapMethods("/api/v1/streams/{**rest}", ["GET","HEAD","POST"], async (HttpContext c) => {
    if(c.Connection.RemoteIpAddress is not {} ip || !System.Net.IPAddress.IsLoopback(ip)){c.Response.StatusCode=403;return;}
    await savedStreams.Handle(c, c.Request.RouteValues["rest"]?.ToString() ?? "", _=>true);
});

using var iptvRelay=new Y2Kable.Server.IptvRelay();iptvRelay.Map(app);
app.MapMethods("/api/v1/archive/{channel}/{media}",new[]{"GET","HEAD"},async (string channel,string media,CancellationToken token)=>{
    if(!Guid.TryParse(channel,out _))return Results.NotFound();var source=new ChannelBrandingStore().Load(channel)?.Archive;
    string? path=null;
    if(source is not null){
        if(!(source.Videos.Any(v=>v.IsLibrary&&v.Enabled&&v.Id==media)||source.Commercials.Contains(media)||source.Bumpers.Contains(media)))return Results.NotFound();
        path=source.Programs[media]?["program"]?["externalId"]?.ToString();
    }else{
        if(!Guid.TryParse(media,out _))return Results.NotFound();
        using var request=new HttpClient{Timeout=TimeSpan.FromSeconds(10)};
        var programming=await request.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>(runtimeConfig.TunarrBaseUrl+"/api/channels/"+channel+"/programming",token);
        if(!(programming?["lineup"] as System.Text.Json.Nodes.JsonArray??[]).Any(n=>n?["id"]?.ToString()==media))return Results.NotFound();
        path=programming?["programs"]?[media]?["program"]?["externalId"]?.ToString();
    }
    if(path is null||!Path.IsPathFullyQualified(path)||!File.Exists(path))return Results.NotFound();
    return Results.File(path,"application/octet-stream",enableRangeProcessing:true);
});
using var weatherRelay = new Y2Kable.Server.WeatherRelay();
weatherRelay.Map(app,new ChannelBrandingStore());
app.MapGet("/api/v1/channels/{id}/weather",(string id)=>new ChannelBrandingStore().Load(id)?.Weather is {} weather?Results.Ok(weather):Results.NotFound());
Y2Kable.Server.ExternalStreamingRoutes.Map(app, iptvRelay, new ChannelBrandingStore());

app.MapGet("/api/v1/branding/images/{asset}", (string asset) =>
{
    var path = new ChannelBrandingStore().Images.PathFor(asset);
    return File.Exists(path) ? Results.File(path, "image/png", lastModified: File.GetLastWriteTimeUtc(path)) : Results.NotFound();
});

app.MapPatch("/api/v1/channels/{id}", async (string id, ChannelWriteRequest request) =>
{
    using var service = new ChannelManagerService();
    var current = await service.GetAsync(id) ?? throw new InvalidOperationException("Channel not found.");
    var currentHidden = current["stealth"]?.GetValue<bool>() ?? false;
    var currentKids = service.HideDuringKidMode(id);
    if (currentHidden != request.ExpectedHidden || currentKids != request.ExpectedHideDuringKidMode)
        throw new InvalidOperationException("This channel changed since the page loaded. Refresh before saving.");
    var draft = new ChannelEditDraft(
        request.Name ?? current["name"]?.GetValue<string>() ?? "Unnamed channel",
        request.Number ?? current["number"]?.GetValue<int>() ?? throw new InvalidOperationException("Channel number unavailable."),
        request.Logo ?? current["icon"]?["path"]?.GetValue<string>() ?? string.Empty,
        request.Hidden ?? currentHidden,
        request.HideDuringKidMode ?? currentKids);
    await service.SaveAsync(current, draft, false, currentKids);
    return Results.Ok(new { saved = true });
});

app.MapGet("/api/v1/on-demand", (bool kidMode = false) => Results.Ok(
    OnDemandCatalogLoader.Load(kidMode, runtimeConfig.LegacyLibraryPath, runtimeConfig.ProgramCatalogRoot,
        runtimeConfig.MediaRoot).Select(ToCatalogContract)));

app.MapPatch("/api/v1/on-demand/{programId}", async (string programId, OnDemandWriteRequest request, CancellationToken token) =>
{
    programId=Uri.UnescapeDataString(programId);
    var row = ProgramInventory.Load(includeArchive:true).FirstOrDefault(item => item.Edit.ProgramId.Equals(programId, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException("Program not found.");
    var actualRevision = row.Edit.ArchiveRevision ?? row.Edit.Revision?.ToString("O");
    if (request.ExpectedRevision is not null && !string.Equals(request.ExpectedRevision, actualRevision, StringComparison.Ordinal))
        throw new InvalidOperationException("This program changed since the page loaded. Refresh before saving.");
    using var service = new ProgramImportService();
    await service.SetOnDemandSettingsAsync(row.Edit, request.Included ?? row.Edit.IncludeOnDemand, request.Tags, token);
    return Results.Ok(new { saved = true });
});

app.MapGet("/api/v1/media/{mediaId}", (string mediaId, bool kidMode = false) =>
{
    // Library Stream may serve an explicitly assigned commercial without putting ads in On Demand.
    if(!kidMode)
    {
        var commercialLibrary=new CommercialLibraryStore().Load();
        var referenced=CommercialSelections.Referenced(commercialLibrary);
        var commercial=commercialLibrary.Items.FirstOrDefault(i=>i.ArchiveSource is null && i.Ready && referenced.Contains(i.Id) &&
            ServerMediaIds.ForPath(i.Path).Equals(mediaId,StringComparison.OrdinalIgnoreCase));
        if(commercial is not null && File.Exists(commercial.Path))return Results.File(commercial.Path,"application/octet-stream",enableRangeProcessing:true);
        var branding=new ChannelBrandingStore();
        // Whole-channel program introductions do not require a channel-logo file.
        foreach(var bumper in ProgramBumperCatalog.All()){
            var path=branding.Bumpers.PathFor(bumper.Asset);
            if(ServerMediaIds.ForPath(path).Equals(mediaId,StringComparison.OrdinalIgnoreCase)&&File.Exists(path))
                return Results.File(path,"application/octet-stream",enableRangeProcessing:true);
        }
        if(Directory.Exists(branding.Root))
        foreach(var file in Directory.EnumerateFiles(branding.Root,"*.json"))
        {
            if(!Guid.TryParse(Path.GetFileNameWithoutExtension(file),out var channel))continue;
            foreach(var bumper in (branding.Load(channel.ToString())?.Scheduled.Select(n=>n.OpeningBumper).OfType<NetworkBumper>() ?? []))
            {
                var path=branding.Bumpers.PathFor(bumper.Asset);
                if(ServerMediaIds.ForPath(path).Equals(mediaId,StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                    return Results.File(path,"application/octet-stream",enableRangeProcessing:true);
            }
        }
    }
    var item = Flatten(OnDemandCatalogLoader.Load(kidMode, runtimeConfig.LegacyLibraryPath,
        runtimeConfig.ProgramCatalogRoot, runtimeConfig.MediaRoot)).FirstOrDefault(candidate =>
        candidate.Children is null && ServerMediaIds.ForPath(candidate.Path).Equals(mediaId, StringComparison.OrdinalIgnoreCase));
    return item is null || !File.Exists(item.Path)
        ? Results.NotFound()
        : Results.File(item.Path, contentType: "application/octet-stream", enableRangeProcessing: true);
});

app.MapGet("/api/v1/family", () => Results.Ok(ToFamilyContract(new FamilySettingsStore().Load())));
app.MapPut("/api/v1/family", (FamilyWriteRequest request) =>
{
    var store = new FamilySettingsStore();
    var current = store.Load();
    var clients = request.Clients.Select(client => new ClientFamilyPolicy(client.Id, client.Name, client.KidMode,
        client.Bedtime, client.Start, client.End, client.ComputerName) { LocalPlayback=current.Clients.FirstOrDefault(c=>c.Id==client.Id)?.LocalPlayback==true, DirectPlay=current.Clients.FirstOrDefault(c=>c.Id==client.Id)?.DirectPlay, ChannelSettleMilliseconds=current.Clients.FirstOrDefault(c=>c.Id==client.Id)?.ChannelSettleMilliseconds }).ToList();
    var saved = store.Save(current with { TimeZoneId = request.TimeZoneId, Clients = clients }, request.ExpectedRevision);
    return Results.Ok(ToFamilyContract(saved));
});
app.MapPut("/api/v1/family/pin", (PinWriteRequest request) =>
{
    var store = new FamilySettingsStore();
    var current = store.Load();
    if (current.Pin is not null && (request.CurrentPin is null || !current.Pin.Verify(request.CurrentPin)))
        return Results.Json(new { error = "The current household PIN is incorrect." }, statusCode: 403);
    var saved = store.Save(current with { Pin = HouseholdPin.Create(request.NewPin) }, request.ExpectedRevision);
    return Results.Ok(ToFamilyContract(saved));
});

app.MapPost("/api/v1/maintenance/rearm", async (CancellationToken token) =>
{
    using var service = new TunarrAdminService(); return Results.Ok(await service.RearmTunarrAsync(token));
});
app.MapPost("/api/v1/maintenance/rescan", async (CancellationToken token) =>
{
    using var service = new TunarrAdminService(); return Results.Ok(await service.RescanContentAsync(token));
});
app.MapPost("/api/v1/maintenance/playback", async (CancellationToken token) =>
{
    using var service = new TunarrAdminService(); return Results.Ok(await service.ResetPlaybackSessionsAsync(token));
});
app.MapPost("/api/v1/maintenance/repair", async (CancellationToken token) =>
{
    using var service = new TunarrAdminService(); return Results.Ok(await service.RepairTunarrAsync(token));
});

app.Run();

static IEnumerable<OnDemandCatalogItem> Flatten(IEnumerable<OnDemandCatalogItem> items)
{
    foreach (var item in items)
    {
        yield return item;
        if (item.Children is not null)
            foreach (var child in Flatten(item.Children)) yield return child;
    }
}

static FamilySettingsContract ToFamilyContract(FamilySettings settings) => new(settings.Revision, settings.TimeZoneId,
    settings.Clients.Select(client => new ClientFamilyPolicyContract(client.Id, client.Name, client.KidMode,
        client.Bedtime, client.Start, client.End, client.ComputerName)).ToArray(), settings.Pin is not null);

static CatalogItemContract ToCatalogContract(OnDemandCatalogItem item)
{
    var leaf = item.Children is null or { Count: 0 };
    var id = leaf && !string.IsNullOrWhiteSpace(item.Path) ? ServerMediaIds.ForPath(item.Path) : null;
    return new(item.Title, item.Kind, item.DurationText, item.Description, id,
        item.IsArchive ? $"/api/v1/channels/{item.ArchiveChannelId}/archive/{item.ArchiveMediaId}/playback?route=host&onDemand=true" : id is null ? null : $"/api/v1/media/{id}", item.Children?.Select(ToCatalogContract).ToArray() ?? []) { SourceLabel=item.SourceLabel, OutOfRotation=item.OutOfRotation };
}

static class ServerMediaIds
{
    public static string ForPath(string path) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(path.StartsWith("archive://",StringComparison.Ordinal)?path:Path.GetFullPath(path).ToUpperInvariant()))).ToLowerInvariant();
}
