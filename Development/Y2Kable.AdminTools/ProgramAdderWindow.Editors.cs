using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private string[] _showTags = [];
    private bool _showTagsEdited;
    private ProgramCandidateRow? _placementTarget;
    private PlacementAnchor? _placementAnchor;
    private IReadOnlyList<PlacementAnchor> _libraryAnchors = [];
    private IEnumerable<string> CurrentTagBank() => ProgramImportService.LoadTagBank().Concat(_showTags).Concat(_rows.SelectMany(r => r.EffectiveTags));
    private void ShowTags_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        CommitPreview();
        var dialog = new ContentTagsWindow("Series defaults with optional season and file crop overrides.", _showTags, SelectedMediaKind() == "movies",
            seasons: _rows.Where(r => r.Season.HasValue).Select(r => r.Season!.Value)) { Owner = DialogHost };
        if (dialog.ShowDialog() != true) return;
        _showTags = dialog.SelectedTags; _showTagsEdited = true;
        foreach (var row in _rows) row.SetInheritedTags(_showTags);
        ShowTagsSummary.Text = TagRules.Preview(_showTags, SelectedMediaKind() == "movies"); UpdateReviewSummary();
    }
    private void RowTags_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not ProgramCandidateRow row) return;
        CommitPreview();
        var dialog = new ContentTagsWindow(row.Title, row.EffectiveTags, row.Kind == ProgramItemKind.Movie,
            fileMode: true, fileCrop: Y2Kable.Core.PlaybackCrop.Read(row.OwnTags),
            inheritedCrop: Y2Kable.Core.PlaybackCrop.Resolve(row.InheritedTags, [], row.Season)) { Owner = DialogHost };
        if (dialog.ShowDialog() == true) { row.SetTags(dialog.SelectedTags); row.SetCropOverride(dialog.FileCropOverride); }
    }
    private void RowSeason_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not ProgramCandidateRow row) return;
        CommitPreview();
        var dialog = new SeasonalFileWindow(row.Title, row.EffectiveTags) { Owner = DialogHost };
        if (dialog.ShowDialog() == true) row.SetSeasonalTags(dialog.SelectedTags);
    }
    private void Description_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not ProgramCandidateRow row) return;
        CommitPreview();
        var dialog = new DescriptionEditorWindow(row.Title, row.Summary) { Owner = DialogHost };
        if (dialog.ShowDialog() == true) row.SetDescription(dialog.Description);
    }
    private async void PreviewDescriptions_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || _analysis is null) return;
        if(!CandidateGrid.CommitEdit(DataGridEditingUnit.Cell,true)||!CandidateGrid.CommitEdit(DataGridEditingUnit.Row,true))return;
        if (_archiveContext is null && (_previewNeedsRescan || !ExistingSelectionCurrentPath()))
        {
            SetStatus("Scan the selected path before looking up episodes.", WarningBrush);
            return;
        }
        if (string.IsNullOrWhiteSpace(ShowTitleTextBox.Text) || !TryImportYear(false, out var year))
        {
            SetStatus("Enter the program title and either a four-digit year or no year.", WarningBrush);
            return;
        }
        var snapshot = _analysis with { Files = _rows.Select(r => r.ToCandidate()).ToArray() };
        var pending = snapshot.Files.Count(f => f.IsIncluded && f.NeedsNumberReview);
        if (!snapshot.Files.Any(f => f.IsIncluded && f.Kind == ProgramItemKind.Episode && !f.NeedsNumberReview))
        {
            SetStatus(pending > 0 ? "Resolve the episode numbering conflicts before lookup." : "Include an episode before lookup.", WarningBrush);
            return;
        }
        var choice = ConfirmEpisodeLookup();
        if (choice == EpisodeLookupChoice.Cancel) return;
        using var lookup = new CancellationTokenSource();
        _operationCancellation = lookup;
        SetBusy(true);
        try
        {
            SetStatus("Looking up episode information…", NormalBrush);
            var progress = new Progress<string>(message =>
            {
                // Progress callbacks are queued on the dispatcher and can arrive after completion.
                if (_operationCancellation == lookup && !lookup.IsCancellationRequested) SetStatus(message, NormalBrush);
            });
            var enriched = await _service.EnrichFromTvMazeAsync(snapshot, ShowTitleTextBox.Text.Trim(), year,
                lookup.Token, progress, replaceAutomatic: choice == EpisodeLookupChoice.Replace);
            lookup.Token.ThrowIfCancellationRequested();
            var report = enriched.LookupResult ?? new(0, 0, 0);
            if (report.Failed == 0 && report.Matched > 0)
            {
                // The service returns the same ordered rows and keeps unmatched records intact.
                _bulkDetailsUpdating = true;
                try
                {
                    for (var i = 0; i < _rows.Count; i++)
                    {
                        if (!ReferenceEquals(snapshot.Files[i], enriched.Files[i]))
                            _rows[i].ApplyOnlineMetadata(enriched.Files[i]);
                    }
                }
                finally { _bulkDetailsUpdating = false; }
                RefreshAiringScopes();
                UpdateReviewSummary();
            }
            var skipped = pending > 0 ? $" Skipped {pending} with unresolved numbering." : "";
            SetStatus(report.Failed > 0
                ? $"Lookup failed for {report.Failed} episodes. Your edits are unchanged.{skipped} {report.Error}"
                : $"Matched {report.Matched} · Unmatched {report.Unmatched}.{skipped} Review the table before saving.",
                report.Failed > 0 || pending > 0 ? WarningBrush : NormalBrush);
        }
        catch (OperationCanceledException) { SetStatus("Episode lookup cancelled. No files were changed.", NormalBrush); }
        catch (Exception ex) { SetStatus("Could not look up episode information: " + ex.Message, WarningBrush); }
        finally { _operationCancellation = null; SetBusy(false); }
    }
    private void CommitPreview() { CandidateGrid.CommitEdit(DataGridEditingUnit.Cell, true); CandidateGrid.CommitEdit(DataGridEditingUnit.Row, true); }
    private void CandidateGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is ProgramCandidateRow row && !row.IsNumbered && e.Column.Header?.ToString() is "SEASON" or "EPISODE") e.Cancel = true;
    }
    private async void Place_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not ProgramCandidateRow row) return;
        CommitPreview(); EndPlacement(); _placementTarget = row;
        if (_analysis?.IsSingleFile == true) { await BrowsePlacementLibrary(); return; }
        PlacementBar.Visibility = Visibility.Visible;
        PlacementPrompt.Text = $"Placing {row.Title}: click an anchor row, then Before / After.";
    }
    private PlacementAnchor AnchorFor(ProgramCandidateRow row) => new(row.ItemId, ShowTitleTextBox.Text.Trim(), row.Title, row.Season, row.Episode, row.FullPath, null);
    private void CandidateSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == CandidateGrid && !_changingIncludeSelection &&
            (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == 0 &&
            e.AddedItems.OfType<ProgramCandidateRow>().LastOrDefault() is { } selected)
            _includeSelectionAnchor = selected;
        if (e.OriginalSource != CandidateGrid || _placementTarget is null || CandidateGrid.SelectedItem is not ProgramCandidateRow row || row == _placementTarget || !row.IsIncluded || !row.IsReady) return;
        foreach (var candidate in _rows) candidate.IsAnchorHighlighted = candidate == row;
        _placementAnchor = AnchorFor(row); PlacementPrompt.Text = _placementAnchor.Label;
    }
    private void PlaceBefore_Click(object sender, RoutedEventArgs e) => CompletePlacement("Before");
    private void PlaceAfter_Click(object sender, RoutedEventArgs e) => CompletePlacement("After");
    private void CompletePlacement(string relation)
    {
        if (_placementTarget is null || _placementAnchor is null) return;
        _placementTarget.SetPlacement(new(_placementAnchor.Id, relation, _placementAnchor.Label, _placementAnchor.LibraryRelativePath));
        EndPlacement(); UpdateReviewSummary();
    }
    private void ClearPlacement_Click(object sender, RoutedEventArgs e) { _placementTarget?.SetPlacement(null); EndPlacement(); }
    private void CancelPlacement_Click(object sender, RoutedEventArgs e) => EndPlacement();
    private async void PlacementLibrary_Click(object sender, RoutedEventArgs e) => await BrowsePlacementLibrary();
    private async Task BrowsePlacementLibrary()
    {
        if (_placementTarget is null) return;
        var target = _placementTarget;
        try
        {
            _libraryAnchors = _archiveContext is null ? await Task.Run(() => ProgramLibraryIndex.Load()) : _archiveContext.Anchors();
            var anchors = _rows.Where(r => r != target && r.IsIncluded && r.IsReady).Select(AnchorFor)
                .Concat(_libraryAnchors).Where(a => a.Id != target.ItemId).DistinctBy(a => a.Id).ToArray();
            var dialog = new PlacementPickerWindow(target.Title, anchors, target.Placement) { Owner = DialogHost };
            if (dialog.ShowDialog() == true) target.SetPlacement(dialog.Placement);
        }
        catch (Exception ex) { SetStatus("Could not load placement library: " + ex.Message, WarningBrush); }
        finally { EndPlacement(); UpdateReviewSummary(); }
    }
    private void EndPlacement()
    {
        _placementTarget = null; _placementAnchor = null;
        PlacementBar.Visibility = Visibility.Collapsed;
        foreach (var row in _rows) row.IsAnchorHighlighted = false;
    }
}
