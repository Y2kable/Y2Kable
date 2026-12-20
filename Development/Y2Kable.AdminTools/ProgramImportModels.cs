namespace Y2Kable.AdminTools;

public sealed record ExistingProgramSetup(string LibraryFolder, string Title, bool Registered, int SavedFiles, int AvailableFiles)
{
    public string Message => Registered
        ? $"{Title} is already set up. {AvailableFiles} of {SavedFiles} saved files are available. You do not need to add the program again. Restore its saved setup to reconnect returned files, or open the existing program to change its settings."
        : $"Prepared metadata was found for {Title}, but it has not been added yet. Review the files and choose Add Program to finish.";
}

public enum EpisodeNumberSource { Undecided, Filename, Nfo, Manual }

// Kept in the import preview and its draft, never written to third-party sidecars.
public sealed record EpisodeNumberConflict(int? FileSeason, int? FileEpisode, int? NfoSeason, int? NfoEpisode)
{
    public bool SeasonDiffers => FileSeason.HasValue && NfoSeason.HasValue && FileSeason != NfoSeason;
    public bool EpisodeDiffers => FileEpisode.HasValue && NfoEpisode.HasValue && FileEpisode != NfoEpisode;
    public bool Unresolved(EpisodeNumberSource source, int? season, int? episode) =>
        source == EpisodeNumberSource.Undecided || (SeasonDiffers && !season.HasValue) || (EpisodeDiffers && !episode.HasValue);
}

public sealed record ProgramCandidate(
    string FullPath,
    string RelativePath,
    string FileName,
    long SizeBytes,
    int? Season,
    int? Episode,
    string Title,
    bool HasNfo,
    bool IsRecognized,
    string? Summary = null,
    string? MetadataSource = null,
    string? ExternalMetadataId = null)
{
    public bool HasOwnedNfo { get; init; }
    public string MetadataWarning { get; init; } = "";
    public EpisodeNumberConflict? NumberConflict { get; init; }
    public EpisodeNumberSource NumberSelection { get; init; }
    // Preview-only backup. Non-episodes still register with null season and episode.
    public string? PriorSeasonText { get; init; }
    public string? PriorEpisodeText { get; init; }
    public bool NeedsNumberReview => Kind == ProgramItemKind.Episode && NumberConflict?.Unresolved(NumberSelection, Season, Episode) == true;
    public bool MultipleMetadataEpisodes { get; init; }
    public string? ExtraMetadata { get; init; }
    public bool IsIncluded { get; init; } = true;
    public bool TitleEdited { get; init; }
    public string TitleSource { get; init; } = "";
    public bool TitleNeedsSave { get; init; }
    public bool NumberingEdited { get; init; }
    public string ItemId { get; init; } = "";
    public ProgramItemKind Kind { get; init; } = ProgramItemKind.Episode;
    public bool KindEdited { get; init; }
    public bool SummaryEdited { get; init; }
    public bool SummaryManual { get; init; }
    public string[] Tags { get; init; } = [];
    public string[] RemovedTags { get; init; } = [];
    public string[] InheritedTags { get; init; } = [];
    public bool TagsEdited { get; init; }
    public PlacementRule? Placement { get; init; }
    public bool PlacementEdited { get; init; }
    public string[] EffectiveTags => TagRules.Effective(InheritedTags, Kind == ProgramItemKind.Movie ? TagRules.ForStorage(Tags, true) : Tags, RemovedTags);

    public string EpisodeLabel => Kind != ProgramItemKind.Episode ? Kind.ToString() : IsRecognized
        ? $"S{Season ?? 0:00}E{Episode ?? 0:000}"
        : "REVIEW";

    public string SizeLabel => SizeBytes switch
    {
        >= 1_073_741_824 => $"{SizeBytes / 1_073_741_824d:0.0} GB",
        >= 1_048_576 => $"{SizeBytes / 1_048_576d:0} MB",
        _ => $"{SizeBytes / 1024d:0} KB"
    };

    public string MetadataLabel => !IsIncluded ? "EXCLUDED" : !IsRecognized ? "CHECK DETAILS" : HasNfo ? "NFO EXISTS" : "NFO MISSING";
}

public sealed record EpisodeLookupResult(int Matched, int Unmatched, int Failed, string? Error=null);

public sealed record ProgramAnalysis(
    string SelectionPath,
    string ContentRoot,
    bool IsSingleFile,
    string SuggestedTitle,
    int? SuggestedYear,
    IReadOnlyList<ProgramCandidate> Files)
{
    public bool MultipleShowNames { get; init; }
    public EpisodeLookupResult? LookupResult { get; init; }
    public int RecognizedCount => Files.Count(file => file.IsRecognized);
    public string[] ShowTags { get; init; } = [];
    public int ReviewCount => Files.Count - RecognizedCount;
    public int ExistingNfoCount => Files.Count(file => file.HasNfo);
    public int SeasonCount => Files.Where(file => file.Season.HasValue).Select(file => file.Season).Distinct().Count();
    public long TotalBytes => Files.Sum(file => file.SizeBytes);
}

