using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Y2Kable.Core;

public sealed record ResolvedStream(string Url, string UserAgent, string? Referrer) { public bool FiniteMedia {get;init;} }

/// <summary>Bounded extraction of public HTML players. Does not run scripts or acquire login/DRM credentials.</summary>
public sealed class StreamLinkResolver : IDisposable
{
    public const string Agent = "Mozilla/5.0 Y2Kable/0.3 Streams";
    readonly HttpClient http;
    public StreamLinkResolver(HttpMessageHandler? handler = null) => http = new(handler ?? new HttpClientHandler
    { AllowAutoRedirect = true, MaxAutomaticRedirections = 5, AutomaticDecompression = DecompressionMethods.All, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
    static IEnumerable<Match> Matches(string value, string pattern) => Regex.Matches(value, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromMilliseconds(300)).Cast<Match>();
    static Dictionary<string,string> Attributes(string tag) => Matches(tag, "([\\w:-]+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+))")
        .GroupBy(m => m.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups.Cast<Group>().Skip(2).First(x => x.Success).Value), StringComparer.OrdinalIgnoreCase);
    public async Task<ResolvedStream> Resolve(string link, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { return await Visit(StreamsLibrary.ValidateLink(link), null, 0, new HashSet<string>(), timeout.Token); }
        catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or RegexMatchTimeoutException or ArgumentException)
        { throw new IOException("This link could not be played. Try a direct video link, or check whether the website requires a sign-in or a supported player."); }
    }
    async Task<ResolvedStream> Visit(Uri url, string? referrer, int depth, HashSet<string> visited, CancellationToken token)
    {
        StreamsLibrary.ValidateLink(url.AbsoluteUri);
        if (depth > 2 || visited.Count >= 8 || !visited.Add(url.AbsoluteUri)) throw new IOException();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", Agent);
        if (referrer is not null) request.Headers.Referrer = new Uri(referrer);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var actual = response.RequestMessage?.RequestUri ?? url;
        StreamsLibrary.ValidateLink(actual.AbsoluteUri);
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        if (type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) || type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) || type == "application/dash+xml" ||
            (type is "" or "application/octet-stream" && Regex.IsMatch(actual.AbsolutePath, @"\.(mp4|m4v|webm|mkv|mov|m3u8|mpd|mp3|aac|ts)$", RegexOptions.IgnoreCase)))
            return new(actual.AbsoluteUri, Agent, referrer) {FiniteMedia=response.Content.Headers.ContentLength is >0 && (type is "video/mp4" or "video/webm" or "video/x-matroska" or "audio/mpeg" || Regex.IsMatch(actual.AbsolutePath,@"\.(mp4|m4v|webm|mkv|mov|mp3|wav|flac)$",RegexOptions.IgnoreCase))};
        if (type.Length > 0 && !type.Contains("html", StringComparison.OrdinalIgnoreCase) && !type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) throw new IOException();
        const int limit = 2 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit) throw new IOException();
        await using var body = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream(); var block = new byte[16384];
        while (true) { var n = await body.ReadAsync(block, token); if (n == 0) break; if (buffer.Length + n > limit) throw new IOException(); buffer.Write(block, 0, n); }
        var html = Encoding.UTF8.GetString(buffer.ToArray());
        if (html.TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("#EXTM3U")) return new(actual.AbsoluteUri, Agent, referrer);
        var links = new List<string>(); var frames = new List<string>();
        foreach (var match in Matches(html, @"<(video|audio|source|meta|iframe)\b[^>]*>"))
        {
            var a = Attributes(match.Value); var tag = match.Groups[1].Value.ToLowerInvariant();
            if (tag == "meta" && a.TryGetValue("property", out var property) && property is "og:video" or "og:video:url" or "og:video:secure_url" && a.TryGetValue("content", out var content)) links.Add(content);
            else if (a.TryGetValue("src", out var src)) (tag == "iframe" ? frames : links).Add(src);
        }
        // Read literal player URLs, including source assignments and literal atob calls.
        // Never execute page JavaScript. Extensionless endpoints are checked by Visit
        // using their response type/body, with the embedding page kept as Referer.
        const string playerSource = """(?<![\w$])["']?(?<key>source|file|contentUrl|hls|src)["']?\s*[:=]\s*(?:(?:window\.)?atob\(\s*(?<encodedQuote>["'])(?<encoded>[A-Za-z0-9+/=\s]{1,16384})\k<encodedQuote>\s*\)|(?<quote>["'])(?<url>[^"'\r\n]{1,8192})\k<quote>)""";
        foreach (var m in Matches(html, playerSource))
        {
            string value;
            try { value = m.Groups["encoded"].Success
                ? Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups["encoded"].Value))
                : m.Groups["url"].Value.Replace("\\/", "/"); }
            catch (FormatException) { continue; }
            if (value.Length > 8192) continue;
            // Generic src attributes also occur on unrelated page assets.
            if (!m.Groups["key"].Value.Equals("src", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(value, @"\.(mp4|webm|m3u8|mpd)(\?|$)", RegexOptions.IgnoreCase))
                links.Add(WebUtility.HtmlDecode(value));
        }
        foreach (var value in links.Concat(frames).Distinct().Take(6))
        {
            if (!Uri.TryCreate(actual, value, out var candidate)) continue;
            try { return await Visit(candidate, actual.AbsoluteUri, depth + 1, visited, token); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or ArgumentException) { }
        }
        throw new IOException();
    }
    public void Dispose() => http.Dispose();
}
