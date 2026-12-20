using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Y2Kable.AdminTools;

public sealed partial class ContentTagsWindow : MetadataEditorWindow
{
    private readonly string[] _original;
    private readonly CheckBox _kids = new(), _movies = new(), _sports = new(), _adult = new();
    public string[] SelectedTags => TagRules.Clean(TagRules.ReplaceFunctional(_original,
        new[] { (_kids, "kids"), (_movies, "movies"), (_sports, "sports"), (_adult, "adult") }
            .Where(p => p.Item1.IsChecked == true).Select(p => p.Item2)).Where(t => !Y2Kable.Core.PlaybackCrop.IsTag(t)).Concat(_cropTags));
    public ContentTagsWindow(string title, IEnumerable<string> tags, bool movie = false,
        IEnumerable<int>? seasons = null, bool fileMode = false, bool? fileCrop = null, bool inheritedCrop = false)
        : base("Content tags", fileMode ? title : "Defaults; individual files can override these.", 620, 440)
    {
        _original = tags.ToArray();
        var selected = TagRules.Visible(tags, movie);
        var panel = new StackPanel();
        foreach (var (box, key, label) in new[] {
            (_kids, "kids", "Kids — light-blue guide tiles"),
            (_movies, "movies", "Movies — purple guide tiles"),
            (_sports, "sports", "Sports — green guide tiles"),
            (_adult, "adult", "Adult — hidden from On Demand in Kid Mode") })
        {
            box.Content = label; box.Foreground = Brushes.White; box.Margin = new Thickness(0, 7, 0, 7);
            box.IsChecked = selected.Contains(key); panel.Children.Add(box);
            if (box != _adult) box.Click += (_, _) =>
            {
                if (box.IsChecked == true)
                    foreach (var other in new[] { _kids, _movies, _sports }.Where(c => c != box)) other.IsChecked = false;
            };
        }
        AddCropControls(panel, seasons, fileMode, fileCrop, inheritedCrop);
        panel.Children.Add(new TextBlock { Text = "Movie items get Movies automatically. With no guide category, ordinary TV is navy. Cropping only changes playback, not your files.",
            TextWrapping = TextWrapping.Wrap, Foreground = Silver, Margin = new Thickness(0, 14, 0, 0) });
        Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Footer.Children.Add(Button("Save", () => DialogResult = true));
    }
}
