using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Y2Kable.Streaming;

public interface IStreamSource : IDisposable
{
    Task<string> OpenAsync(string channel, CancellationToken token);
    Task<string> ReadPlaylistAsync(string channel, string file, CancellationToken token);
    Task<byte[]> ReadSegmentAsync(string channel, string file, CancellationToken token);
    string? ClockPath(string channel);
    Task ReleaseAsync(string channel, CancellationToken token) => Task.CompletedTask;
}

// Request-driven only. No startup probes, producer processes, retries, or channel warming.
public sealed class TunarrStreamSource(string baseUrl) : IStreamSource
{
    private readonly Uri _origin = new(baseUrl.TrimEnd('/') + "/");
    private readonly HttpClient _http = CreateHttpClient();
    private static HttpClient CreateHttpClient()
    {
        var client=new HttpClient(new SocketsHttpHandler {UseProxy=false}) {Timeout=TimeSpan.FromSeconds(25)};
        client.DefaultRequestHeaders.Add("X-Y2Kable-Stream-Client",Guid.NewGuid().ToString());
        return client;
    }
    private readonly SemaphoreSlim _settingsGate = new(1);
    private string? _root;
    public async Task<string> OpenAsync(string channel, CancellationToken token)
    {
        if (!_origin.IsLoopback) throw new InvalidOperationException("Stream delivery must run on the Tunarr server.");
        if (_root is null)
        {
            await _settingsGate.WaitAsync(token);
            try
            {
                if (_root is null)
                {
                    var settings = await _http.GetFromJsonAsync<JsonObject>(new Uri(_origin,"api/ffmpeg-settings"),token);
                    var root = settings?["transcodeDirectory"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
                        throw new IOException("Tunarr's stream directory is unavailable.");
                    _root = Path.GetFullPath(root);
                }
            }
            finally { _settingsGate.Release(); }
        }
        return await _http.GetStringAsync(new Uri(_origin,$"stream/channels/{channel}.m3u8?mode=hls"),token);
    }
    public async Task<string> ReadPlaylistAsync(string channel, string file, CancellationToken token)
    {
        ValidateFile(file);
        // Normal playback request maintains Tunarr's heartbeat/segment cleanup. Its shared,
        // position-trimmed result is never used as this gateway's delivered playlist.
        _ = await _http.GetStringAsync(new Uri(_origin,$"stream/channels/{channel}/hls/{file}"),token);
        using var stream = new FileStream(Path.Combine(_root!,"stream_"+channel,file),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync(token);
        if (!text.EndsWith('\n') || !text.StartsWith("#EXTM3U")) throw new IOException("The stream playlist is being updated.");
        return ProducerPresentation.Annotate(text,Path.Combine(_root!,"stream_"+channel,"y2kable-transitions.json"));
    }
    public async Task<byte[]> ReadSegmentAsync(string channel, string file, CancellationToken token)
    {
        ValidateFile(file);
        using var response = await _http.GetAsync(new Uri(_origin,$"stream/channels/{channel}/hls/{file}"),HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        const int maxSegment = 16*1024*1024;
        if (response.Content.Headers.ContentLength > maxSegment) throw new IOException("Video segment exceeds cache limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        int count;
        while ((count = await stream.ReadAsync(buffer,token)) > 0)
        {
            if (output.Length + count > maxSegment) throw new IOException("Video segment exceeds cache limit.");
            output.Write(buffer,0,count);
        }
        return output.ToArray();
    }
    public string? ClockPath(string channel) => _root is null ? null : Path.Combine(_root,"stream_"+channel,"y2kable-live-clock.json");
    public async Task ReleaseAsync(string channel, CancellationToken token)
    {
        using var response=await _http.DeleteAsync(new Uri(_origin,$"stream/channels/{channel}/hls/connection"),token);
        if(response.StatusCode!=System.Net.HttpStatusCode.NotFound)response.EnsureSuccessStatusCode();
    }
    public static void ValidateFile(string file)
    {
        if (!Regex.IsMatch(file,@"\A[a-zA-Z0-9_-]+\.(m3u8|ts|mp4|m4s|aac|vtt)\z"))
            throw new ArgumentException("Unsupported stream resource.");
    }
    public static string ReferenceFile(string reference, string channel)
    {
        if (!Uri.TryCreate(new Uri("http://127.0.0.1/"),reference,out var uri) || uri.Query.Length>0 || uri.Fragment.Length>0)
            throw new ArgumentException("Invalid stream reference.");
        // References are resolved only to the configured Tunarr origin, never fetched from the supplied host.
        var file = Path.GetFileName(uri.AbsolutePath);
        ValidateFile(file);
        if (uri.AbsolutePath != "/"+file && uri.AbsolutePath != $"/stream/channels/{channel}/hls/{file}")
            throw new ArgumentException("Stream reference is outside this channel.");
        return file;
    }
    public void Dispose() { _http.Dispose(); _settingsGate.Dispose(); }
}
