using System.Net.Http.Json;
using System.Text.Json;

namespace Y2Kable.Core;

public sealed record ExternalPlayback(string Url, string Route)
{
    public string? UserAgent { get; init; }
    public string? Referrer { get; init; }
    public string Location(string host, string requestedRoute)
    {
        if (Route != requestedRoute) throw new IOException("The host did not provide the selected streaming route. Update the host and client together.");
        if (Route == "host")
        {
            if (!Url.StartsWith("/api/v1/iptv/", StringComparison.Ordinal) || Url.Contains("..") || Url.Contains('\\') || Url.Contains('?') || Url.Contains('#'))
                throw new IOException("The host returned an invalid relay address.");
            return InternetSource.Url(host.TrimEnd('/') + Url).AbsoluteUri;
        }
        return InternetSource.Url(Url).AbsoluteUri;
    }
}

public static class ExternalStreaming
{
    public static async Task<ExternalPlayback> Open(HttpClient http, string host, string channel, string? archiveMedia, string route, CancellationToken token = default, bool onDemand = false)
    {
        new ExternalStreamingSettings(route).Validate();
        _ = Guid.Parse(channel);
        if (archiveMedia is not null && (archiveMedia.Length != 64 || !archiveMedia.All(Uri.IsHexDigit)) && (onDemand || !Guid.TryParse(archiveMedia,out _)))
            throw new IOException("The Archive video identity is invalid.");
        var endpoint = archiveMedia is null ? "iptv" : "archive/" + archiveMedia + "/playback";
        using var response = await http.GetAsync(host.TrimEnd('/') + "/api/v1/channels/" + channel + "/" + endpoint + "?route=" + route + (onDemand ? "&onDemand=true" : ""), token);
        if (!response.IsSuccessStatusCode) throw new IOException("The selected external streaming route is unavailable.");
        var selected = await response.Content.ReadFromJsonAsync<ExternalPlayback>(cancellationToken: token)
            ?? throw new IOException("The host did not return a stream.");
        return selected with { Url = selected.Location(host, route) };
    }
}
