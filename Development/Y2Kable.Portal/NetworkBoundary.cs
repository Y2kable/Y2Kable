using System.Net;
using System.Net.NetworkInformation;
namespace Y2Kable.Server;

public static class NetworkBoundary
{
    public static bool LocalOnly(NetworkConfig? config) => config is not { Enabled: true };
    public static string ManagementUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "http" || !u.IsLoopback || u.UserInfo.Length > 0 || u.AbsolutePath != "/" || u.Query.Length > 0 || u.Fragment.Length > 0 || url.Contains(';'))
            throw new InvalidDataException("Management must use one loopback HTTP origin.");
        return url;
    }
    public static bool LocalRequest(HttpContext c, string url)
    {
        var u = new Uri(ManagementUrl(url));
        var origin = c.Request.Headers.Origin.ToString();
        return c.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) &&
            string.Equals(c.Request.Host.Value, u.Authority, StringComparison.OrdinalIgnoreCase) &&
            (origin.Length == 0 || origin == u.GetLeftPart(UriPartial.Authority));
    }
    public static bool ViewerRequest(HttpContext c)
    {
        // Server names/addresses only, derived from this machine. No client registration or IP allowlist.
        var host = c.Request.Host.Host;
        var local = c.Connection.LocalIpAddress;
        var domain = IPGlobalProperties.GetIPGlobalProperties().DomainName;
        var ownName = host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            (domain.Length > 0 && host.Equals(Environment.MachineName + "." + domain, StringComparison.OrdinalIgnoreCase));
        var ownAddress = IPAddress.TryParse(host, out var address) && local is not null && address.Equals(local);
        if ((!ownName && !ownAddress) || (c.Request.Host.Port ?? 80) != c.Connection.LocalPort) return false;
        if (c.Request.Method is "GET" or "HEAD" or "OPTIONS") return true;
        return c.Request.HasJsonContentType() && string.Equals(c.Request.Headers.Origin.ToString(),
            c.Request.Scheme + "://" + c.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}
