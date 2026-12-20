using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramCandidateRow : INotifyPropertyChanged, IEditableObject
{
    private readonly ProgramCandidate _original;
    private string _season, _episode, _title;
    private bool _included, _anchorHighlighted;
    private ProgramItemKind _kind;
    private ProgramCandidate? _editBackup;
    private string? _fallbackTitle;
    private bool _detailsPasted;
    private bool _titleManual;
    private ProgramCandidate? _lookup;
    private bool _listTitleEdited, _listNumberingEdited;
    public ProgramCandidateRow(ProgramCandidate original)
    {
        _original = original;
        _numberSelection = Enum.IsDefined(original.NumberSelection) ? original.NumberSelection : EpisodeNumberSource.Undecided;
        _season = original.PriorSeasonText ?? original.Season?.ToString() ?? "";
        _episode = original.PriorEpisodeText ?? original.Episode?.ToString() ?? "";
        if (_numberSelection == EpisodeNumberSource.Undecided && original.NumberConflict is { } conflict)
        {
            if (conflict.SeasonDiffers) _season = "";
            if (conflict.EpisodeDiffers) _episode = "";
        }
        _title = original.Title; _kind = original.Kind; _included = original.IsIncluded;
        Summary = original.Summary ?? ""; SummaryManual = original.SummaryManual;
        OwnTags = original.Tags; RemovedTags = original.RemovedTags; InheritedTags = original.InheritedTags; Placement = original.Placement;
    }
    public string SeasonText { get => IsNumbered ? _season : ""; set => EditNumber(ref _season, value); }
    public IReadOnlyList<ProgramItemKind> ItemKinds => Enum.GetValues<ProgramItemKind>();
    public string EpisodeText { get => IsNumbered ? _episode : ""; set => EditNumber(ref _episode, value); }
    public string Title { get => _title; set { if(_title==value)return; _titleManual=true; Set(ref _title,value); } }
    public ProgramItemKind Kind { get => _kind; set => Set(ref _kind, value); }
    public bool IsIncluded { get => _included; set => Set(ref _included, value); }
    public bool IsAnchorHighlighted { get => _anchorHighlighted; set => Set(ref _anchorHighlighted, value); }
    public string ItemId => _original.ItemId;
    public string FullPath => _original.FullPath;
    public string RelativePath => _original.RelativePath;
    public string ImportStatus { get; private set; } = "";
    public void SetImportStatus(string value) { ImportStatus = value; Notify(); }
    public Y2Kable.Core.MediaLanguageTrack[] LanguageTracks { get; private set; } = [];
    private string? _languageError = "Inspecting tracks…";
    public string LanguageSummary => _languageError ?? Y2Kable.Core.LanguagePreferences.Select(LanguageTracks, Y2Kable.Core.LanguagePreferences.Resolve(InheritedTags, OwnTags)).Description;
    public void SetLanguageTracks(Y2Kable.Core.MediaLanguageTrack[] tracks) { LanguageTracks = tracks; _languageError = null; Notify(); }
    public void SetLanguageError(string message) { _languageError = message; Notify(); }
    public void SetLanguagePreference(Y2Kable.Core.LanguagePreference? value) { OwnTags = Y2Kable.Core.LanguagePreferences.Set(OwnTags, value); Notify(); }
    public string FileName => _original.FileName;
    public string SizeLabel => _original.SizeLabel;
    public bool HasNfo => _original.HasNfo;
    public int? Season => IsNumbered ? ParseNumber(SeasonText, 0, 999) : null;
    public int? Episode => IsNumbered ? ParseNumber(EpisodeText, 1, 9999) : null;
    public bool IsNumbered => Kind == ProgramItemKind.Episode;
    public string TypeReviewReason => Kind != ProgramItemKind.Episode ? "" : Season == 0
        ? "Season 0 usually contains specials, shorts, or movies. Valid numbers do not confirm the file type."
        : _original.RelativePath.Replace('\\', '/').Split('/').SkipLast(1).Any(part =>
            Regex.IsMatch(part, @"^(specials?|extras?|bonus(?: features)?|featurettes?|movies?)(?:\s*\([^)]*\))?$", RegexOptions.IgnoreCase))
            ? "This file is in a specials, extras, or movies folder, but its type is Episode." : "";
    public string Summary { get; private set; }
    public bool SummaryManual { get; private set; }
    public string DescriptionPreview => string.IsNullOrWhiteSpace(Summary) ? (SummaryManual ? "Cleared manually" : "No description yet") : Summary.Replace('\r', ' ').Replace('\n', ' ');
    public string[] OwnTags { get; private set; }
    public string[] RemovedTags { get; private set; }
    public string[] InheritedTags { get; private set; }
    public int EffectiveAiringWeight => Y2Kable.Core.AiringFrequency.Resolve(InheritedTags, OwnTags, Season);
    public IReadOnlyList<Y2Kable.Core.AiringChoice> AiringChoices => new[] { new Y2Kable.Core.AiringChoice(null,
        "Use default — " + Y2Kable.Core.AiringFrequency.Label(Y2Kable.Core.AiringFrequency.Resolve(InheritedTags, [], Season))) }.Concat(Y2Kable.Core.AiringFrequency.Choices).ToArray();
    public Y2Kable.Core.AiringChoice AiringChoice
    {
        get => AiringChoices.Single(c => c.Weight == Y2Kable.Core.AiringFrequency.Read(OwnTags));
        set { if (value is null || Y2Kable.Core.AiringFrequency.Read(OwnTags) == value.Weight) return; OwnTags = Y2Kable.Core.AiringFrequency.Set(OwnTags, value.Weight); Notify(); }
    }
    public string[] EffectiveTags => TagRules.Effective(InheritedTags, Kind == ProgramItemKind.Movie ? TagRules.ForStorage(OwnTags, true) : OwnTags, RemovedTags);
    public string SeasonalButtonLabel => EffectiveTags.Any(Y2Kable.Core.SeasonalCalendar.IsTag)
        && !EffectiveTags.Contains("seasonal:all", StringComparer.OrdinalIgnoreCase) ? "Edit Season" : "Add Season";
    public void SetSeasonalTags(IEnumerable<string> tags)
    {
        var seasonal = TagRules.Clean(tags.Where(Y2Kable.Core.SeasonalCalendar.IsTag));
        if (seasonal.Length == 0) seasonal = ["seasonal:all"];
        OwnTags = OwnTags.Where(t => !Y2Kable.Core.SeasonalCalendar.IsTag(t)).Concat(seasonal).ToArray();
        RemovedTags = RemovedTags.Where(t => !Y2Kable.Core.SeasonalCalendar.IsTag(t)).ToArray();
        Notify();
    }
    public string TagPreview => TagRules.Preview(EffectiveTags, Kind == ProgramItemKind.Movie)
        + (Y2Kable.Core.PlaybackCrop.Resolve(InheritedTags, OwnTags, Season) ? " · 4:3 crop" : "");
    public PlacementRule? Placement { get; private set; }
    public string PlacementLabel
    {
        get
        {
            if (Placement is not { } place) return "Not placed";
            // Keep the episode visible even when a long series name would fill the cell.
            var episode = Regex.Match(place.AnchorLabel, @"\bS\d{1,3}E\d{1,4}(?:[-–](?:E)?\d{1,4})?\b", RegexOptions.IgnoreCase);
            return $"{place.Relation} {(episode.Success ? episode.Value : place.AnchorLabel)}";
        }
    }
    public string PlacementDetails => Placement is not { } place ? "No Before / After placement is set."
        : $"{place.Relation} {place.AnchorLabel}" + (string.IsNullOrWhiteSpace(place.AnchorLibraryPath) ? "" : $"\n{place.AnchorLibraryPath}");
    public bool IsReady => string.IsNullOrEmpty(ReviewMessage);
    public bool TitleEdited => _titleManual || _detailsPasted || _listTitleEdited || _original.TitleEdited;
    public bool NumberingEdited => _numberSelection != EpisodeNumberSource.Undecided || _detailsPasted || _listNumberingEdited || _original.NumberingEdited || Season != _original.Season || Episode != _original.Episode;
    public bool SummaryEdited => Summary != (_original.Summary ?? "") || SummaryManual != _original.SummaryManual;
    public bool TagsEdited => !OwnTags.SequenceEqual(_original.Tags) || !RemovedTags.SequenceEqual(_original.RemovedTags) || !InheritedTags.SequenceEqual(_original.InheritedTags);
    public bool HasEdits => TitleEdited || (_lookup ?? _original).TitleNeedsSave || NumberingEdited || SummaryEdited || TagsEdited || _original.KindEdited || Kind != _original.Kind || Placement != _original.Placement;
    public string ReviewMessage => NeedsNumberReview ? "Choose Use Filename or Use NFO, or enter the missing numbers manually."
        : _original.MultipleMetadataEpisodes && Kind == ProgramItemKind.Episode ? _original.MetadataWarning : string.IsNullOrWhiteSpace(Title) ? "Enter a title."
        : IsNumbered && !string.IsNullOrWhiteSpace(SeasonText) && !Season.HasValue ? "Season must be a number from 0 to 999, or blank."
        : IsNumbered && !string.IsNullOrWhiteSpace(EpisodeText) && !Episode.HasValue ? "Episode must be a number from 1 to 9999, or blank."
        : TagRules.Validate(EffectiveTags) ?? "";
    public string WarningMessage => _original.MetadataWarning.Length > 0 ? _original.MetadataWarning : IsReady && IsNumbered && (!Season.HasValue || !Episode.HasValue)
        ? "Unnumbered content is allowed. It stays with this series; automatic episode matching may be unavailable." : "";
    public string MetadataLabel => _original.MetadataSource=="Internet Archive" && IsReady && IsIncluded ? "INTERNET ARCHIVE" : !IsIncluded ? "OUT OF ROTATION" : !IsReady ? "CHECK DETAILS" : _original.MetadataWarning.Length > 0 ? "REVIEW METADATA" : TypeReviewReason.Length > 0 ? "REVIEW TYPE" : _original.HasOwnedNfo ? "Y2KABLE NFO" : "CREATE Y2KABLE NFO";
    public string MetadataHelp => _original.MetadataSource=="Internet Archive" ? "Your titles, descriptions, numbering and tags are saved in Y2Kable. Archive files stay at their source." : !IsIncluded ? "Kept in the episode table. Check this row to put it back in TV rotation."
        : !IsReady ? ReviewMessage : TypeReviewReason.Length > 0 ? TypeReviewReason : WarningMessage.Length > 0 ? WarningMessage : HasNfo && HasEdits ? "Changes are saved to a separate Y2Kable NFO. Original NFOs stay untouched."
        : HasNfo ? "Useful existing metadata is copied into Y2Kable’s own NFO. Original files stay untouched." : "A Y2Kable NFO is created automatically on import.";
    public void SetDescription(string value, bool manual = true) { Summary = value; SummaryManual = manual; Notify(); }
    public void SetTags(IEnumerable<string> effective)
    {
        var clean = TagRules.Clean(effective.Where(t => !Y2Kable.Core.SeasonalCalendar.IsTag(t)));
        var ownSeasons = OwnTags.Where(Y2Kable.Core.SeasonalCalendar.IsTag).ToArray();
        var removedSeasons = RemovedTags.Where(Y2Kable.Core.SeasonalCalendar.IsTag).ToArray();
        var airing = OwnTags.Where(Y2Kable.Core.AiringFrequency.IsTag).ToArray();
        OwnTags = clean.Except(InheritedTags, StringComparer.OrdinalIgnoreCase).Where(t => !Y2Kable.Core.AiringFrequency.IsTag(t)).Concat(airing).Concat(ownSeasons).ToArray();
        RemovedTags = InheritedTags.Except(clean, StringComparer.OrdinalIgnoreCase)
            .Where(t => !Y2Kable.Core.AiringFrequency.IsTag(t) && !Y2Kable.Core.SeasonalCalendar.IsTag(t)).Concat(removedSeasons).ToArray(); Notify();
    }
    public void SetInheritedTags(string[] tags) { InheritedTags = tags; Notify(); }
    public void SetCropOverride(bool? value)
    {
        OwnTags = Y2Kable.Core.PlaybackCrop.Set(OwnTags.Where(t => !Y2Kable.Core.PlaybackCrop.IsTag(t)), value);
        RemovedTags = RemovedTags.Where(t => !Y2Kable.Core.PlaybackCrop.IsTag(t)).ToArray();
        Notify();
    }
    public void SetPlacement(PlacementRule? value) { Placement = value; Notify(); }
    public void ApplyEpisodeDetails(EpisodeDetailsEntry entry,string showTitle)
    {
        if(!entry.KeepSeason) _season=entry.Season.ToString();
        if(!entry.KeepEpisode) _episode=entry.Episode.ToString();
        if(!entry.KeepTitle) _title=string.IsNullOrWhiteSpace(entry.Title)?showTitle:entry.Title;
        if(!entry.KeepDescription && !string.IsNullOrWhiteSpace(entry.Description))
        { Summary=entry.Description.Trim(); SummaryManual=true; }
        _listTitleEdited |= !entry.KeepTitle;
        if ((!entry.KeepSeason || !entry.KeepEpisode) && HasNumberConflict) _numberSelection = EpisodeNumberSource.Manual;
        _listNumberingEdited |= !entry.KeepSeason || !entry.KeepEpisode;
        Notify();
    }

    public void ApplyEpisodeDetails(int season,int episode,string title,string? description=null)
    {
        if (HasNumberConflict) _numberSelection = EpisodeNumberSource.Manual;
        _season=season.ToString();_episode=episode.ToString();_title=title;_detailsPasted=true;
        if(!string.IsNullOrWhiteSpace(description)){Summary=description.Trim();SummaryManual=true;}
        Notify();
    }
    public void UpdateShowTitleFallback(string title)
    {
        if((_lookup??_original).TitleSource!="show" || TitleEdited || _title==title)return;
        _title=title;_fallbackTitle=title;Notify();
    }
    public void ApplyOnlineMetadata(ProgramCandidate result)
    {
        if(!TitleEdited)_title=result.Title;
        if(!SummaryManual){Summary=result.Summary??"";}
        if(!NumberingEdited){_season=result.Season?.ToString()??"";_episode=result.Episode?.ToString()??"";}
        _lookup=result;Notify();
    }
    public ProgramCandidate ToCandidate() => (_lookup ?? _original) with
    {
        NumberConflict = _original.NumberConflict, NumberSelection = _numberSelection,
        PriorSeasonText = IsNumbered ? null : _season, PriorEpisodeText = IsNumbered ? null : _episode,
        ExternalMetadataId = CurrentExternalId(),
        Season = Season, Episode = Episode, Title = Title.Trim(), IsRecognized = IsReady, Kind = Kind,
        IsIncluded = IsIncluded, TitleEdited = TitleEdited, NumberingEdited = NumberingEdited, KindEdited = _original.KindEdited || Kind != _original.Kind,
        Summary = Summary, SummaryManual = SummaryManual, SummaryEdited = SummaryEdited,
        Tags = OwnTags, RemovedTags = RemovedTags, InheritedTags = InheritedTags, TagsEdited = TagsEdited,
        Placement = Placement, PlacementEdited = Placement != _original.Placement
    };
    public ProgramCandidateRow Rebase(ProgramCandidate fresh)
    {
        var row = new ProgramCandidateRow(fresh) { IsIncluded = IsIncluded };
        if (_original.KindEdited || Kind != _original.Kind) row.Kind = Kind;
        var sameSources = _original.NumberConflict == fresh.NumberConflict;
        if (sameSources && _lookup is not null) row.ApplyOnlineMetadata(_lookup);
        if (TitleEdited) { row._title=Title;row._titleManual=true; }
        row._detailsPasted=_detailsPasted;
        row._listTitleEdited=_listTitleEdited; row._listNumberingEdited=_listNumberingEdited;
        if (sameSources && (NumberingEdited || !IsReady || !IsNumbered))
        {
            row._season = _season; row._episode = _episode; row._numberSelection = _numberSelection;
        }
        if (SummaryEdited || SummaryManual) row.SetDescription(Summary, SummaryManual);
        if (_original.TagsEdited || TagsEdited) { row.OwnTags = OwnTags; row.RemovedTags = RemovedTags; row.InheritedTags = InheritedTags; }
        if (_original.PlacementEdited || Placement != _original.Placement) row.Placement = Placement;
        return row;
    }
    public void BeginEdit() => _editBackup ??= ToCandidate();
    public void EndEdit() => _editBackup = null;
    public void CancelEdit()
    {
        if (_editBackup is not { } saved) return;
        _editBackup = null; _kind = saved.Kind; _numberSelection = saved.NumberSelection;
        _season = saved.PriorSeasonText ?? saved.Season?.ToString() ?? "";
        _episode = saved.PriorEpisodeText ?? saved.Episode?.ToString() ?? "";
        _title = saved.Title; _titleManual=saved.TitleEdited; _lookup=saved; _included = saved.IsIncluded; Summary = saved.Summary ?? ""; SummaryManual = saved.SummaryManual;
        OwnTags = saved.Tags; RemovedTags = saved.RemovedTags; InheritedTags = saved.InheritedTags; Placement = saved.Placement; Notify();
    }
    private static int? ParseNumber(string value, int min, int max) => int.TryParse(value, out var result) && result >= min && result <= max ? result : null;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value; Notify();
    }
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
