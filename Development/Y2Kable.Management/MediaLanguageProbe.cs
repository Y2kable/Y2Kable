using System.Diagnostics;
using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class MediaLanguageProbe
{
    private sealed record CachedTracks(long Size,long Modified,MediaLanguageTrack[] Tracks);
    private readonly string _cacheFolder;
    public MediaLanguageProbe(string? cacheFolder=null) => _cacheFolder=cacheFolder ?? Path.Combine(Y2KableRuntimeConfig.Load().LibraryRoot,"Track Cache");
    private readonly Dictionary<string,(long Size,long Modified,MediaLanguageTrack[] Tracks)> _cache = new(StringComparer.OrdinalIgnoreCase);
    public async Task<MediaLanguageTrack[]> ReadAsync(string path, CancellationToken token = default)
    {
        var info = new FileInfo(path);
        if (_cache.TryGetValue(path, out var cached) && cached.Size == info.Length && cached.Modified == info.LastWriteTimeUtc.Ticks) return cached.Tracks;
        var cachePath=Path.Combine(_cacheFolder,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())))+".json");
        try
        {
            if(File.Exists(cachePath) && JsonSerializer.Deserialize<CachedTracks>(await File.ReadAllTextAsync(cachePath,token)) is {} stored && stored.Size==info.Length && stored.Modified==info.LastWriteTimeUtc.Ticks)
            { _cache[path]=(stored.Size,stored.Modified,stored.Tracks);return stored.Tracks; }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { }
        var start = new ProcessStartInfo(CommercialScanner.FindProbe()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-show_streams", "-of", "json", path }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not inspect media tracks.");
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch { if (!process.HasExited) process.Kill(); await process.WaitForExitAsync(CancellationToken.None); throw; }
        var json = await output; var errors = await error;
        if (process.ExitCode != 0) throw new IOException("Could not inspect tracks: " + errors);
        var tracks = Parse(json); _cache[path] = (info.Length, info.LastWriteTimeUtc.Ticks, tracks);
        try
        {
            Directory.CreateDirectory(_cacheFolder);var temporary=cachePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try { await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(new CachedTracks(info.Length,info.LastWriteTimeUtc.Ticks,tracks)),token);File.Move(temporary,cachePath,true); }
            finally { if(File.Exists(temporary))File.Delete(temporary); }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { /* Cache failure does not invalidate a successful probe. */ }
        return tracks;
    }
    public static MediaLanguageTrack[] Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        string Text(JsonElement node, string name) => node.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
        return doc.RootElement.GetProperty("streams").EnumerateArray().Where(s => Text(s, "codec_type") is "audio" or "subtitle").Select(s =>
        {
            var tags = s.TryGetProperty("tags", out var t) ? t : default;
            var disposition = s.TryGetProperty("disposition", out var d) ? d : default;
            string Tag(string name) => tags.ValueKind == JsonValueKind.Object ? Text(tags, name) : "";
            bool Flag(string name) => disposition.ValueKind == JsonValueKind.Object && disposition.TryGetProperty(name, out var f) && f.GetInt32() != 0;
            return new MediaLanguageTrack(s.GetProperty("index").GetInt32(), Text(s,"codec_type"), LanguagePreferences.Normalize(Tag("language")), Tag("title"), Flag("default"), Flag("forced"));
        }).ToArray();
    }
}
