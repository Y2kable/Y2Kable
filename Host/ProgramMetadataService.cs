using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.IO;

namespace Y2Kable;

public sealed class ProgramMetadataService(string tunarrBaseUrl, TimeSpan playbackDelay) : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public async Task<ProgramMetadata> GetCurrentAsync(string channelId, CancellationToken cancellationToken = default, TimeSpan? delayOverride = null)
    {
        var playbackTime = DateTimeOffset.Now - (delayOverride ?? playbackDelay);
        var from = Uri.EscapeDataString(playbackTime.AddMinutes(-2).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
        var to = Uri.EscapeDataString(playbackTime.AddHours(1).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
        var url = $"{tunarrBaseUrl}/api/channels/{channelId}/lineup?from={from}&to={to}&includePrograms=true";

        using var document = JsonDocument.Parse(await _http.GetStringAsync(url, cancellationToken));
        var targetMs = playbackTime.ToUnixTimeMilliseconds();
        var programs = document.RootElement.GetProperty("programs");
        JsonElement selected = default;

        foreach (var item in programs.EnumerateArray())
        {
            if (!item.TryGetProperty("start", out var start) || !item.TryGetProperty("stop", out var stop)) continue;
            if (start.GetDouble() <= targetMs && stop.GetDouble() > targetMs)
            {
                selected = item;
                break;
            }
        }

        if (selected.ValueKind == JsonValueKind.Undefined)
            selected = programs.EnumerateArray().FirstOrDefault();
        if (selected.ValueKind == JsonValueKind.Undefined || !selected.TryGetProperty("program", out var program))
            throw new InvalidOperationException("Tunarr returned no current program.");

        var runtime = Y2Kable.Core.Y2KableRuntimeConfig.Load();
        var availability = await Task.Run(() => GuideMetadataCatalog.LoadAvailability(runtime.ProgramCatalogRoot, runtime.MediaRoot), cancellationToken);
        if (!availability.ProgramAvailable(program)) throw new InvalidOperationException("The current file is unavailable.");
        var rawTitle = Text(program, "title") ?? string.Empty;
        var showName = program.TryGetProperty("show", out var show)
            ? CleanDisplayTitle(Text(show, "title") ?? string.Empty)
            : string.Empty;
        if (string.Equals(showName, "Family Guy (1999)", StringComparison.OrdinalIgnoreCase))
            showName = "Family Guy";
        var episodeTitle = CleanDisplayTitle(rawTitle);
        if (string.IsNullOrWhiteSpace(episodeTitle)) episodeTitle = showName;
        if (string.IsNullOrWhiteSpace(showName)) showName = episodeTitle;
        var metadata = await Task.Run(() => GuideMetadataCatalog.Load(runtime.ProgramCatalogRoot, runtime.MediaRoot), cancellationToken);
        (showName, episodeTitle) = metadata.ResolveTitles(program, showName, episodeTitle);
        var season = program.TryGetProperty("season", out var seasonNode) && seasonNode.TryGetProperty("index", out var seasonIndex)
            ? seasonIndex.GetInt32()
            : (int?)null;
        var episode = program.TryGetProperty("episodeNumber", out var episodeNode) && episodeNode.ValueKind == JsonValueKind.Number
            ? episodeNode.GetInt32()
            : (int?)null;
        var summary = metadata.ResolveSummary(program, showName, CleanDescription(Text(program, "summary")));
        if (string.Equals(summary, episodeTitle, StringComparison.OrdinalIgnoreCase)) summary = null;

        var startTime = DateTimeOffset.FromUnixTimeMilliseconds((long)selected.GetProperty("start").GetDouble()).LocalDateTime;
        var stopTime = DateTimeOffset.FromUnixTimeMilliseconds((long)selected.GetProperty("stop").GetDouble()).LocalDateTime;
        var episodeCode = season.HasValue && episode.HasValue ? $"S{season:00} E{episode:00}" : string.Empty;

        return new ProgramMetadata(showName, episodeTitle, episodeCode, summary, startTime, stopTime)
            { CropTo43 = metadata.ResolveCrop(program, showName), UseItemTitle = metadata.UsesItemTitle(program, showName) };
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string CleanDisplayTitle(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var title = Path.GetFileNameWithoutExtension(value).Trim();
        title = Regex.Replace(title, @"\[[^\]]*\]", " ");
        title = Regex.Replace(title,
            @"\s*[\(\[][^\)\]]*(?:2160p|1080p|720p|480p|web[- .]?dl|webrip|bluray|brrip|dvdrip|hdtv|x26[45]|h\.?26[45]|hevc|av1|aac|eac3|ddp|dts|amzn|dsnp)[^\)\]]*[\)\]]",
            " ", RegexOptions.IgnoreCase);
        title = Regex.Replace(title,
            @"\s*(?:-|\||\.)\s*(?:2160p|1080p|720p|480p|web[- .]?dl|webrip|bluray|brrip|dvdrip|hdtv|x26[45]|h\.?26[45]|hevc|av1|aac|eac3|ddp|dts|amzn|dsnp)\b.*$",
            string.Empty, RegexOptions.IgnoreCase);
        title = Regex.Replace(title, @"^.*?\bS\d{1,2}\s*E\d{1,3}(?:\s*[-–]\s*|\s+)", string.Empty, RegexOptions.IgnoreCase);
        title = Regex.Replace(title, @"[._]+", " ");
        return Regex.Replace(title, @"\s{2,}", " ").Trim(' ', '-', '–', '|');
    }

    private static string? CleanDescription(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Contains(@"\") || value.Contains('/') ||
            Regex.IsMatch(value, @"\.(mkv|mp4|avi|m4v)\b|\b(?:2160p|1080p|720p|web[- .]?dl|webrip|bluray|dvdrip|x26[45]|hevc)\b",
                RegexOptions.IgnoreCase))
            return null;
        return value.Trim();
    }

    public void Dispose() => _http.Dispose();
}

public sealed record ProgramMetadata(
    string ShowName,
    string EpisodeTitle,
    string EpisodeCode,
    string? Description,
    DateTime Start,
    DateTime Stop)
{
    public bool UseItemTitle { get; init; }
    public string DisplayTitle => Y2Kable.Core.ProgramTitlePresentation.Headline(ShowName, EpisodeTitle, UseItemTitle);
    public string DisplayEpisodeTitle => Y2Kable.Core.ProgramTitlePresentation.Detail(EpisodeTitle, UseItemTitle);
    public bool CropTo43 { get; init; }
}
