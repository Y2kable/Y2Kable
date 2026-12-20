using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class TunarrAdminService : IDisposable
{
    public static string MediaRoot => Y2Kable.Core.Y2KableRuntimeConfig.Load().MediaRoot;
    public static string Y2KableExecutable => Y2Kable.Core.Y2KableRuntimeConfig.Load().ClientExecutable;
    public static string HouseholdServerExecutable => Y2Kable.Core.Y2KableRuntimeConfig.Load().HouseholdServerExecutable;

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly Y2KableRuntimeConfig _config;
    private readonly string _baseUrl;

    public TunarrAdminService()
    {
        _config = Y2KableRuntimeConfig.Load();
        _baseUrl = _config.TunarrBaseUrl.TrimEnd('/');
    }

    public async Task<AdminSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default, bool includeLibraryDiagnostics = true)
    {
        try
        {
            var version = includeLibraryDiagnostics
                ? await _http.GetFromJsonAsync<VersionResponse>($"{_baseUrl}/api/version", cancellationToken) ?? new VersionResponse()
                : new VersionResponse { Tunarr = "Not checked" };
            var channels = await _http.GetFromJsonAsync<List<ChannelResponse>>($"{_baseUrl}/api/channels", cancellationToken)
                           ?? [];
            var inventory = includeLibraryDiagnostics ? ProgramInventory.Load(includeArchive:true) : [];
            var showRows = inventory.Select(r => new ShowHealthRow(r.Name, r.Available, r.Missing, r.Status, r.StatusColor)).ToList();

            using var channelSettings = new ChannelManagerService();
            System.Text.Json.Nodes.JsonObject[] profiles = [];
            // A missing profile list disables only this control, not the whole dashboard.
            try
            {
                using var resolutionService = new ChannelResolutionService();
                profiles = await resolutionService.GetProfilesAsync(cancellationToken);
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            catch (System.Text.Json.JsonException) { }
            catch (IOException) { }
            var channelRows = channels
                .OrderBy(channel => channel.Number)
                .Select(channel =>
                {
                    var sessions = channel.Sessions?.Sum(session => session.NumConnections) ?? 0;
                    var source=new ChannelBrandingStore().Playback(channel.Id);
                    var count=source?.Archive is {} archive ? archive.Videos.Count(v=>v.Enabled) : source?.Music?.Tracks.Length ?? (source?.Iptv is not null || source?.Weather is not null ? 1 : channel.ProgramCount);
                    var showsAvailable = source?.Archive is {} library ? library.Lineup.Count>0 : count>0;
                    var sourceLabel=source?.Archive is not null ? "Internet Archive" : source?.Iptv is not null ? "IPTV" : source?.Weather is not null ? "WeatherStar" : source?.Music is not null ? "Music" : "Media Library";
                    var status = showsAvailable ? (sessions > 0 ? "STREAMING" : "READY") : "NO AVAILABLE PROGRAMS";
                    var color = showsAvailable ? "#31C06B" : "#F0C85B";
                    return new ChannelHealthRow(
                        channel.Number.ToString(), channel.Name ?? "Unnamed channel", count,
                        sessions, status, color) { SourceLabel = " ("+sourceLabel+")" + (channelSettings.IsImportedChannel(channel.Id, source) ? " (Imported Channel)" : ""), Id = channel.Id, Hidden = channel.Stealth, HideDuringKidMode = channelSettings.HideDuringKidMode(channel.Id), TranscodeProfileId = channel.TranscodeConfigId, Resolution = ChannelResolution.FromProfile(profiles.FirstOrDefault(p => p["id"]?.GetValue<string>() == channel.TranscodeConfigId)) };
                })
                .ToList();

            return new AdminSnapshot(
                true,
                version.Tunarr ?? "Unknown",
                channels.Count,
                inventory.Sum(r => r.Available),
                inventory.Sum(r => r.Missing),
                channelRows,
                showRows,
                DateTimeOffset.Now);
        }
        catch
        {
            return new AdminSnapshot(false, "Offline", 0, 0, 0, [], [], DateTimeOffset.Now);
        }
    }

    private static string ProgramIdentity(ProgramResponse program)
    {
        var show = NormalizeIdentityPart(program.Show?.Title);
        var title = NormalizeIdentityPart(program.Title);
        var season = program.Season?.Index ?? -1;
        var episode = program.EpisodeNumber ?? -1;
        return $"{show}|{season}|{episode}|{title}";
    }

    private static string NormalizeIdentityPart(string? value) =>
        string.Concat((value ?? string.Empty).Where(char.IsLetterOrDigit)).ToUpperInvariant();

    public Task<(bool Success, string Message)> RearmTunarrAsync(CancellationToken cancellationToken = default) =>
        StartupHelperClient.RepairAsync(_config, cancellationToken);

    public async Task<(bool Success, string Message)> RescanContentAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsTunarrOnlineAsync(cancellationToken))
            return (false, "Tunarr is offline. Rearm it before rescanning content.");

        using var imports = new ProgramImportService();
        var restored = await imports.RestoreExistingProgramsAsync(token: cancellationToken);
        var scanned = await imports.RescanRegisteredFoldersAsync(cancellationToken);
        return (true, $"Rescanned {scanned} registered media folder(s). Restored {restored} existing program record(s). Unavailable folders were skipped; current channel rotations were preserved.");
    }

    public async Task<(bool Success, string Message)> ResetPlaybackSessionsAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsTunarrOnlineAsync(cancellationToken))
            return (false, "Tunarr is offline. Use Rearm Tunarr instead.");

        var channels = await _http.GetFromJsonAsync<List<ChannelResponse>>($"{_baseUrl}/api/channels", cancellationToken) ?? [];
        var cleared = 0;
        foreach (var channel in channels)
        {
            using var response = await _http.DeleteAsync($"{_baseUrl}/api/channels/{channel.Id}/sessions", cancellationToken);
            if (response.IsSuccessStatusCode) cleared++;
        }

        return (true, $"Playback sessions reset for {cleared} channel(s). Media, schedules, metadata, and favorites were not changed.");
    }

    public Task<(bool Success, string Message)> RepairTunarrAsync(CancellationToken cancellationToken = default) =>
        StartupHelperClient.RepairAsync(_config, cancellationToken);

    public void StartY2Kable()
    {
        if (!File.Exists(_config.ClientExecutable)) throw new FileNotFoundException("Y2Kable client was not found.", _config.ClientExecutable);
        Process.Start(new ProcessStartInfo(_config.ClientExecutable)
        {
            WorkingDirectory = Path.GetDirectoryName(_config.ClientExecutable)!,
            UseShellExecute = true
        });
    }

    public async Task<(bool Success, string Message)> StartHouseholdServerAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var check = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var current = await check.GetAsync(_config.HouseholdServerUrl.TrimEnd('/') + "/api/v1/health", cancellationToken);
            if (current.IsSuccessStatusCode)
                return (true, "The household server is already online on this PC.");
        }
        catch { }

        if (!File.Exists(_config.HouseholdServerExecutable))
            return (false, $"The household server was not found at {_config.HouseholdServerExecutable}");
        Process.Start(new ProcessStartInfo(_config.HouseholdServerExecutable)
        {
            WorkingDirectory = Path.GetDirectoryName(_config.HouseholdServerExecutable)!,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(250, cancellationToken);
            try
            {
                using var response = await probe.GetAsync(_config.HouseholdServerUrl.TrimEnd('/') + "/api/v1/health", cancellationToken);
                if (response.IsSuccessStatusCode)
                    return (true, "The local household server is online. It will keep running after Admin Tools closes.");
            }
            catch { }
        }
        return (false, "The household server was launched but did not answer within five seconds.");
    }

    private async Task<bool> IsTunarrOnlineAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync($"{_baseUrl}/api/version", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private static bool ChannelOwnsShow(int channelNumber, string show) => channelNumber switch
    {
        2 => show is "SpongeBob SquarePants" or "Ed, Edd n Eddy",
        3 => show is "The Simpsons" or "Futurama" or "Family Guy",
        4 => show is "The Crocodile Hunter" or "How It's Made" or "The Most Extreme" or "Future Weapons",
        5 => show is "Viva La Bam" or "Beavis and Butt-Head" or "Jackass",
        25 => show is "InuYasha" or "Fullmetal Alchemist (2003)",
        _ => false
    };

    public void Dispose() => _http.Dispose();

    private sealed class VersionResponse
    {
        [JsonPropertyName("tunarr")] public string? Tunarr { get; init; }
    }

    private sealed class ChannelResponse
    {
        [JsonPropertyName("transcodeConfigId")] public string TranscodeConfigId { get; init; } = "";
        [JsonPropertyName("stealth")] public bool Stealth { get; init; }
        [JsonPropertyName("id")] public string Id { get; init; } = "";
        [JsonPropertyName("number")] public int Number { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("programCount")] public int ProgramCount { get; init; }
        [JsonPropertyName("sessions")] public List<SessionResponse>? Sessions { get; init; }
    }

    private sealed class SessionResponse
    {
        [JsonPropertyName("numConnections")] public int NumConnections { get; init; }
    }

    private sealed class ProgramEnvelope
    {
        [JsonPropertyName("program")] public ProgramResponse? Program { get; init; }
    }

    private sealed class ProgramResponse
    {
        [JsonPropertyName("externalId")] public string? ExternalId { get; init; }
        [JsonPropertyName("state")] public string? State { get; init; }
        [JsonPropertyName("title")] public string? Title { get; init; }
        [JsonPropertyName("episodeNumber")] public int? EpisodeNumber { get; init; }
        [JsonPropertyName("season")] public SeasonResponse? Season { get; init; }
        [JsonPropertyName("show")] public ShowResponse? Show { get; init; }
    }

    private sealed class SeasonResponse
    {
        [JsonPropertyName("index")] public int? Index { get; init; }
    }

    private sealed class ShowResponse
    {
        [JsonPropertyName("title")] public string? Title { get; init; }
    }
}