public sealed record ChannelChoice(string? Id, int? Number, string Name)
{
    public bool IsLibraryOnly => string.IsNullOrWhiteSpace(Id);
    public override string ToString() => IsLibraryOnly ? "Select a channel…" : $"{Number} · {Name}";
}

public sealed record ScheduleChoice(string Id, string Name, string Description)
{
    public override string ToString() => Name;
}

public sealed record FrequencyChoice(int Value, string Name)
{
    public override string ToString() => $"{Value}% ({Name})";
    public static IReadOnlyList<FrequencyChoice> All { get; } =
        [new(100, "Very frequent"), new(75, "Frequent"), new(50, "Normal"), new(25, "Rare"), new(10, "Seldom")];
}

public sealed record ChannelAssignment(string ChannelId, int? Number, string Name, int Frequency = 50)
{
    public Y2Kable.Core.ProgramBumper[] PreShowBumpers { get; init; } = [];
    // Zero is unrestricted; flags are defined by Core.DaypartPolicy.
    public int TimeOfDay { get; init; }
    public DaypartFrequencies? TimeBlockFrequencies { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DaypartFrequencies EffectiveTimeBlockFrequencies => TimeBlockFrequencies ?? DaypartFrequencies.FromLegacy(TimeOfDay);
    public int FrequencyAt(int flag) => EffectiveTimeBlockFrequencies.At(flag) ?? Frequency;
    public ChannelChoice Choice => new(ChannelId, Number, Name);
    public static IReadOnlyList<ChannelAssignment> FromLegacy(string? id, int? number, string name) =>
        string.IsNullOrWhiteSpace(id) ? [] : [new(id, number, name)];
}

public sealed record ProgramImportRequest(
    string SourceFolder,
    string ShowTitle,
    int? Year,
    string MediaKind,
    ChannelChoice Channel,
    ScheduleChoice Schedule,
    bool IncludeOnDemand,
    bool FetchMetadata,
    IReadOnlyList<ProgramCandidate>? ReviewedFiles = null,
    string[]? ShowTags = null,
    bool ShowTagsEdited = false)
{
    public string[] DeletedRelativePaths {get;init;}=[];
    // Null supports older callers; an explicit empty list means library only/remove assignments.
    public IReadOnlyList<ChannelAssignment>? Channels { get; init; }
    public IReadOnlyList<ChannelAssignment> EffectiveChannels => Channels ?? ChannelAssignment.FromLegacy(Channel.Id, Channel.Number, Channel.Name);
    public bool AddToChannel => EffectiveChannels.Count > 0;
    public ProgramEditContext? EditContext { get; init; }
    public DateTimeOffset? ExpectedProgramRevision { get; init; }
    // Basic import applies only to the current registration attempt.
    public bool BasicImport { get; init; }
}

public sealed record ProgramEditContext(string SelectionPath, string LibraryFolder, string ProgramId, string Title,
    string MediaKind, int? Year, int? ChannelNumber, string? ChannelId, string ScheduleMode, bool IncludeOnDemand, bool Enabled,
    IReadOnlyList<string> OriginalPaths, DateTimeOffset? Revision = null)
{
    public bool HybridLibrarySelection {get;init;}
    public string? ArchiveRevision {get;init;}
    public bool IsArchive => ProgramId.StartsWith("archive://",StringComparison.Ordinal);
    public bool RecoveredFromTunarr { get; init; }
    public IReadOnlyList<ChannelAssignment>? Channels { get; init; }
    public IReadOnlyList<ChannelAssignment> EffectiveChannels => Channels ?? ChannelAssignment.FromLegacy(ChannelId, ChannelNumber, "");
}

public enum ProgramItemKind { Episode, Movie, Special }
public sealed record PlacementRule(string AnchorId, string Relation, string AnchorLabel, string? AnchorLibraryPath = null);
public sealed record PlacementAnchor(string Id, string ShowTitle, string Title, int? Season, int? Episode, string FullPath, string? LibraryRelativePath)
{
    public string EpisodeLabel => Season.HasValue && Episode.HasValue ? $"S{Season:00}E{Episode:00}" : "Unnumbered";
    public string Label => $"{ShowTitle} · {EpisodeLabel} · {Title}";
}

public sealed record ProgramImportResult(
    bool Success,
    string Message,
    string LibraryFolder,
    int FilesRegistered,
    int TunarrFilesFound,
    bool AddedToChannel)
{
    public string[] UnacceptedRelativePaths { get; init; } = [];
}
