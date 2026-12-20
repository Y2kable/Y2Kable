using System.Windows;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private void RefreshNumberReview()
    {
        NumberReviewColumn.Visibility = _rows.Any(r => r.HasNumberConflict) ? Visibility.Visible : Visibility.Collapsed;
        var pending = _rows.Count(r => r.IsIncluded && r.NeedsNumberReview);
        NumberReviewBar.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (pending == 0) return;
        NumberReviewText.Text = $"{pending:N0} numbering conflict{(pending == 1 ? "" : "s")}. Choose a source in the table or type the missing numbers. Online lookup skips unresolved rows.";
        NumberReviewActions.Visibility = _rows.Any(r => r.IsIncluded && r.AwaitingNumberChoice)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowNumberConflict_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        CommitPreview();
        var row = _rows.FirstOrDefault(r => r.IsIncluded && r.NeedsNumberReview);
        if (row == null) return;
        CandidateGrid.SelectedItem = row;
        CandidateGrid.ScrollIntoView(row, NumberReviewColumn);
    }

    private void UseFilenames_Click(object sender, RoutedEventArgs e) => ApplyNumberSource("Use Filename");
    private void UseNfos_Click(object sender, RoutedEventArgs e) => ApplyNumberSource("Use NFO");

    private void ApplyNumberSource(string source)
    {
        if (_operationRunning) return;
        CommitPreview();
        _bulkDetailsUpdating = true;
        try
        {
            foreach (var row in _rows.Where(r => r.IsIncluded && r.AwaitingNumberChoice))
                row.NumberSource = source;
        }
        finally { _bulkDetailsUpdating = false; }
        RefreshAiringScopes();
        UpdateReviewSummary();
    }
}
