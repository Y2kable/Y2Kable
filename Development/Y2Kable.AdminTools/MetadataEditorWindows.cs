using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Y2Kable.AdminTools;

public class MetadataEditorWindow : Window
{
    protected readonly Grid Body = new() { Margin = new Thickness(20) };
    protected readonly WrapPanel Footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16) };
    protected static Brush Gunmetal => new SolidColorBrush(Color.FromRgb(52, 58, 64));
    protected static Brush Silver => new SolidColorBrush(Color.FromRgb(201, 205, 208));
    public MetadataEditorWindow(string title, string subtitle, double width = 720, double height = 520, bool scrollWholeWindow = true)
    {
        Title = title + " · Y2Kable"; Width = width; Height = height; MinWidth = 500; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Gunmetal; Foreground = Brushes.White; FontFamily = new FontFamily("Arial"); FontSize = 13;
        var root = new Grid(); root.RowDefinitions.Add(new() { Height = GridLength.Auto, MinHeight = 86 }); root.RowDefinitions.Add(new()); root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new StackPanel { Margin = new Thickness(20, 12, 20, 8) };
        header.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 23, FontWeight = FontWeights.Bold });
        header.Children.Add(new TextBlock { Text = subtitle, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        var banner=new DockPanel();
        var logo=new Image{Source=new System.Windows.Media.Imaging.CroppedBitmap(new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Y2Kable.AdminTools;component/Assets/Y2Kable.png")),new Int32Rect(365,244,2269,1123)),Height=64,Width=129,Stretch=Stretch.Uniform,Margin=new Thickness(16,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(logo,"Y2Kable");RenderOptions.SetBitmapScalingMode(logo,BitmapScalingMode.HighQuality);DockPanel.SetDock(logo,Dock.Left);banner.Children.Add(logo);banner.Children.Add(header);
        root.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromRgb(163,168,171),Color.FromRgb(102,110,116),90), Child = banner });
        Grid.SetRow(Body, 1); root.Children.Add(Body); Grid.SetRow(Footer, 2); root.Children.Add(Footer); Content = root;
        var cancel = Button("Cancel", () => Close()); cancel.IsCancel = true; Footer.Children.Add(cancel);
        if(scrollWholeWindow)CompactWindowLayout.Attach(this, usePreferredSize: true); else Y2Kable.Layout.LowResolutionWindows.Attach(this,0,0);
    }
    // Dialogs with their own bounded content keep the footer on screen. The common
    // low-resolution handler first limits the outer window to the active monitor.
    protected void SetViewportMinimum(double width, double height)
    {
        void Fit()
        {
            var work = Y2Kable.Layout.LowResolutionWindows.WorkingArea(this);
            MinWidth = Math.Min(width, work.Width);
            MinHeight = Math.Min(height, work.Height);
        }
        Loaded += (_, _) => Fit();
        SizeChanged += (_, _) => { if (IsLoaded && (MinWidth < width || MinHeight < height)) Fit(); };
    }
    protected static Button Button(string label, Action click)
    {
        var button = new Button { Content = label, MinWidth = 88, Height = 32, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(5, 0, 0, 0) };
        button.SetResourceReference(StyleProperty,"AdminSilverButton");
        button.Click += (_, _) => click(); return button;
    }
    protected static TextBox Input() => new() { Background = new SolidColorBrush(Color.FromRgb(32, 37, 42)), Foreground = Brushes.White, CaretBrush = Brushes.White, Padding = new Thickness(8), BorderBrush = Silver };
}

public sealed class DescriptionEditorWindow : MetadataEditorWindow
{
    public TextBox Editor { get; } = Input();
    public string Description => Editor.Text;
    public DescriptionEditorWindow(string title, string description) : base("Edit description", title)
    {
        Editor.Text = description; Editor.AcceptsReturn = true; Editor.TextWrapping = TextWrapping.Wrap; Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Body.Children.Add(Editor);
        Footer.Children.Add(Button("Clear text", () => Editor.Clear()));
        Footer.Children.Add(Button("Save", () => DialogResult = true));
        Loaded += (_, _) => { Editor.Focus(); Editor.CaretIndex = Editor.Text.Length; };
    }
}

