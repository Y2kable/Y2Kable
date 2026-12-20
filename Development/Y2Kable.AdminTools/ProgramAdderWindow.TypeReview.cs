using System.Windows;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    internal ProgramCandidateRow[] FilesNeedingTypeReview() => _rows
        .Where(r => r.IsIncluded && r.TypeReviewReason.Length > 0).ToArray();

    private void ReviewFileTypes_Click(object sender, RoutedEventArgs e)
    {
        if (!_operationRunning) ReviewFileTypesBeforeImport();
    }

    private bool ReviewFileTypesBeforeImport()
    {
        CommitPreview();
        var flagged = FilesNeedingTypeReview();
        if (flagged.Length == 0) return true;
        var dialog = new FileTypeReviewWindow(flagged) { Owner = DialogHost };
        dialog.ShowDialog();
        if (dialog.Choice == FileTypeReviewChoice.KeepEpisodes) return true;
        ApplyTypeReviewChoice(flagged, dialog.Choice);
        return false; // Return to the preview before the user commits any changed choices.
    }

    internal void ApplyTypeReviewChoice(IEnumerable<ProgramCandidateRow> candidates, FileTypeReviewChoice choice)
    {
        var flagged = candidates.Where(r => r.IsIncluded && r.TypeReviewReason.Length > 0).ToArray();
        _bulkKindUpdating = true;
        try
        {
            foreach (var row in flagged)
            {
                if (choice == FileTypeReviewChoice.Specials) row.Kind = ProgramItemKind.Special;
                else if (choice == FileTypeReviewChoice.Exclude) row.IsIncluded = false;
            }
        }
        finally { _bulkKindUpdating = false; }
        CandidateGrid.SelectedItems.Clear();
        foreach (var row in flagged) CandidateGrid.SelectedItems.Add(row);
        if (flagged.FirstOrDefault() is { } first) CandidateGrid.ScrollIntoView(first);
        RefreshAiringScopes();
        UpdateReviewSummary();
        if (choice == FileTypeReviewChoice.Specials)
            SetStatus($"Marked {flagged.Length} file(s) as Special in the preview. Review, then add or save when ready.", NormalBrush);
        else if (choice == FileTypeReviewChoice.Exclude)
            SetStatus($"Unchecked {flagged.Length} file(s). They will be left out when you add or save this program. Nothing was deleted.", NormalBrush);
    }
}
