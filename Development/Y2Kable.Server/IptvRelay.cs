using System.IO;
using System.Net.Http;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Y2Kable.Core;
namespace Y2Kable.Server;

// Byte passthrough for HLS and seekable files. No decoder, encoder or FFmpeg process.
public sealed class IptvRelay : IDisposable
{
    sealed class Resource(string url) { public string Url = url; public DateTimeOffset Used = DateTimeOffset.UtcNow; }
    sealed class Session(string channel, string url, string? userAgent, string? referrer)
    {
        public string Channel = channel;
        public bool IsArchive;
        public Uri? ArchiveMirror;
        public string? UserAgent = userAgent, Referrer = referrer;
        public DateTimeOffset Used = DateTimeOffset.UtcNow;
        public readonly ConcurrentDictionary<string, Resource> Resources = new(new[] { new KeyValuePair<string, Resource>("live", new(url)) });
        public readonly Dictionary<string, string> Ids = new(StringComparer.Ordinal) { [url] = "live" };
    }
    readonly ConcurrentDictionary<string, Session> sessions = new();
    readonly ArchiveMovieIndex archiveIndex = new();
    readonly HttpClient http;
    readonly TimeSpan idleTimeout;
    readonly string routePrefix;
    public IptvRelay(HttpClient? client = null, TimeSpan? readTimeout = null, string prefix = "/api/v1/iptv")
    {
        http = client ?? new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = Timeout.InfiniteTimeSpan };
        routePrefix = prefix;
        idleTimeout = readTimeout ?? TimeSpan.FromSeconds(30);
    }
    public string Open(string channel, string url, string? userAgent = null, string? referrer = null)
    {
        return OpenSession(channel,url,userAgent,referrer,false);
    }
    internal string OpenArchive(string channel, string url) => OpenSession(channel,url,null,null,true);
    string OpenSession(string channel, string url, string? userAgent, string? referrer, bool isArchive)
    {
        InternetSource.Url(url);
        foreach (var pair in sessions.Where(p => p.Value.Used < DateTimeOffset.UtcNow.AddMinutes(-30))) sessions.TryRemove(pair.Key, out _);
        if (sessions.Count >= 128) { var oldest = sessions.MinBy(p => p.Value.Used); sessions.TryRemove(oldest.Key, out _); }
        var id = Guid.NewGuid().ToString("N"); sessions[id] = new(channel, url, userAgent, referrer) { IsArchive = isArchive };
        return $"{routePrefix}/{channel}/{id}/live";
    }
    public void Close(string channel,string session) { if(sessions.TryGetValue(session,out var value)&&value.Channel==channel)sessions.TryRemove(session,out _); }
    public void Map(WebApplication app) => app.MapMethods("/api/v1/iptv/{channel}/{session}/{resource}", ["GET", "HEAD"], Send);
    public async Task Send(HttpContext context, string channel, string session, string resource)
    {
        if (!sessions.TryGetValue(session, out var state) || state.Channel != channel || state.Used < DateTimeOffset.UtcNow.AddMinutes(-30) || !state.Resources.TryGetValue(resource, out var item)) { context.Response.StatusCode = 404; return; }
        state.Used = item.Used = DateTimeOffset.UtcNow;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        try
        {
            // Keep separate header deadlines so an obsolete mirror cannot consume the canonical retry.
            using var response = await OpenResponse(context, state, item, resource, context.RequestAborted);
            timeout.CancelAfter(idleTimeout);
            context.Response.Headers.CacheControl = "no-store";
            if (!response.IsSuccessStatusCode)
            {
                context.Response.StatusCode = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? 502 : (int)response.StatusCode;
                if (response.Content.Headers.ContentRange is {} failedRange) context.Response.Headers.ContentRange = failedRange.ToString();
                return; // Never copy upstream error pages, which can echo credentials.
            }
            var media = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            var actual = response.RequestMessage?.RequestUri ?? new Uri(item.Url);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var key in new[] { "Accept-Ranges", "ETag", "Last-Modified" })
                if (response.Headers.TryGetValues(key, out var values) || response.Content.Headers.TryGetValues(key, out values)) context.Response.Headers[key] = values.ToArray();
            if (response.Content.Headers.ContentRange is {} contentRange) context.Response.Headers.ContentRange = contentRange.ToString();
            if (context.Request.Method == "HEAD") { context.Response.ContentType = media; context.Response.ContentLength = response.Content.Headers.ContentLength; return; }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var prefix = new byte[10]; var prefixCount = 0;
            while (prefixCount < prefix.Length)
            {
                timeout.CancelAfter(idleTimeout);
                var read = await stream.ReadAsync(prefix.AsMemory(prefixCount), timeout.Token);
                if (read == 0) break; prefixCount += read;
            }
            var playlist = media.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) || actual.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                || Encoding.UTF8.GetString(prefix, 0, prefixCount).TrimStart('\uFEFF').StartsWith("#EXTM3U", StringComparison.Ordinal);
            if (playlist)
            {
                const int limit = 4 * 1024 * 1024;
                if (response.Content.Headers.ContentLength > limit) throw new IOException();
                using var memory = new MemoryStream(); memory.Write(prefix, 0, prefixCount);
                var buffer = new byte[16384];
                while (true)
                {
                    timeout.CancelAfter(idleTimeout); var read = await stream.ReadAsync(buffer, timeout.Token);
                    if (read == 0) break; if (memory.Length + read > limit) throw new IOException(); memory.Write(buffer, 0, read);
                }
                string Map(string value)
                {
                    var target = new Uri(actual, value).AbsoluteUri; InternetSource.Url(target);
                    lock (state.Ids)
                    {
                        if (!state.Ids.TryGetValue(target, out var key))
                        {
                            // Keep recent DVR resources while bounding long-running live sessions.
                            if (state.Resources.Count >= 12000)
                                foreach (var pair in state.Resources.Where(p => p.Key != "live").OrderBy(p => p.Value.Used).Take(2000))
                                    if (state.Resources.TryRemove(pair.Key, out var removed)) state.Ids.Remove(removed.Url);
                            key = Guid.NewGuid().ToString("N"); state.Resources[key] = new(target); state.Ids[target] = key;
                        }
                        state.Resources[key].Used = DateTimeOffset.UtcNow;
                        return $"{routePrefix}/{channel}/{session}/{key}";
                    }
                }
                var text = Encoding.UTF8.GetString(memory.ToArray()).TrimStart('\uFEFF');
                var rewritten = string.Join("\n", text.Split('\n').Select(line =>
                {
                    var trimmed = line.Trim(); if (trimmed.Length == 0) return line;
                    if (!trimmed.StartsWith('#')) return Map(trimmed);
                    return Regex.Replace(line, "\\bURI=\"([^\"]+)\"", m => "URI=\"" + Map(m.Groups[1].Value) + "\"");
                }));
                context.Response.Headers.Remove("Content-Range"); context.Response.Headers.Remove("ETag"); context.Response.Headers.Remove("Accept-Ranges");
                context.Response.StatusCode = 200; context.Response.ContentType = "application/vnd.apple.mpegurl";
                await context.Response.WriteAsync(rewritten, context.RequestAborted); return;
            }
            context.Response.ContentType = media; context.Response.ContentLength = response.Content.Headers.ContentLength;
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            if (state.IsArchive && media.Equals("video/mp4", StringComparison.OrdinalIgnoreCase)
                && await archiveIndex.TrySend(context, item.Url, response, stream, prefix.AsMemory(0,prefixCount),
                    token => OpenResponse(context, state, item, resource, token, useMirror:false), idleTimeout)) return;
            await context.Response.Body.WriteAsync(prefix.AsMemory(0, prefixCount), context.RequestAborted);
            var chunk = new byte[65536];
            while (true)
            {
                timeout.CancelAfter(idleTimeout); var read = await stream.ReadAsync(chunk, timeout.Token);
                if (read == 0) break;
                state.Used = item.Used = DateTimeOffset.UtcNow;
                // A paused viewer can exert backpressure. Time out stalled sources, not paused readers.
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                await context.Response.Body.WriteAsync(chunk.AsMemory(0, read), context.RequestAborted);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or ArgumentException)
        { if (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested) { context.Response.Clear(); context.Response.StatusCode = 502; await context.Response.WriteAsync("The external stream is unavailable."); } else context.Abort(); }
    }
    async Task<HttpResponseMessage> OpenResponse(HttpContext context, Session state, Resource item, string resource, CancellationToken token, bool useMirror = true)
    {
        var original = new Uri(item.Url);
        var archiveFile = state.IsArchive && resource == "live" && original.Scheme == "https"
            && original.Host.Equals("archive.org", StringComparison.OrdinalIgnoreCase) && original.UserInfo.Length == 0;
        // VLC requests the MP4 index and the playback offset separately. Like direct VLC,
        // stay on the mirror that served this file until the session ends or that mirror fails.
        var mirror = archiveFile && useMirror ? Volatile.Read(ref state.ArchiveMirror) : null;
        if (mirror is not null && context.Request.Headers.Range.Count > 0)
        {
            try
            {
                var response = await Request(mirror);
                if (response.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable)
                    return response;
                response.Dispose();
            }
            catch (HttpRequestException) when (!token.IsCancellationRequested) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            Interlocked.CompareExchange(ref state.ArchiveMirror, null, mirror);
        }

        var canonical = await Request(original);
        if (archiveFile && canonical.StatusCode == HttpStatusCode.PartialContent &&
            canonical.RequestMessage?.RequestUri is { Scheme: "https", IsDefaultPort: true } destination &&
            destination.UserInfo.Length == 0 && destination.Host.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase))
            Volatile.Write(ref state.ArchiveMirror, destination);
        return canonical;

        async Task<HttpResponseMessage> Request(Uri address)
        {
            using var headersDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            headersDeadline.CancelAfter(idleTimeout);
            using var request = new HttpRequestMessage(context.Request.Method == "HEAD" ? HttpMethod.Head : HttpMethod.Get, address);
            if (context.Request.Headers.Range.Count > 0 && RangeHeaderValue.TryParse(context.Request.Headers.Range.ToString(), out var range)) request.Headers.Range = range;
            if (context.Request.Headers.IfRange.Count > 0) request.Headers.TryAddWithoutValidation("If-Range", context.Request.Headers.IfRange.ToString());
            if (!string.IsNullOrWhiteSpace(state.UserAgent)) request.Headers.TryAddWithoutValidation("User-Agent", state.UserAgent);
            if (!string.IsNullOrWhiteSpace(state.Referrer)) request.Headers.Referrer = InternetSource.Url(state.Referrer);
            if (!string.IsNullOrEmpty(address.UserInfo)) request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(address.UserInfo))));
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headersDeadline.Token);
        }
    }
    public void Dispose() => http.Dispose();
}
