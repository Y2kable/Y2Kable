using System.Net;
using Y2Kable.Core;

namespace Y2Kable.Server;

public static class ExternalStreamingRoutes
{
    public static void Map(WebApplication app, IptvRelay relay, ChannelBrandingStore branding,CommercialLibraryStore? commercials=null,string? programs=null)
    {
        app.MapGet("/api/v1/channels/{id}/iptv", async (HttpContext context, string id, CancellationToken token) =>
        {
            if (!Guid.TryParse(id, out _)) return Results.NotFound();
            var source = branding.Load(id)?.Iptv;
            if (source is null) return Results.NotFound();
            var route = context.Request.Query["route"].FirstOrDefault() ?? "host";
            if (route is not ("host" or "direct")) return Results.BadRequest();
            // Remote viewers enter through the paired, certificate-pinned portal.
            // Never disclose protected upstream addresses directly to a LAN HTTP caller.
            if (route == "direct" && !IsLocal(context)) return Results.StatusCode(403);
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                source.Validate();
                if (source.SourceId is {} secret) source = new IptvCredentialStore().LoadSource(secret);
                var resolved = source.ProviderId is {} provider
                    ? source with {Url=new IptvCredentialStore().Load(provider).Stream(source.ProviderStreamId!.Value, source.ProviderFormat)}
                    : await InternetSource.ResolvePlayback(source, token);
                if (resolved.UserAgent?.Any(char.IsControl)==true || resolved.Referrer?.Any(char.IsControl)==true) throw new ArgumentException();
                if (!string.IsNullOrEmpty(resolved.Referrer)) InternetSource.Url(resolved.Referrer);
                return Results.Ok(route=="direct"
                    ? new ExternalPlayback(resolved.Url, route){UserAgent=resolved.UserAgent,Referrer=resolved.Referrer}
                    : new ExternalPlayback(relay.Open(id,resolved.Url,resolved.UserAgent,resolved.Referrer),route));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or ArgumentException or OperationCanceledException)
            { return Results.Problem("The station could not be loaded. Check its source in Admin Tools.", statusCode: 502); }
        });
        app.MapGet("/api/v1/channels/{id}/archive/{media}/playback", (HttpContext context, string id, string media) =>
        {
            if (!Guid.TryParse(id, out _)) return Results.NotFound();
            var saved=context.Request.Query["onDemand"]=="true"?branding.Load(id):branding.Playback(id);
            var video = saved?.Archive?.Videos.SingleOrDefault(v =>!v.IsLibrary&&v.Id == media);
            if(video is null && context.Request.Query["onDemand"]=="true")video=saved?.LibraryOnly.FirstOrDefault(v=>v.Id==media);
            var url=video is {Enabled:true}?video.Url:context.Request.Query["onDemand"]=="true"?null:RemoteFillerSources.ForChannel(id,saved,(commercials??new CommercialLibraryStore()).Load(),programs??Y2KableRuntimeConfig.Load().ProgramCatalogRoot).GetValueOrDefault(media);
            if(url is null || context.Request.Query["onDemand"]=="true" && video?.IncludeOnDemand!=true)return Results.NotFound();
            var route = context.Request.Query["route"].FirstOrDefault() ?? "host";
            if (route is not ("host" or "direct")) return Results.BadRequest();
            if (route == "direct" && !IsLocal(context)) return Results.StatusCode(403);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new ExternalPlayback(route == "direct" ? url : relay.OpenArchive(id, url), route));
        });
    }
    private static bool IsLocal(HttpContext context) => context.Connection.RemoteIpAddress is {} ip && IPAddress.IsLoopback(ip);
}
