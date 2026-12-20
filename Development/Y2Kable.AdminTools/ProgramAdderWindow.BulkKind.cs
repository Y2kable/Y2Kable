using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private bool _bulkKindUpdating;

    private void KindCell_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ComboBox { DataContext: ProgramCandidateRow row } combo) return;
        if (_operationRunning) { e.Handled = true; return; }
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(combo, origin) is ComboBoxItem) return;
        // Modified clicks select rows without opening or changing their type.
        if ((Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0)
        {
            SelectIncludeRows(row, Keyboard.Modifiers);
            e.Handled = true;
            return;
        }
        var selected = CandidateGrid.SelectedItems.Cast<ProgramCandidateRow>().ToArray();
        SelectIncludeRows(row, ModifierKeys.None);
        if (!selected.Contains(row) || selected.Length < 2) return;
        e.Handled = true;
        CommitPreview();
        combo.Focus();
        foreach (var item in selected)
            if (!CandidateGrid.SelectedItems.Contains(item)) CandidateGrid.SelectedItems.Add(item);
        combo.IsDropDownOpen = !combo.IsDropDownOpen;
    }

    private void KindCell_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_bulkKindUpdating && sender is ComboBox { IsDropDownOpen: true, DataContext: ProgramCandidateRow row, SelectedItem: ProgramItemKind kind })
            ApplySelectedKind(row, kind);
    }

    private void KindItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ComboBoxItem { Content: ProgramItemKind kind } item ||
            ItemsControl.ItemsControlFromItemContainer(item) is not ComboBox { DataContext: ProgramCandidateRow row } combo) return;
        // Clicking the source row's existing value must still update mixed selections.
        e.Handled = true;
        combo.IsDropDownOpen = false;
        ApplySelectedKind(row, kind);
    }

    internal void ApplySelectedKind(ProgramCandidateRow source, ProgramItemKind kind)
    {
        if (_operationRunning || _bulkKindUpdating) return;
        var targets = CandidateGrid.SelectedItems.Contains(source)
            ? CandidateGrid.SelectedItems.Cast<ProgramCandidateRow>().ToArray() : [source];
        _bulkKindUpdating = true;
        try
        {
            CommitPreview();
            foreach (var row in targets) row.Kind = kind;
            CommitPreview();
        }
        finally { _bulkKindUpdating = false; }
        RefreshAiringScopes();
        UpdateReviewSummary();
    }
}