public sealed class TagPickerWindow : MetadataEditorWindow
{
    private readonly SortedDictionary<string, bool> _choices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inherited;
    private readonly StackPanel _list = new();
    private readonly WrapPanel _selected = new();
    private readonly TextBox _search = Input();
    private readonly TextBox _newTag = Input();
    private readonly TextBlock _error = new() { Foreground = Brushes.Gold, TextWrapping = TextWrapping.Wrap };
    public string[] SelectedTags => _choices.Where(p => p.Value).Select(p => p.Key).ToArray();
    public TagPickerWindow(string title, IEnumerable<string> bank, IEnumerable<string> selected, IEnumerable<string>? inherited = null)
        : base("Tags", title + " — uncheck or × to remove; inherited tags are marked.", 800, 600)
    {
        _inherited = new(inherited ?? [], StringComparer.OrdinalIgnoreCase);
        var set = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in TagRules.Clean(bank.Concat(set).Concat(_inherited))) _choices[tag] = set.Contains(tag);
        Body.RowDefinitions.Add(new() { Height = GridLength.Auto }); Body.RowDefinitions.Add(new() { Height = GridLength.Auto }); Body.RowDefinitions.Add(new()); Body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _search.ToolTip = "Search tag bank"; _search.TextChanged += (_, _) => RenderBank();
        var searchPanel = new StackPanel(); searchPanel.Children.Add(new TextBlock { Text = "SEARCH TAG BANK", FontSize = 11, Margin = new Thickness(0, 0, 0, 5) }); searchPanel.Children.Add(_search); Body.Children.Add(searchPanel);
        var selectedScroll = new ScrollViewer { Content = _selected, MaxHeight = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 8) }; Grid.SetRow(selectedScroll, 1); Body.Children.Add(selectedScroll);
        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroll, 2); Body.Children.Add(scroll);
        var bottom = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        bottom.Children.Add(new TextBlock { Text = "NEW CUSTOM TAG", FontSize = 11, Margin = new Thickness(0, 0, 0, 5) });
        var create = new DockPanel(); var add = Button("Create tag", AddTag); DockPanel.SetDock(add, Dock.Right); create.Children.Add(add); create.Children.Add(_newTag); bottom.Children.Add(create); bottom.Children.Add(_error);
        bottom.Children.Add(new TextBlock { Text = "guide:* sets the guide color. Kid Mode permissions are separate. Other tags are saved metadata; custom tags do not create new behavior.", FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        Grid.SetRow(bottom, 3); Body.Children.Add(bottom);
        Footer.Children.Add(Button("Save", () => { var error = TagRules.Validate(SelectedTags); if (error is not null) _error.Text = error; else DialogResult = true; }));
        RenderBank(); RenderSelected();
    }
    public void SelectTag(string tag, bool selected)
    {
        if (selected && tag.StartsWith("guide:", StringComparison.OrdinalIgnoreCase))
            foreach (var key in _choices.Keys.Where(k => k.StartsWith("guide:", StringComparison.OrdinalIgnoreCase)).ToArray()) _choices[key] = false;
        _choices[tag] = selected; RenderBank(); RenderSelected();
    }
    private void AddTag()
    {
        var tag = _newTag.Text.Trim();
        if (tag.Length is 0 or > 100 || tag.Any(char.IsControl)) { _error.Text = "Enter a tag from 1–100 characters."; return; }
        _error.Text = ""; _newTag.Clear(); SelectTag(tag, true);
    }
    private void RenderBank()
    {
        _list.Children.Clear();
        foreach (var pair in _choices.Where(p => p.Key.Contains(_search.Text, StringComparison.OrdinalIgnoreCase)))
        {
            var tag = pair.Key;
            var box = new CheckBox { Content = tag + (_inherited.Contains(tag) ? "  (from show)" : ""), IsChecked = pair.Value, Foreground = Brushes.White, Margin = new Thickness(4, 5, 0, 5) };
            box.Click += (_, _) => SelectTag(tag, box.IsChecked == true); _list.Children.Add(box);
        }
    }
    private void RenderSelected()
    {
        _selected.Children.Clear();
        foreach (var tag in SelectedTags) _selected.Children.Add(Button(tag + "  ×", () => SelectTag(tag, false)));
    }
}

