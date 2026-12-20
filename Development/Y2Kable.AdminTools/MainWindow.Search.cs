using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Y2Kable.AdminTools;

public partial class MainWindow
{
    private static bool SearchMatches(string text, string? search) =>
        (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));

    private void SetProgramInventory(IReadOnlyList<ProgramInventoryRow> inventory)
    {
        var selectedId = (ShowHealthGrid.SelectedItem as ProgramInventoryRow)?.Edit.ProgramId;
        var view = new ListCollectionView(inventory.ToList()) {
            Filter = item => item is ProgramInventoryRow row && SearchMatches(row.Name, ProgramSearchBox.Text)
        };
        ShowHealthGrid.ItemsSource = view;
        var selected = inventory.FirstOrDefault(row => row.Edit.ProgramId == selectedId);
        if (selected is not null && view.Contains(selected)) ShowHealthGrid.SelectedItem = selected;
    }

    private void SetChannelInventory(IReadOnlyList<ChannelHealthRow> channels)
    {
        var selectedId = (ChannelManagerGrid.SelectedItem as ChannelHealthRow)?.Id;
        // A private view keeps this filter independent of the dashboard's shared data.
        var view = new ListCollectionView(channels.ToList()) {
            Filter = item => item is ChannelHealthRow row && SearchMatches($"{row.Number} {row.Name}", ChannelSearchBox.Text)
        };
        ChannelManagerGrid.ItemsSource = view;
        var selected = channels.FirstOrDefault(row => row.Id == selectedId);
        if (selected is not null && view.Contains(selected)) ChannelManagerGrid.SelectedItem = selected;
    }

    private void ProgramSearch_Changed(object sender, TextChangedEventArgs e) =>
        (ShowHealthGrid?.ItemsSource as ICollectionView)?.Refresh();

    private void ChannelSearch_Changed(object sender, TextChangedEventArgs e) =>
        (ChannelManagerGrid?.ItemsSource as ICollectionView)?.Refresh();

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        var box = Equals((sender as FrameworkElement)?.Tag, "Channels") ? ChannelSearchBox : ProgramSearchBox;
        box.Clear(); box.Focus();
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || sender is not TextBox box) return;
        box.Clear(); e.Handled = true;
    }
}
