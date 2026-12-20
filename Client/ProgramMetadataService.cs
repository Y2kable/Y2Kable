namespace Y2Kable;
public sealed class ProgramMetadataService(TimeSpan playbackDelay):IDisposable {
 public Task<ProgramMetadata> GetCurrentAsync(string channelId,CancellationToken cancellationToken=default,TimeSpan? delayOverride=null)
 => ClientRuntime.GetAsync<ProgramMetadata>($"current/{channelId}?delay={(delayOverride??playbackDelay).TotalSeconds}",cancellationToken);
 public void Dispose(){}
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