public sealed class PlacementPickerWindow : MetadataEditorWindow
{
    private readonly IReadOnlyList<PlacementAnchor> _anchors;
    private readonly ComboBox _show = new() { MinWidth = 180, Foreground = Brushes.Black };
    private readonly ComboBox _season = new() { Width = 120, Foreground = Brushes.Black, Margin = new Thickness(8, 0, 8, 0) };
    private readonly TextBox _search = Input();
    private readonly ListBox _list = new() { Background = Gunmetal, Foreground = Brushes.White, DisplayMemberPath = nameof(PlacementAnchor.Label) };
    public PlacementRule? Placement { get; private set; }
    public PlacementPickerWindow(string title, IReadOnlyList<PlacementAnchor> anchors, PlacementRule? current)
        : base("Place in library", title + " — choose an item, then Before or After.", 900, 540)
    {
        _anchors = anchors; Placement = current; _search.ToolTip = "Search series or episode title";
        Body.RowDefinitions.Add(new() { Height = GridLength.Auto }); Body.RowDefinitions.Add(new());
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(_show, Dock.Left); DockPanel.SetDock(_season, Dock.Left); searchRow.Children.Add(_show); searchRow.Children.Add(_season); searchRow.Children.Add(_search); Body.Children.Add(searchRow);
        Grid.SetRow(_list, 1); Body.Children.Add(_list);
        var itemStyle = new Style(typeof(ListBoxItem)); itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8))); itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(TextBlock));
        presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(8));
        presenter.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        presenter.SetBinding(TextBlock.TextProperty, new Binding("Content.Label") { RelativeSource = RelativeSource.TemplatedParent });
        frame.AppendChild(presenter);
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = frame }));
        var trigger = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true }; trigger.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(170, 25, 35)))); itemStyle.Triggers.Add(trigger); _list.ItemContainerStyle = itemStyle;
        _show.ItemsSource = new[] { "All series" }.Concat(anchors.Select(a => a.ShowTitle).Distinct().Order()).ToArray(); _show.SelectedIndex = 0;
        _season.ItemsSource = new[] { "All seasons" }.Concat(anchors.Where(a => a.Season.HasValue).Select(a => a.Season!.Value).Distinct().Order().Select(n => $"Season {n}")).ToArray(); _season.SelectedIndex = 0;
        _show.SelectionChanged += (_, _) => Filter(); _season.SelectionChanged += (_, _) => Filter(); _search.TextChanged += (_, _) => Filter();
        Footer.Children.Add(Button("Clear place", () => { Placement = null; DialogResult = true; }));
        Footer.Children.Add(Button("Before", () => Choose("Before"))); Footer.Children.Add(Button("After", () => Choose("After"))); Filter();
        _list.SelectedItem = anchors.FirstOrDefault(a => a.Id == current?.AnchorId);
    }
    private void Filter() => _list.ItemsSource = _anchors.Where(a =>
        (_show.SelectedIndex <= 0 || a.ShowTitle == (string?)_show.SelectedItem) &&
        (_season.SelectedIndex <= 0 || $"Season {a.Season}" == (string?)_season.SelectedItem) &&
        a.Label.Contains(_search.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
    private void Choose(string relation)
    {
        if (_list.SelectedItem is not PlacementAnchor anchor) return;
        Placement = new(anchor.Id, relation, anchor.Label, anchor.LibraryRelativePath); DialogResult = true;
    }
}
