using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace Y2Kable;

internal static class OnDemandSearch
{
    public static IReadOnlyList<OnDemandCatalogItem> Filter(IReadOnlyList<OnDemandCatalogItem> items, string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return items;
        bool Matches(OnDemandCatalogItem item) =>
            words.All(word => (item.SeriesTitle + " " + item.Title).Contains(word, StringComparison.OrdinalIgnoreCase)) ||
            (item.Children?.Any(Matches) ?? false);
        return items.Where(Matches).ToList();
    }
}

// The remote mapper suppresses legacy keyboard messages while active. Apply
// ordinary editing commands to the same TextBox for its physical-keyboard path.
internal static class OnDemandSearchKeyboard
{
    public static void Apply(TextBox box, Key key, ModifierKeys modifiers, string text)
    {
        if ((modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
        bool ctrl = modifiers.HasFlag(ModifierKeys.Control), shift = modifiers.HasFlag(ModifierKeys.Shift);
        RoutedCommand? command = key switch
        {
            Key.A when ctrl => ApplicationCommands.SelectAll,
            Key.C when ctrl => ApplicationCommands.Copy,
            Key.X when ctrl => ApplicationCommands.Cut,
            Key.V when ctrl => ApplicationCommands.Paste,
            Key.Z when ctrl => ApplicationCommands.Undo,
            Key.Y when ctrl => ApplicationCommands.Redo,
            Key.Back => ctrl ? EditingCommands.DeletePreviousWord : EditingCommands.Backspace,
            Key.Delete => ctrl ? EditingCommands.DeleteNextWord : EditingCommands.Delete,
            Key.Home => shift ? EditingCommands.SelectToLineStart : EditingCommands.MoveToLineStart,
            Key.End => shift ? EditingCommands.SelectToLineEnd : EditingCommands.MoveToLineEnd,
            Key.Left => ctrl ? (shift ? EditingCommands.SelectLeftByWord : EditingCommands.MoveLeftByWord) : (shift ? EditingCommands.SelectLeftByCharacter : EditingCommands.MoveLeftByCharacter),
            Key.Right => ctrl ? (shift ? EditingCommands.SelectRightByWord : EditingCommands.MoveRightByWord) : (shift ? EditingCommands.SelectRightByCharacter : EditingCommands.MoveRightByCharacter),
            _ => null
        };
        if (command is not null)
        {
            if (command.CanExecute(null, box)) command.Execute(null, box);
            return;
        }
        if (ctrl || text.Length == 0 || text.Any(char.IsControl)) return;
        var remaining = box.MaxLength == 0 ? int.MaxValue : box.MaxLength - (box.Text.Length - box.SelectionLength);
        var insert = text[..Math.Min(text.Length, Math.Max(0, remaining))];
        var caret = box.SelectionStart;
        box.SelectedText = insert;
        box.Select(caret + insert.Length, 0);
    }
}
