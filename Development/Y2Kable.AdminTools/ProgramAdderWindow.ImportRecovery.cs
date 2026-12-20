using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private string? _savedDraftPath;
    private bool _restoringDraft;
    internal string? DraftStorageRoot { get; set; }

    private void UpdateIncludeAllState()
    {
        IncludeAllCheckBox.IsChecked = _rows.Count == 0 || _rows.All(r => !r.IsIncluded) ? false
            : _rows.All(r => r.IsIncluded) ? true : null;
        IncludeAllCheckBox.IsEnabled = !_operationRunning && _rows.Count > 0;
    }
    private void IncludeAll_Click(object sender, RoutedEventArgs e) => ApplyAllInclusion(!_rows.All(r => r.IsIncluded));
    internal void ApplyAllInclusion(bool included)
    {
        if (_operationRunning) return;
        CommitPreview();
        _bulkIncludeUpdating = true;
        try { foreach (var row in _rows) row.IsIncluded = included; }
        finally { _bulkIncludeUpdating = false; }
        RefreshAiringScopes();
        UpdateReviewSummary();
    }
    internal ImportDraft? CaptureImportDraft()
    {
        if (_archiveContext is not null || _analysis is null || _editContext is not null || _rows.Count == 0) return null;
        CommitPreview();
        return new(1, _analysis, BuildImportRequest(int.TryParse(YearTextBox.Text, out var year) ? year : null),
            YearTextBox.Text, _rows.Select(r => new ImportDraftRow(r.ToCandidate(), r.SeasonText, r.EpisodeText, r.ImportStatus)).ToArray(), DateTimeOffset.Now)
        {
            PendingBumpers = _channelRows.Where(r => r.BumperChoices.Any(c => c.Pending is not null))
                .ToDictionary(r => r.ChannelId, r => r.BumperChoices.ToArray())
        };
    }
    private void SaveImportDraft()
    {
        if (CaptureImportDraft() is { } draft) _savedDraftPath = ImportSessionStore.Save(draft, DraftStorageRoot);
    }
    private void CompleteImportDraft()
    {
        if (_savedDraftPath is null) return;
        try { File.Delete(_savedDraftPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ImportSessionStore.Log("Removing completed import draft", ex.ToString()); }
    }
    private void SaveDraft_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveImportDraft();
            SetStatus(_savedDraftPath is null ? "Inspect files first." : "Saved. Use Resume saved import to reopen these choices later.", NormalBrush);
        }
        catch (Exception ex) { ReportImportError("Saving unfinished import", ex); }
    }
    private void ResumeDraft_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || _editContext is not null) return;
        var picker = new OpenFileDialog { Title = "Resume an unfinished import", InitialDirectory = ImportSessionStore.Root,
            Filter = "Saved Y2Kable imports|*.y2import.json" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var draft = ImportSessionStore.Read(picker.FileName);
            SaveImportDraft();
            RestoreImportDraft(draft);
            _savedDraftPath = picker.FileName;
        }
        catch (Exception ex) { ReportImportError("Opening unfinished import", ex); }
    }
    internal void RestoreImportDraft(ImportDraft draft)
    {
        _restoringDraft = true;
        try
        {
            foreach (var row in _rows) row.PropertyChanged -= CandidateRow_Changed;
            EndPlacement();
            _analysis = draft.Analysis;
            _deletedPaths.Clear();
            foreach(var relative in draft.Request.DeletedRelativePaths)
                if(ProgramLibraryIndex.SafeCombine(_analysis.ContentRoot,relative) is {} path)_deletedPaths.Add(path);
            _previewNeedsRescan = false;
            FolderTextBox.Text = draft.Analysis.SelectionPath;
            MediaKindCombo.SelectedIndex = draft.Request.MediaKind == "movies" ? 1 : draft.Request.MediaKind == "other_videos" ? 2 : 0;
            ShowTitleTextBox.Text = draft.Request.ShowTitle;
            YearTextBox.Text = draft.YearText;
            ScheduleCombo.SelectedItem = _schedules.FirstOrDefault(s => s.Id == draft.Request.Schedule.Id) ?? _schedules[0];
            FetchMetadataCheckBox.IsChecked = draft.Request.FetchMetadata;
            OnDemandCheckBox.IsChecked = draft.Request.IncludeOnDemand;
            _showTags = draft.Request.ShowTags ?? [];
            _showTagsEdited = draft.Request.ShowTagsEdited;
            _rows = draft.Rows.Select(r => new ProgramCandidateRow(r.Candidate)
                { SeasonText = r.SeasonText, EpisodeText = r.EpisodeText }).ToList();
            for (var i = 0; i < _rows.Count; i++) _rows[i].SetImportStatus(draft.Rows[i].ImportStatus);
            RestoreChannels(draft.Request.EffectiveChannels);
            foreach (var channel in _channelRows)
                if (draft.PendingBumpers?.TryGetValue(channel.ChannelId, out var choices) == true)
                {
                    channel.BumperChoices = choices.ToList();
                    channel.BumpersChanged();
                }
            _programRevision = draft.Request.ExpectedProgramRevision;
            _existingSetup = _service.InspectExistingSetup(draft.Analysis.SelectionPath);
            ExistingSetupNotice.Visibility = _existingSetup is null ? Visibility.Collapsed : Visibility.Visible;
            ExistingSetupText.Text = _existingSetup?.Message ?? "";
            RestoreSetupButton.Visibility = EditExistingButton.Visibility = _existingSetup?.Registered == true ? Visibility.Visible : Visibility.Collapsed;
            if (_rows.Any(r => r.Placement is not null)) _libraryAnchors = ProgramLibraryIndex.Load();
            foreach (var row in _rows)
            {
                row.SetLanguageError("Rescan to refresh tracks");
                row.PropertyChanged += CandidateRow_Changed;
            }
            CandidateGrid.ItemsSource = _rows;
            ShowTagsSummary.Text = TagRules.Preview(_showTags, draft.Request.MediaKind == "movies");
            RefreshLanguageSummary();
            RefreshAiringScopes(); RefreshAiringDefault(); UpdateReviewSummary(); SetBusy(false);
            var missing = _rows.Count(r => r.IsIncluded && !File.Exists(r.FullPath));
            SetStatus(missing > 0 ? $"Resumed. {missing} included file(s) are missing. Reconnect the files or uncheck them before adding."
                : "Resumed your reviewed choices. Already indexed files are reused on retry; a completed program cannot be added twice.", missing > 0 ? WarningBrush : GoodBrush);
        }
        finally { _restoringDraft = false; }
    }
    private void ReportImportError(string stage, Exception error)
    {
        ImportSessionStore.Log(stage + " · " + StatusText.Text, error.ToString());
        SetStatus(ImportSessionStore.FailureMessage(error), ErrorBrush);
    }
    private void OpenImportLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ImportSessionStore.Root);
            if (!File.Exists(ImportSessionStore.LogPath)) File.WriteAllText(ImportSessionStore.LogPath, "No import errors have been recorded.\r\n");
            Process.Start(new ProcessStartInfo(ImportSessionStore.LogPath) { UseShellExecute = true });
        }
        catch (Exception ex) { SetStatus("Could not open the import log: " + ex.Message, ErrorBrush); }
    }
}
