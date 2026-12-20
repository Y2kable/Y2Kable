using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private bool _bulkAiringUpdating;

    private void AiringCell_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ComboBox combo || combo.DataContext is not ProgramCandidateRow row || _operationRunning) return;
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(combo, origin) is ComboBoxItem) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        var selected = CandidateGrid.SelectedItems.Cast<ProgramCandidateRow>().ToArray();
        if (!selected.Contains(row)) { CandidateGrid.SelectedItem = row; return; }
        if (selected.Length < 2) return;
        // Opening an editor in an already-selected row must not collapse the range.
        e.Handled = true;
        CommitPreview();
        combo.Focus();
        foreach (var item in selected)
            if (!CandidateGrid.SelectedItems.Contains(item)) CandidateGrid.SelectedItems.Add(item);
        combo.IsDropDownOpen = !combo.IsDropDownOpen;
    }

    private void AiringCell_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Ignore binding initialization and inherited-label refreshes. Keyboard changes
        // in an open dropdown use the same bulk operation as pointer selection.
        if (!_bulkAiringUpdating && sender is ComboBox { IsDropDownOpen: true, DataContext: ProgramCandidateRow row, SelectedItem: AiringChoice choice })
            ApplySelectedAiring(row, choice);
    }

    private void AiringItem_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ComboBoxItem { Content: AiringChoice choice } item ||
            ItemsControl.ItemsControlFromItemContainer(item) is not ComboBox { DataContext: ProgramCandidateRow row } combo) return;
        // Explicit selection also applies when this row already has that value but
        // other selected rows differ; SelectionChanged alone cannot detect that.
        e.Handled = true;
        combo.IsDropDownOpen = false;
        ApplySelectedAiring(row, choice);
    }

    internal void ApplySelectedAiring(ProgramCandidateRow source, AiringChoice choice)
    {
        if (_operationRunning || _bulkAiringUpdating) return;
        var targets = CandidateGrid.SelectedItems.Contains(source)
            ? CandidateGrid.SelectedItems.Cast<ProgramCandidateRow>().ToArray() : [source];
        _bulkAiringUpdating = true;
        try
        {
            CommitPreview();
            foreach (var row in targets) row.AiringChoice = row.AiringChoices.Single(c => c.Weight == choice.Weight);
            CommitPreview();
        }
        finally { _bulkAiringUpdating = false; }
        UpdateReviewSummary();
    }
}
