namespace Y2Kable.AdminTools;

public sealed partial class ProgramCandidateRow
{
    private EpisodeNumberSource _numberSelection;
    private static readonly string[] Sources = ["Choose…", "Use Filename", "Use NFO", "Enter Manually"];
    public IReadOnlyList<string> NumberSources => Sources;
    public bool HasNumberConflict => IsNumbered && _original.NumberConflict != null;
    public bool NeedsNumberReview => IsNumbered && _original.NumberConflict?.Unresolved(_numberSelection, Season, Episode) == true;
    internal bool AwaitingNumberChoice => HasNumberConflict && _numberSelection == EpisodeNumberSource.Undecided;

    private static string Pair(int? season, int? episode) =>
        (season.HasValue ? $"S{season:00}" : "") + (episode.HasValue ? $"E{episode:00}" : "");

    public string FileNumbers => _original.NumberConflict is { } pair ? "File  " + Pair(pair.FileSeason, pair.FileEpisode) : "";
    public string NfoNumbers => _original.NumberConflict is { } pair ? "NFO  " + Pair(pair.NfoSeason, pair.NfoEpisode) : "";

    public string NumberSource
    {
        get => Sources[(int)_numberSelection];
        set
        {
            var index = Array.IndexOf(Sources, value);
            if (index < 0 || (int)_numberSelection == index || !IsNumbered || _original.NumberConflict is not { } pair) return;
            _numberSelection = (EpisodeNumberSource)index;
            // The choice controls only disputed fields. Keep other fields and manual corrections.
            if (pair.SeasonDiffers) _season = FromSource(pair.FileSeason, pair.NfoSeason);
            if (pair.EpisodeDiffers) _episode = FromSource(pair.FileEpisode, pair.NfoEpisode);
            Notify();
        }
    }

    private string FromSource(int? filename, int? nfo) => _numberSelection switch
    {
        EpisodeNumberSource.Filename => filename.ToString()!,
        EpisodeNumberSource.Nfo => nfo.ToString()!,
        _ => ""
    };

    private void EditNumber(ref string field, string value)
    {
        if (!IsNumbered || field == value) return;
        if (HasNumberConflict) _numberSelection = EpisodeNumberSource.Manual;
        field = value;
        Notify();
    }

    private string? CurrentExternalId()
    {
        var source = _lookup ?? _original;
        if (source.Kind == Kind && !IsNumbered) return source.ExternalMetadataId;
        return IsNumbered && !NeedsNumberReview && source.Season == Season && source.Episode == Episode
            ? source.ExternalMetadataId : null;
    }
}
