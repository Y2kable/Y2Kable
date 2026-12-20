using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private ProgramCandidateRow? _includeSelectionAnchor;
    private bool _changingIncludeSelection;
    private bool _bulkIncludeUpdating;
    internal void SelectIncludeRows(ProgramCandidateRow row, ModifierKeys modifiers)
    {
        if (_operationRunning) return;
        _changingIncludeSelection = true;
        try
        {
            if ((modifiers & ModifierKeys.Shift) != 0)
            {
                var displayed = CandidateGrid.Items.OfType<ProgramCandidateRow>().ToList();
                var anchor = _includeSelectionAnchor ?? CandidateGrid.SelectedItem as ProgramCandidateRow ?? row;
                var start = displayed.IndexOf(anchor); var end = displayed.IndexOf(row);
                if (start < 0) start = end;
                if ((modifiers & ModifierKeys.Control) == 0) CandidateGrid.SelectedItems.Clear();
                for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                    if (!CandidateGrid.SelectedItems.Contains(displayed[i])) CandidateGrid.SelectedItems.Add(displayed[i]);
                _includeSelectionAnchor = anchor;
            }
            else
            {
                if ((modifiers & ModifierKeys.Control) != 0)
                {
                    if (CandidateGrid.SelectedItems.Contains(row)) CandidateGrid.SelectedItems.Remove(row);
                    else CandidateGrid.SelectedItems.Add(row);
                }
                else if (!CandidateGrid.SelectedItems.Contains(row)) CandidateGrid.SelectedItem = row;
                _includeSelectionAnchor = row;
            }
        }
        finally { _changingIncludeSelection = false; }
    }

    private void Include_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ProgramCandidateRow row } check) return;
        if (_operationRunning) { e.Handled = true; return; }
        // Modified clicks belong to DataGrid's normal range/toggle selection.
        // Do not check a row just because it was Ctrl/Shift-selected.
        if (Keyboard.Modifiers != ModifierKeys.None)
        {
            SelectIncludeRows(row, Keyboard.Modifiers);
            e.Handled = true;
            return;
        }
        e.Handled = true; // Prevent the grid collapsing an existing multi-selection.
        SelectIncludeRows(row, ModifierKeys.None);
        ApplySelectedInclusion(row, !row.IsIncluded);
    }

    private void Include_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: ProgramCandidateRow row } check)
            ApplySelectedInclusion(row, check.IsChecked == true);
    }

    internal void ApplySelectedInclusion(ProgramCandidateRow source, bool included)
    {
        if (_operationRunning) return;
        var targets = CandidateGrid.SelectedItems.Contains(source)
            ? CandidateGrid.SelectedItems.Cast<ProgramCandidateRow>().ToArray() : [source];
        CommitPreview();
        _bulkIncludeUpdating = true;
        try { foreach (var row in targets) row.IsIncluded = included; }
        finally { _bulkIncludeUpdating = false; }
        RefreshAiringScopes();
        UpdateReviewSummary();
    }
}
