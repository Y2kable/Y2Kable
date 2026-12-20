using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Y2Kable.Core;

/// <summary>Administrative Streams requests using the existing per-PC pairing, without a viewer.</summary>
public sealed class StreamsClientConnection(string dataRoot)
{
    private ServerAdvertisement? lastEndpoint;
    private string? lastCredential;
    private string? lastAddress;

    public async Task<StreamsSnapshot> SendAsync(StreamsRequest request, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var saved = PairedHostAccess.LoadSettings(dataRoot)
                ?? throw new IOException("This PC has not connected to a Y2Kable Host yet. Complete the initial client setup, then return to External Video.");
            var identityKey = saved.ClientId ?? saved.ProtectedToken;
            var endpoint = lastCredential == identityKey && lastAddress == saved.Server.Address && lastEndpoint is not null && SameHost(lastEndpoint, saved.Server)
                ? lastEndpoint : saved.Server;
            using var http = await ConnectAsync(saved, endpoint, timeout.Token);
            lastCredential = identityKey;
            lastAddress = saved.Server.Address;
            // Discovery retries only the read-only identity check. Never replay an uncertain write.
            using var response = await http.PostAsJsonAsync("streams/manage", request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new UnauthorizedAccessException("This PC's connection is unavailable. Reconnect through Client settings.");
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new UnauthorizedAccessException("PIN not accepted. Enter the host's admin PIN and try again.");
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new IOException("Too many PIN attempts. Wait a moment, then try again.");
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.Conflict)
                    throw new InvalidOperationException("The library changed on another PC. Reopen this entry and try again.");
                if (response.StatusCode == HttpStatusCode.BadRequest)
                    throw new ArgumentException("Check the video name and web address, then try again.");
                throw new IOException("The host could not complete this request. Try again.");
            }
            return await response.Content.ReadFromJsonAsync<StreamsSnapshot>(cancellationToken: timeout.Token)
                ?? throw new IOException("The host returned an empty response. Try again.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new IOException("The host did not respond. Check that it is awake and connected to your network, then try again."); }
        catch (HttpRequestException)
        { throw new IOException(request.Action == "list" ? "The host could not be reached. Check that it is awake and connected to your network, then try again." : "The connection was interrupted. Check the stream list before trying the change again."); }
        catch (CryptographicException)
        { throw new IOException("This Windows account cannot read the saved connection. Open Client settings for this account."); }
        catch (JsonException)
        { throw new IOException("The host returned an unreadable response. Try again."); }
    }

    private async Task<HttpClient> ConnectAsync(ConnectionSettings settings, ServerAdvertisement endpoint, CancellationToken ct)
    {
        var identity=settings.Server;
        async Task<HttpClient> Probe(ServerAdvertisement candidate)
        {
            var http = PairedHostAccess.Configured(settings with{Server=candidate});
            try
            {
                using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var response = await http.GetAsync("server", probeTimeout.Token);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw new UnauthorizedAccessException("This PC's connection is unavailable. Reconnect through Client settings.");
                response.EnsureSuccessStatusCode();
                var actual = await response.Content.ReadFromJsonAsync<ServerAdvertisement>(cancellationToken: probeTimeout.Token);
                if (actual is null || !SameHost(actual, identity))
                    throw new UnauthorizedAccessException("The host identity did not match this PC's saved connection.");
                lastEndpoint = candidate;
                return http;
            }
            catch { http.Dispose(); throw; }
        }
        try { return await Probe(endpoint); }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

        // As in the viewer, a changed IP must retain the same pinned certificate and host ID.
        try
        {
            using var dnsTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dnsTimeout.CancelAfter(TimeSpan.FromSeconds(2));
            var ips = await Dns.GetHostAddressesAsync(identity.ServerName, dnsTimeout.Token);
            foreach (var ip in ips.Where(i => i.AddressFamily == AddressFamily.InterNetwork && i.ToString() != endpoint.Address).Take(3))
            {
                try { return await Probe(identity with { Address = ip.ToString() }); }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (SocketException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        var found = (await PairedHostAccess.DiscoverAsync(ct)).FirstOrDefault(s => SameHost(s, identity));
        if (found is not null) return await Probe(found);
        throw new IOException("The host could not be reached. Check that it is awake and connected to your network, then try again.");
    }
    private static bool SameHost(ServerAdvertisement a, ServerAdvertisement b) =>
        a.ServerId == b.ServerId && a.CertificateSha256.Equals(b.CertificateSha256, StringComparison.OrdinalIgnoreCase);
}
