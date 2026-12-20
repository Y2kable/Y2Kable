using System.Net.Http;
using System.Text.Json;

namespace Y2Kable;

public sealed class GuideDataService(string tunarrBaseUrl, TimeSpan playbackDelay, Y2Kable.Core.Y2KableRuntimeConfig runtime, string settingsRoot) : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Expires, long FileStamp, JsonElement Channel, JsonElement Programming)> _lineups = new();
    private readonly SemaphoreSlim _lineupReads = new(2);
    public void InvalidateScheduleCache() => _lineups.Clear();

    private async Task<JsonElement[]> FutureListings(string id, DateTimeOffset from, DateTimeOffset to, Y2Kable.Core.ChannelBranding? branding, Lazy<HashSet<string>> commercialIds)
    {
        var runtimeConfig = runtime;
        var lineupFile = System.IO.Path.Combine(runtimeConfig.TunarrRoot, "channel-lineups", id + ".json");
        var fileStamp = System.IO.File.Exists(lineupFile) ? System.IO.File.GetLastWriteTimeUtc(lineupFile).Ticks : 0;
        bool Stale((DateTime Expires, long FileStamp, JsonElement Channel, JsonElement Programming) item) => item.Expires < DateTime.UtcNow || item.FileStamp != fileStamp;
        if (!_lineups.TryGetValue(id, out var saved) || Stale(saved))
        {
            await _lineupReads.WaitAsync().ConfigureAwait(false);
            try
            {
                // Another request may have filled this channel while we waited.
                if (!_lineups.TryGetValue(id, out saved) || Stale(saved))
                {
                using var channel = JsonDocument.Parse(await _http.GetStringAsync($"{tunarrBaseUrl}/api/channels/{id}").ConfigureAwait(false));
                using var programming = JsonDocument.Parse(await _http.GetStringAsync($"{tunarrBaseUrl}/api/channels/{id}/programming").ConfigureAwait(false));
                saved = (DateTime.UtcNow.AddSeconds(fileStamp == 0 ? 30 : 300), fileStamp, channel.RootElement.Clone(), programming.RootElement.Clone());
                _lineups[id] = saved;
                }
            }
            finally { _lineupReads.Release(); }
        }
        var hidden=new HashSet<string>(commercialIds.Value);
        foreach(var bumper in branding?.Scheduled.Select(n=>n.OpeningBumper).OfType<Y2Kable.Core.NetworkBumper>() ?? []) hidden.Add(bumper.TunarrId);
        var clock=Y2Kable.Core.ClockScheduleStore.Load(runtimeConfig.ProgramCatalogRoot,id);
        var lineup=System.Text.Json.Nodes.JsonNode.Parse(saved.Programming.GetProperty("lineup").GetRawText())!.AsArray();
        var spans=clock?.LineupHash==Y2Kable.Core.ClockScheduleStore.Hash(lineup)?clock.Networks:null;
        return Y2Kable.Core.GuideScheduleProjection.Project(saved.Channel,saved.Programming,from,to,hidden,spans);
    }

    public async Task<IReadOnlyList<GuideChannel>> GetGuideAsync(
        IEnumerable<(string Number, string Name, string Id)> channels,
        DateTimeOffset windowStart,
        DateTimeOffset windowStop)
    {
        var rows = channels.ToArray();
        // Snapshot mutable inputs once per request. Guide projection and disk reads can run off the UI thread.
        return await Task.Run(async () =>
        {
            var metadata = new Lazy<GuideMetadataCatalog>(() => GuideMetadataCatalog.Load(runtime.ProgramCatalogRoot, runtime.MediaRoot));
            var availability = new Lazy<Y2Kable.Library.MediaAvailability>(() => GuideMetadataCatalog.LoadAvailability(runtime.ProgramCatalogRoot, runtime.MediaRoot));
            var commercialIds = new Lazy<HashSet<string>>(() => new Y2Kable.Core.CommercialLibraryStore(System.IO.Path.Combine(settingsRoot,"Commercials")).Load().Items.Select(i=>i.TunarrId).OfType<string>().ToHashSet());
            return await Task.WhenAll(rows.Select(channel => GetChannelAsync(channel, windowStart, windowStop, metadata, availability, commercialIds)));
        });
    }

    private async Task<GuideChannel> GetChannelAsync(
        (string Number, string Name, string Id) channel,
        DateTimeOffset windowStart,
        DateTimeOffset windowStop, Lazy<GuideMetadataCatalog> localMetadata, Lazy<Y2Kable.Library.MediaAvailability> localAvailability,
        Lazy<HashSet<string>> commercialIds)
    {
        var savedBranding=new Y2Kable.Core.ChannelBrandingStore(System.IO.Path.Combine(settingsRoot,"Channel Branding")).Load(channel.Id);
        if(savedBranding?.Archive is {} archive){var timeline=archive.Timeline(channel.Id,windowStart.ToUnixTimeMilliseconds(),windowStop.ToUnixTimeMilliseconds());var categories=archive.Videos.ToDictionary(v=>v.Id,v=>v.Category);
            if(archive.AtlasRarity!=null)foreach(var entry in archive.Programs)
                if(entry.Value?["atlasCategory"]?.ToString() is {} category)categories[entry.Key]=category;
            return new GuideChannel(channel.Number,channel.Name,channel.Id,timeline.Programs.Select(p=>new GuideProgram(p.Title,p.ShowName,p.Description,DateTimeOffset.FromUnixTimeMilliseconds(p.Start),DateTimeOffset.FromUnixTimeMilliseconds(p.Stop),categories.GetValueOrDefault(p.Id) switch{"Movie"=>GuideCategory.Movie,"Sports"=>GuideCategory.Sports,"Kids"=>GuideCategory.Kids,_=>GuideCategory.Television}){UseItemTitle=p.UseItemTitle,EpisodeCode=p.EpisodeCode,AirtimeStart=p.AirtimeStart is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null}).ToArray());}
        if(savedBranding?.Iptv is {} iptv){var entries=await Y2Kable.Core.InternetGuide.Get(iptv,windowStart,windowStop);return new GuideChannel(channel.Number,channel.Name,channel.Id,entries.Select(p=>new GuideProgram(p.Title,p.Title,p.Description,p.Start,p.Stop,GuideCategory.Television){DisplayStart=p.DisplayStart,DisplayStop=p.DisplayStop}).ToArray());}
        if(savedBranding?.Weather is {} weather)return new GuideChannel(channel.Number,channel.Name,channel.Id,new[]{new GuideProgram(channel.Name,channel.Name,"Local forecast for "+weather.Location,windowStart,windowStop,GuideCategory.Television)});
        var music=savedBranding?.Music;
        if(music is not null)return new GuideChannel(channel.Number,channel.Name,channel.Id,music.CyclesBetween(windowStart.ToUnixTimeMilliseconds(),windowStop.ToUnixTimeMilliseconds()).Select(slot=>new GuideProgram(channel.Name,channel.Name,music.Description,DateTimeOffset.FromUnixTimeMilliseconds(slot.Start),DateTimeOffset.FromUnixTimeMilliseconds(slot.End),GuideCategory.Television)).ToArray());
        var programs = new List<GuideProgram>();
        var listings=await FutureListings(channel.Id,windowStart,windowStop,savedBranding,commercialIds).ConfigureAwait(false);
        var metadata=localMetadata.Value;
        var availability=localAvailability.Value;

        foreach (var item in listings)
        {
            if (!item.TryGetProperty("program", out var program) ||
                !item.TryGetProperty("start", out var startNode) ||
                !item.TryGetProperty("stop", out var stopNode)) continue;

            var title = Text(program, "title") ?? "";
            var showName = program.TryGetProperty("show", out var show)
                ? Text(show, "title") ?? title
                : title;
            if (string.Equals(showName, "Family Guy (1999)", StringComparison.OrdinalIgnoreCase))
                showName = "Family Guy";
            (showName, title) = metadata.ResolveTitles(program, showName, title);
            var summary = metadata.ResolveSummary(program, showName, Text(program, "summary"));
            if (string.Equals(summary, title, StringComparison.OrdinalIgnoreCase)) summary = null;
            var start = DateTimeOffset.FromUnixTimeMilliseconds((long)startNode.GetDouble());
            var stop = DateTimeOffset.FromUnixTimeMilliseconds((long)stopNode.GetDouble());
            var displayStart = item.TryGetProperty("displayStart", out var ds) ? DateTimeOffset.FromUnixTimeMilliseconds((long)ds.GetDouble()) : start;
            var displayStop = item.TryGetProperty("displayStop", out var de) ? DateTimeOffset.FromUnixTimeMilliseconds((long)de.GetDouble()) : stop;
            var category = metadata.Resolve(program, showName) ?? Classify(channel.Name, showName, program);
            if (item.TryGetProperty("placeholder", out _))
            {
                programs.Add(new GuideProgram("", title, summary, start, stop, GuideCategory.Television) { IsAvailable = false, DisplayStart = displayStart, DisplayStop = displayStop });
                continue;
            }
            if (!availability.ProgramAvailable(program))
            {
                programs.Add(new GuideProgram("", "Unavailable", "This file is not available. Its setup is kept for later; it is not watchable.", start, stop, GuideCategory.Television) { IsAvailable = false, DisplayStart = displayStart, DisplayStop = displayStop });
                continue;
            }
            programs.Add(new GuideProgram(title, showName, summary, start, stop, category) { AirtimeStart = item.TryGetProperty("airtimeStart",out var at) && at.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeMilliseconds(at.GetInt64()) : null, UseItemTitle = metadata.UsesItemTitle(program, showName), EpisodeCode = ReadEpisodeCode(program), DisplayStart = displayStart, DisplayStop = displayStop });
        }

        if (programs.Count == 0 && listings.Length > 0) programs.Add(new("", "No available programs", "This channel has no available content. Review saved missing content in Maintenance → Clean Up Library.", windowStart, windowStop, GuideCategory.Television) { IsAvailable = false });
        return new GuideChannel(channel.Number, channel.Name, channel.Id, programs);
    }

    public static string ReadEpisodeCode(JsonElement program)
    {
        if (Text(program, "type") == "movie") return string.Empty;
        return program.TryGetProperty("season", out var season) && season.ValueKind == JsonValueKind.Object &&
            season.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var s) && s >= 0 &&
            program.TryGetProperty("episodeNumber", out var episode) && episode.ValueKind == JsonValueKind.Number &&
            episode.TryGetInt32(out var e) && e > 0 ? $"S{s:00} E{e:00}" : string.Empty;
    }

    private static GuideCategory Classify(string channelName, string showName, JsonElement program)
    {
        if (program.TryGetProperty("type", out var type) && type.GetString() == "movie")
            return GuideCategory.Movie;
        var text = $"{channelName} {showName}".ToLowerInvariant();
        if (text.Contains("espn") || text.Contains("sports")) return GuideCategory.Sports;
        if (text.Contains("saturday morning") || text.Contains("spongebob") || text.Contains("ed, edd"))
            return GuideCategory.Kids;
        return GuideCategory.Television;
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public TimeSpan CurrentPlaybackDelay { get; set; } = playbackDelay;
    public DateTimeOffset PlaybackNow => DateTimeOffset.Now - CurrentPlaybackDelay;

    public void Dispose() => _http.Dispose();
}

public sealed record GuideChannel(
    string Number,
    string Name,
    string Id,
    IReadOnlyList<GuideProgram> Programs);

public sealed record GuideProgram(
    string Title,
    string ShowName,
    string? Description,
    DateTimeOffset Start,
    DateTimeOffset Stop,
    GuideCategory Category)
{
    public string SourceLabel {get;init;}="";
    public bool UseItemTitle { get; init; }
    public string DisplayTitle => Y2Kable.Core.ProgramTitlePresentation.Headline(ShowName, Title, UseItemTitle);
    public string DisplayEpisodeTitle => Y2Kable.Core.ProgramTitlePresentation.Detail(Title, UseItemTitle);
    public bool IsAvailable { get; init; } = true;
    public string EpisodeCode { get; init; } = string.Empty;
    // Optional for older servers. Presentation only: Start/Stop remain authoritative.
    public DateTimeOffset? AirtimeStart { get; init; }
    public DateTimeOffset? DisplayStart { get; init; }
    public DateTimeOffset? DisplayStop { get; init; }
}

public enum GuideCategory
{
    Television,
    Sports,
    Kids,
    Movie
}
