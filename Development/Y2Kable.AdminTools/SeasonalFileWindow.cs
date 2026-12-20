using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class SeasonalFileWindow : MetadataEditorWindow
{
    private readonly List<CheckBox> _choices = [];
    public string[] SelectedTags => _choices.Where(c => c.IsChecked == true)
        .Select(c => "seasonal:" + c.Tag).DefaultIfEmpty("seasonal:all").ToArray();

    public SeasonalFileWindow(string title, IEnumerable<string> tags, SeasonalCalendarStore? store = null, bool filler = false)
        : base(filler ? "Seasonal filler" : "Seasonal live TV", title, 650, 390)
    {
        store ??= new SeasonalCalendarStore();
        var panel = new StackPanel();
        var choices = new WrapPanel();
        void Refresh(IEnumerable<string> selectedTags)
        {
            var selected = selectedTags.Where(SeasonalCalendar.IsTag).Select(t => t[9..])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (selected.Contains("all")) selected.Clear();
            choices.Children.Clear();
            _choices.Clear();
            var windows = store.Load().Windows;
            void Add(string id, string name, string? dates)
            {
                var box = new CheckBox { Content = name, Tag = id, ToolTip = dates,
                    Foreground = Brushes.White, Margin = new Thickness(0, 8, 18, 8), IsChecked = selected.Contains(id) };
                _choices.Add(box);
                choices.Children.Add(box);
            }
            foreach (var w in windows)
                Add(w.Id, w.Name, $"{w.StartMonth:00}/{w.StartDay:00} – {w.EndMonth:00}/{w.EndDay:00}");
            // Retain saved selections even if their calendar definition is unavailable.
            foreach (var id in selected.Except(windows.Select(w => w.Id), StringComparer.OrdinalIgnoreCase))
                Add(id, "Unavailable season (saved)", "Choose another season or uncheck to remove.");
        }
        Refresh(tags);
        panel.Children.Add(choices);
        panel.Children.Add(new TextBlock { Text = filler ? "None selected = all year. Multiple seasons combine. Changes take effect when the schedule is rebuilt." : "None selected = all year. Multiple seasons combine. On Demand stays available.",
            TextWrapping = TextWrapping.Wrap, Foreground = Silver, Margin = new Thickness(0, 12, 0, 18) });
        var dates = Button("Edit seasonal dates…", () =>
        {
            var selected = SelectedTags;
            new SeasonalDatesWindow { Owner = this }.ShowDialog();
            Refresh(selected);
        });
        dates.HorizontalAlignment = HorizontalAlignment.Left;
        dates.ToolTip = "Season dates apply to every file using that season and repeat each year.";
        panel.Children.Add(dates);
        Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Footer.Children.Add(Button("Clear seasons", () => { foreach (var box in _choices) box.IsChecked = false; }));
        Footer.Children.Add(Button("Save", () => DialogResult = true));
    }
}
