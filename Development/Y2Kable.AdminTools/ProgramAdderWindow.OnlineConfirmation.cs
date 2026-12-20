using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Y2Kable.AdminTools;
public partial class ProgramAdderWindow
{
    private EpisodeLookupChoice ConfirmEpisodeLookup()
    {
        var identity = ShowTitleTextBox.Text.Trim();
        if (YearTextBox.Text.Trim() is { Length: > 0 } year) identity += $" ({year})";
        var dialog = new EpisodeLookupWindow(identity, MixedFolderHint.Visibility == Visibility.Visible)
            { Owner = DialogHost };
        dialog.ShowDialog();
        return dialog.Choice;
    }
}

internal enum EpisodeLookupChoice { Cancel, Fill, Replace }

internal sealed class EpisodeLookupWindow : MetadataEditorWindow
{
    public EpisodeLookupChoice Choice { get; private set; }

    internal EpisodeLookupWindow(string identity, bool mixed)
        : base("Find Episode Info Online", $"TVmaze  ·  {identity}", 680, 380)
    {
        var text = new StackPanel();
        void Explain(string message, bool warning = false) => text.Children.Add(new TextBlock
        {
            Text = message, TextWrapping = TextWrapping.Wrap, Foreground = warning ? Brushes.Khaki : Brushes.White,
            FontSize = 14, Margin = new Thickness(0, 0, 0, 10)
        });
        if (mixed) Explain("This selection may contain several shows. All included episodes will use the show above.", true);
        Explain("Fill Missing Metadata Only keeps existing titles and descriptions. It can replace a generated show name with the episode title.");
        Explain("Replace Existing Metadata also replaces automatic titles and descriptions from filenames, embedded tags and NFOs.");
        Explain("Both keep your manual edits and existing episode numbers. Review matches before saving.");
        Body.Children.Add(text);
        void Choose(EpisodeLookupChoice choice) { Choice = choice; DialogResult = true; }
        var fill = Button("Fill Missing Metadata Only", () => Choose(EpisodeLookupChoice.Fill));
        fill.SetResourceReference(StyleProperty, "AdminBlueButton");
        fill.IsDefault = true;
        Footer.Children.Insert(0, Button("Replace Existing Metadata", () => Choose(EpisodeLookupChoice.Replace)));
        Footer.Children.Insert(1, fill);
        Loaded += (_, _) => fill.Focus();
    }
}
