using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Y2Kable.AdminTools;

internal enum FileTypeReviewChoice { Review, KeepEpisodes, Specials, Exclude }

internal sealed class FileTypeReviewWindow : MetadataEditorWindow
{
    public FileTypeReviewChoice Choice { get; private set; } = FileTypeReviewChoice.Review;

    public FileTypeReviewWindow(IReadOnlyList<ProgramCandidateRow> files)
        : base("Check these file types", $"{files.Count} possible specials, shorts, or movies", 900, 560)
    {
        Body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Body.RowDefinitions.Add(new());
        Body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Body.Children.Add(new TextBlock
        {
            Text = "These files are marked Episode, but Season 0 or their folder names suggest extras. Even valid episode numbers cannot confirm their type. This is a suggestion, not a confirmed error.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        var list = new DataGrid { ItemsSource = files, AutoGenerateColumns = false, IsReadOnly = true,
            CanUserAddRows = false, CanUserDeleteRows = false, Background = Gunmetal, Foreground = Brushes.White,
            RowBackground = Gunmetal, AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(43, 49, 54)),
            HeadersVisibility = DataGridHeadersVisibility.Column };
        list.Columns.Add(new DataGridTextColumn { Header = "FILE", Binding = new Binding(nameof(ProgramCandidateRow.FileName)), MinWidth = 280, Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap), new Setter(FrameworkElement.MarginProperty, new Thickness(5)) } } });
        list.Columns.Add(new DataGridTextColumn { Header = "WHY CHECK?", Binding = new Binding(nameof(ProgramCandidateRow.TypeReviewReason)), MinWidth = 280, Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap), new Setter(FrameworkElement.MarginProperty, new Thickness(5)) } } });
        list.ColumnHeaderStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader))
        { Setters = { new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(32, 37, 42))), new Setter(Control.ForegroundProperty, Brushes.White), new Setter(Control.PaddingProperty, new Thickness(6)) } };
        Grid.SetRow(list, 1); Body.Children.Add(list);
        var help = new TextBlock
        {
            Text = "Review in table: choose Episode, Special, or Movie yourself.\nMark as Specials: changes only these files and clears their episode numbers. It may help with import, but is not a guaranteed fix.\nLeave these files out: unchecks them; the other files can still be added. Nothing is deleted.",
            TextWrapping = TextWrapping.Wrap, Foreground = Silver, Margin = new Thickness(0, 14, 0, 0)
        };
        Grid.SetRow(help, 2); Body.Children.Add(help);
        Footer.Children.Clear();
        var review = Button("Review in table", Close); review.IsCancel = true; Footer.Children.Add(review);
        void Choose(FileTypeReviewChoice choice) { Choice = choice; DialogResult = true; }
        Footer.Children.Add(Button("Leave these files out", () => Choose(FileTypeReviewChoice.Exclude)));
        Footer.Children.Add(Button("Mark as Specials", () => Choose(FileTypeReviewChoice.Specials)));
        Footer.Children.Add(Button("Keep as Episodes", () => Choose(FileTypeReviewChoice.KeepEpisodes)));
    }
}
