namespace Y2Kable.AdminTools;

public sealed record ChannelHealthRow(
    string Number,
    string Name,
    int ScheduledPrograms,
    int ActiveSessions,
    string Status,
    string StatusColor)
{
    public string SourceLabel {get;init;}="";
    public string Id { get; init; } = "";
    public bool Hidden { get; init; }
    public bool HideDuringKidMode { get; init; }
    public string TranscodeProfileId { get; init; } = "";
    public ChannelResolution? Resolution { get; init; }
    public bool CanSetResolution => Resolution is not null;
    public IReadOnlyList<ChannelResolution> ResolutionChoices => Resolution is not null && !ChannelResolution.All.Contains(Resolution)
        ? ChannelResolution.All.Append(Resolution).ToArray() : ChannelResolution.All;
}

public sealed record ShowHealthRow(
    string Name,
    int Available,
    int Missing,
    string Status,
    string StatusColor);

public sealed record AdminSnapshot(
    bool TunarrOnline,
    string TunarrVersion,
    int ChannelCount,
    int AvailablePrograms,
    int MissingPrograms,
    IReadOnlyList<ChannelHealthRow> Channels,
    IReadOnlyList<ShowHealthRow> Shows,
    DateTimeOffset CheckedAt);
