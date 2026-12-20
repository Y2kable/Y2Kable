using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;
public sealed partial class ContentTagsWindow
{
    private string[] _cropTags = [];
    private readonly CheckBox _crop = new();
    private readonly Button _scope = new() { Width = 155, Foreground = Brushes.Black, Content = "Whole series", ToolTip = "Choose whole series or multiple seasons. This affects cropping only." };
    private readonly HashSet<int> _seasons = [];
    private MenuItem _inherit = null!;
    private bool _fileMode, _inheritedCrop;
    private IEnumerable<int?> Targets => _seasons.Count == 0 ? new int?[] { null } : _seasons.Order().Select(s => (int?)s);
    public bool? FileCropOverride => PlaybackCrop.Read(_cropTags);
    private void AddCropControls(StackPanel panel, IEnumerable<int>? seasons, bool fileMode, bool? fileCrop, bool inheritedCrop)
    {
        _fileMode = fileMode; _inheritedCrop = inheritedCrop;
        _cropTags = fileMode ? PlaybackCrop.Set([], fileCrop) : _original.Where(PlaybackCrop.IsTag).ToArray();
        var menu = new ContextMenu();
        var whole = new MenuItem { Header = "Whole series", IsCheckable = true, IsChecked = true, StaysOpenOnClick = true };
        menu.Items.Add(whole);
        void UpdateSelection()
        {
            whole.IsChecked = _seasons.Count == 0;
            foreach (var item in menu.Items.OfType<MenuItem>().Where(i => i.Tag is int)) item.IsChecked = _seasons.Contains((int)item.Tag);
            _scope.Content = _seasons.Count == 0 ? "Whole series" : _seasons.Count == 1 ? $"Season {_seasons.Single()}" : $"{_seasons.Count} seasons";
            RefreshCrop();
        }
        whole.Click += (_, _) => { _seasons.Clear(); UpdateSelection(); };
        foreach (var season in (seasons ?? []).Distinct().Order())
        {
            var item = new MenuItem { Header = $"Season {season}", Tag = season, IsCheckable = true, StaysOpenOnClick = true };
            item.Click += (_, _) => { if (item.IsChecked) _seasons.Add(season); else _seasons.Remove(season); UpdateSelection(); };
            menu.Items.Add(item);
        }
        _scope.ContextMenu = menu;
        _scope.Click += (_, _) => { menu.PlacementTarget = _scope; menu.IsOpen = true; };
        _crop.Content = new TextBlock { Text = "4:3 crop — Remove built-in side bars from widescreen video", TextWrapping = TextWrapping.Wrap };
        _crop.Foreground = Brushes.White; _crop.Margin = new Thickness(0, 7, 0, 7);
        if (fileMode) panel.Children.Add(_crop);
        else
        {
            var row = new Grid(); row.ColumnDefinitions.Add(new()); row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(_crop);
            _scope.Margin = new Thickness(10, 0, 0, 0); _scope.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_scope, 1); row.Children.Add(_scope); panel.Children.Add(row);
        }
        _crop.Click += (_, _) => { foreach (var season in Targets) _cropTags = PlaybackCrop.Set(_cropTags, _crop.IsChecked == true, season); RefreshCrop(); };
        _inherit = new MenuItem { Header = "Use inherited setting" };
        _inherit.Click += (_, _) => { foreach (var season in Targets) _cropTags = PlaybackCrop.Set(_cropTags, null, season); RefreshCrop(); };
        _crop.ContextMenu = new ContextMenu(); _crop.ContextMenu.Items.Add(_inherit);
        RefreshCrop();
    }
    private void RefreshCrop()
    {
        var own = Targets.Select(s => PlaybackCrop.Read(_cropTags, s)).ToArray();
        var effective = Targets.Select(s => PlaybackCrop.Read(_cropTags, s) ?? (_fileMode ? _inheritedCrop : s.HasValue && PlaybackCrop.Read(_cropTags) == true)).Distinct().ToArray();
        _crop.IsChecked = effective.Length == 1 ? effective[0] : null;
        var canInherit = _fileMode || _seasons.Count > 0;
        _inherit.Visibility = canInherit ? Visibility.Visible : Visibility.Collapsed;
        _inherit.IsEnabled = own.Any(v => v.HasValue);
        _crop.ToolTip = "Use for 4:3 pictures stored inside a widescreen frame."
            + (effective.Length > 1 ? "\nSelected seasons have mixed settings. Click to apply one setting to all selected seasons." : "")
            + (canInherit ? "\nRight-click to use the inherited setting for the selected file/seasons." : "");
    }
}
