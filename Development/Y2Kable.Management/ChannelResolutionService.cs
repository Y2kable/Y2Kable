using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record ChannelResolution(int Width, int Height, string Label)
{
    public string Key => $"{Width}x{Height}";
    public string Description => $"{Label} ({Width} x {Height})";
    // Presets offered by Tunarr's resolution control. Unlisted current sizes are retained.
    public static IReadOnlyList<ChannelResolution> All { get; } = [
        new(420,420,"420 x 420"), new(480,270,"270p"), new(576,320,"576 x 320"),
        new(640,360,"360p"), new(720,480,"720 x 480"), new(720,576,"576p"),
        new(800,480,"800 x 480"), new(854,480,"480p"), new(800,600,"800 x 600"),
        new(1024,768,"1024 x 768"), new(1280,720,"720p"), new(1920,1080,"1080p"), new(3840,2160,"2160p / 4K")];
    public static ChannelResolution? FromProfile(JsonObject? profile)
    {
        if (profile?["resolution"] is not JsonObject size) return null;
        var w = size["widthPx"]!.GetValue<int>(); var h = size["heightPx"]!.GetValue<int>();
        return All.FirstOrDefault(r => r.Width == w && r.Height == h) ?? new(w,h,$"{w} x {h}");
    }
}

public sealed class ChannelResolutionService : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _backups;
    public ChannelResolutionService(HttpClient? http = null, string? backups = null)
    {
        _http = http ?? new() { BaseAddress = new Uri(Y2KableRuntimeConfig.Load().TunarrBaseUrl), Timeout = TimeSpan.FromSeconds(15) };
        _backups = backups ?? Path.Combine(BetaPaths.LocalData(), "Y2Kable", "AdminTools", "channels", "backups");
    }
    public async Task<JsonObject[]> GetProfilesAsync(CancellationToken token = default) =>
        (await _http.GetFromJsonAsync<JsonArray>("/api/transcode_configs", token) ?? throw new IOException("Tunarr resolution settings unavailable.")).OfType<JsonObject>().ToArray();

    public async Task SetAsync(string channelId, string expectedProfileId, string expectedResolution, ChannelResolution selected)
    {
        if (!Guid.TryParse(channelId, out _)) throw new ArgumentException("Invalid channel.");
        if (!ChannelResolution.All.Contains(selected)) throw new ArgumentException("Select a supported Tunarr resolution.");
        await ProgramImportService.MutationGate.WaitAsync();
        try
        {
            var channel = await ReadChannel(channelId);
            var profileId = channel["transcodeConfigId"]?.GetValue<string>();
            var profiles = await GetProfilesAsync();
            var original = profiles.SingleOrDefault(p => p["id"]?.GetValue<string>() == profileId)
                ?? throw new IOException("The channel's Tunarr profile is unavailable. Refresh and try again.");
            if (profileId != expectedProfileId || ChannelResolution.FromProfile(original)?.Key != expectedResolution)
                throw new IOException("This channel's resolution changed elsewhere. Refresh before changing it.");
            if (selected.Key == expectedResolution) return;

            Directory.CreateDirectory(_backups);
            File.WriteAllText(Path.Combine(_backups, $"{channelId}-resolution-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}.json"),
                new JsonObject { ["channel"] = channel.DeepClone(), ["profile"] = original.DeepClone() }.ToJsonString());
            var nextProfile = (JsonObject)original.DeepClone();
            nextProfile["resolution"] = new JsonObject { ["widthPx"] = selected.Width, ["heightPx"] = selected.Height };
            // Never modify a shared profile. Reuse an identical configuration, or copy it.
            var target = profiles.FirstOrDefault(p => JsonNode.DeepEquals(EncodingSettings(p), EncodingSettings(nextProfile)));
            if (target is null)
            {
                nextProfile.Remove("id"); nextProfile["isDefault"] = false;
                nextProfile["name"] = $"Y2Kable - {channel["name"]} - {selected.Key}";
                using var created = await _http.PostAsJsonAsync("/api/transcode_configs", nextProfile);
                created.EnsureSuccessStatusCode();
                target = await created.Content.ReadFromJsonAsync<JsonObject>() ?? throw new IOException("Tunarr did not return the new resolution profile.");
            }
            // Refresh before saving to avoid overwriting an edit made while creating the profile.
            var current = await ReadChannel(channelId);
            if (!JsonNode.DeepEquals(ChannelManagerService.Editable(channel), ChannelManagerService.Editable(current)))
                throw new IOException("Channel settings changed elsewhere. Refresh before trying again.");
            var latestProfile = (await GetProfilesAsync()).SingleOrDefault(p => p["id"]?.GetValue<string>() == profileId);
            if (!JsonNode.DeepEquals(original, latestProfile)) throw new IOException("Tunarr's encoding settings changed. Refresh before trying again.");
            var targetId = target["id"]!.GetValue<string>();
            var nextChannel = ChannelManagerService.Editable(current);
            nextChannel["transcodeConfigId"] = targetId;
            using var saved = await _http.PutAsJsonAsync($"/api/channels/{channelId}", nextChannel);
            saved.EnsureSuccessStatusCode();
            var verified = await ReadChannel(channelId);
            var verifiedProfile = (await GetProfilesAsync()).SingleOrDefault(p => p["id"]?.GetValue<string>() == targetId);
            if (verified["transcodeConfigId"]?.GetValue<string>() != targetId ||
                !JsonNode.DeepEquals(EncodingSettings(nextProfile), verifiedProfile is null ? null : EncodingSettings(verifiedProfile)))
                throw new IOException("Tunarr's saved resolution could not be confirmed. Refresh to see its current setting.");
        }
        finally { ProgramImportService.MutationGate.Release(); }
    }
    private async Task<JsonObject> ReadChannel(string id) => await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}") ?? throw new IOException("Channel unavailable.");
    private static JsonObject EncodingSettings(JsonObject profile)
    {
        var copy = (JsonObject)profile.DeepClone();
        foreach (var key in new[] { "id", "name", "isDefault" }) copy.Remove(key);
        return copy;
    }
    public void Dispose() => _http.Dispose();
}
