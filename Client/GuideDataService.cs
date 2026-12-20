using System.Net.Http.Json;
namespace Y2Kable;
public sealed class GuideDataService(TimeSpan playbackDelay) : IDisposable {
 public TimeSpan CurrentPlaybackDelay {get;set;}=playbackDelay;
 public DateTimeOffset PlaybackNow=>DateTimeOffset.Now-CurrentPlaybackDelay;
 public void InvalidateScheduleCache(){}
 public async Task<IReadOnlyList<GuideChannel>> GetGuideAsync(IEnumerable<(string Number,string Name,string Id)> channels,DateTimeOffset windowStart,DateTimeOffset windowStop)
 => await Task.WhenAll(channels.Select(async c=>await ClientRuntime.GetAsync<GuideChannel>($"guide/{c.Id}?from={windowStart.ToUnixTimeMilliseconds()}&to={windowStop.ToUnixTimeMilliseconds()}") ));
 public void Dispose(){}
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
