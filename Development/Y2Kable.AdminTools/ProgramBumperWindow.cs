using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal sealed record ProgramBumperChoice(string? NetworkKey, NetworkBumper? Video, string? Pending, bool PlayAll = false)
{
    internal bool IsRemote => Video?.ArchiveSource is not null || (Pending is not null &&
        Uri.TryCreate(Pending, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");
    internal string Title => Pending is null ? Video?.Title ?? "No bumper"
        : IsRemote ? Uri.UnescapeDataString(new Uri(Pending).Segments.Last().TrimEnd('/')) : Path.GetFileName(Pending);
}

internal sealed class ProgramBumperWindow : MetadataEditorWindow
{
    // Distinct rows let a clip appear in more than one position in a sequence.
    private sealed class BumperRow(ProgramBumperChoice choice)
    {
        internal ProgramBumperChoice Choice => choice;
        public string Title => choice.Title;
        public string Source => choice.IsRemote ? "Internet Archive" : "Local";
        public string Duration => choice.Video is { } video
            ? TimeSpan.FromMilliseconds(video.DurationMs).ToString(video.DurationMs >= 3600000 ? @"h\:mm\:ss" : @"m\:ss")
            : "—";
    }

    private sealed class Scope(string? key, string name)
    {
        internal string? Key => key;
        internal ObservableCollection<BumperRow> Clips { get; } = [];
        internal bool PlayAll { get; set; }
        public override string ToString() => name;
    }

    private readonly List<Scope> scopes = [new(null, "Whole channel (not tied to a specific block)")];
    private readonly ComboBox scopePicker = new() { Padding = new Thickness(7,4,7,4), MinWidth = 140 };
    private readonly RadioButton random = Mode("Play one randomly selected bumper");
    private readonly RadioButton ordered = Mode("Play all bumpers in order");
    private readonly DataGrid table = new()
    {
        HeadersVisibility = DataGridHeadersVisibility.Column, IsReadOnly = true, AutoGenerateColumns = false,
        SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow,
        CanUserAddRows = false, CanUserDeleteRows = false, CanUserResizeRows = false,
        CanUserSortColumns = false, CanUserReorderColumns = false, RowHeight = 30,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly TextBlock hint = new() { Foreground = Silver, Margin = new Thickness(0,4,0,8), TextWrapping = TextWrapping.Wrap };
    private readonly Button remove;
    private Scope Current => (Scope)scopePicker.SelectedItem;

    // No modifications reach the Program until Use These Choices is clicked.
    internal List<ProgramBumperChoice> Choices => scopes.SelectMany(scope => scope.Clips
        .Select(row => row.Choice with { PlayAll = scope.PlayAll })).ToList();

    internal ProgramBumperWindow(ChannelAssignmentRow row, ChannelBrandingStore store)
        : base("Pre-show bumpers", row.ChannelLabel, 740, 560, false)
    {
        SetViewportMinimum(560, 430);
        Body.Margin = new Thickness(18,12,18,0);
        Footer.Margin = new Thickness(16,10,16,12);
        var accept = Button("Use These Choices", () => DialogResult = true);
        accept.SetResourceReference(StyleProperty, "AdminBlueButton");
        Footer.Children.Add(accept);

        foreach (var block in store.Load(row.ChannelId)?.Scheduled ?? [])
            scopes.Add(new Scope(block.Key, string.IsNullOrWhiteSpace(block.Name) ? "Programming block " + block.Blocks : block.Name));
        foreach (var choice in row.BumperChoices)
        {
            var scope = scopes.FirstOrDefault(s => s.Key == choice.NetworkKey);
            if (scope is null)
            {
                scope = new Scope(choice.NetworkKey, "Unavailable block — retained until removed");
                scopes.Add(scope);
            }
            scope.Clips.Add(new BumperRow(choice));
            scope.PlayAll = choice.PlayAll;
        }

        var top = new StackPanel();
        top.Children.Add(new TextBlock
        {
            Text = "Bumpers play after commercials, right before this program. Save the program to apply.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8)
        });
        var selector = new DockPanel();
        selector.Children.Add(new TextBlock { Text = "Apply to", VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,10,0) });
        scopePicker.ItemsSource = scopes;
        selector.Children.Add(scopePicker);
        top.Children.Add(selector);
        var modes = new WrapPanel { Margin = new Thickness(0,10,0,8) };
        modes.Children.Add(random);
        modes.Children.Add(ordered);
        top.Children.Add(modes);

        AddColumn("Bumper", nameof(BumperRow.Title), new DataGridLength(1, DataGridLengthUnitType.Star));
        AddColumn("Source", nameof(BumperRow.Source), new DataGridLength(134));
        AddColumn("Duration", nameof(BumperRow.Duration), new DataGridLength(88));
        table.PreviewMouseLeftButtonDown += BeginDrag;
        table.PreviewMouseMove += Drag;
        table.PreviewMouseLeftButtonUp += (_, _) => EndDrag();
        table.LostMouseCapture += (_, _) => { dragging = null; table.Cursor = null; };

        var actions = new WrapPanel { Margin = new Thickness(-5,0,0,0) };
        actions.Children.Add(Button("Add Local File...", ChooseLocal));
        actions.Children.Add(Button("Add Internet Archive Link...", ChooseRemote));
        remove = Button("Remove Selected", RemoveSelected);
        remove.IsEnabled = false;
        actions.Children.Add(remove);
        table.SelectionChanged += (_, _) => remove.IsEnabled = table.SelectedIndex >= 0;
        var bottom = new StackPanel();
        bottom.Children.Add(hint);
        bottom.Children.Add(actions);
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Body.RowDefinitions.Add(new RowDefinition());
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(table, 1);
        Grid.SetRow(bottom, 2);
        Body.Children.Add(top);
        Body.Children.Add(table);
        Body.Children.Add(bottom);

        random.Checked += (_, _) => Current.PlayAll = false;
        ordered.Checked += (_, _) => Current.PlayAll = true;
        scopePicker.SelectionChanged += (_, _) =>
        {
            table.ItemsSource = Current.Clips;
            (Current.PlayAll ? ordered : random).IsChecked = true;
            UpdateHint();
        };
        scopePicker.SelectedIndex = 0;
    }

    private static RadioButton Mode(string label) => new()
    {
        Content = label, GroupName = "BumperMode", Foreground = Brushes.White,
        VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,16,0)
    };

    private void AddColumn(string header, string path, DataGridLength width)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(8,0,8,0)));
        style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(path)));
        table.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = width, ElementStyle = style });
    }

    private void UpdateHint()
    {
        hint.Text = Current.Clips.Count == 0
            ? Current.Key is null ? "No default bumpers. A block can have its own list." : "This block uses the whole-channel default."
            : Current.Key is null ? "Drag rows to reorder. A block with its own list overrides this default."
            : "Drag rows to reorder. Remove all rows to use the whole-channel default.";
    }

    private void ChooseLocal()
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose pre-show bumper", CheckFileExists = true, Multiselect = true,
            Filter = "Video files|" + string.Join(";", NetworkBumperAssets.Extensions.Select(x => "*" + x))
        };
        if (picker.ShowDialog(this) == true)
            foreach (var path in picker.FileNames) Append(path);
    }

    private void ChooseRemote()
    {
        var dialog = new ArchiveAddressWindow(true, "") { Owner = this };
        if (dialog.ShowDialog() == true) Append(dialog.Address);
    }

    private void Append(string path)
    {
        var clip = new BumperRow(new(Current.Key, null, path));
        Current.Clips.Add(clip);
        table.SelectedItem = clip;
        table.ScrollIntoView(clip);
        UpdateHint();
    }

    private void RemoveSelected()
    {
        int index = table.SelectedIndex;
        if (index < 0) return;
        Current.Clips.RemoveAt(index);
        table.SelectedIndex = Math.Min(index, Current.Clips.Count - 1);
        UpdateHint();
    }

    private BumperRow? dragging;
    private Point anchor;
    private DataGridRow? RowAt(Point point) => table.InputHitTest(point) is DependencyObject hit
        ? ItemsControl.ContainerFromElement(table, hit) as DataGridRow : null;

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        anchor = e.GetPosition(table);
        if (RowAt(anchor)?.Item is not BumperRow clip) return;
        table.Focus();
        table.SelectedItem = clip;
        if (table.CaptureMouse()) dragging = clip;
        e.Handled = true;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (dragging is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        var point = e.GetPosition(table);
        if (table.Cursor is null && Math.Abs(point.Y - anchor.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        table.Cursor = Cursors.SizeNS;
        MoveTo(point);
        e.Handled = true;
    }

    private void MoveTo(Point point)
    {
        if (dragging is not { } clip) return;
        int from = Current.Clips.IndexOf(clip);
        if (from < 0) return;
        int to = RowAt(point)?.GetIndex() ??
            (point.Y >= table.ActualHeight ? from + 1 : point.Y <= 0 ? from - 1 : from);
        if (to == from || to < 0 || to >= Current.Clips.Count) return;
        Current.Clips.Move(from, to);
        table.SelectedItem = clip;
        table.ScrollIntoView(clip);
    }

    private void EndDrag()
    {
        if (dragging is not null) table.ReleaseMouseCapture();
    }
}

public partial class ProgramAdderWindow
{
    private void ChooseProgramBumper_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning || (sender as FrameworkElement)?.DataContext is not ChannelAssignmentRow row)return;
        var dialog=new ProgramBumperWindow(row,_archiveContext?.Store??new ChannelBrandingStore()){Owner=DialogHost};
        if(dialog.ShowDialog()==true){row.BumperChoices=dialog.Choices;row.BumpersChanged();}
    }
    private async Task PrepareProgramBumpersAsync(CancellationToken token)
    {
        var service=new NetworkBumperService(_archiveContext?.Store??new ChannelBrandingStore());
        foreach(var row in _channelRows)for(int i=0;i<row.BumperChoices.Count;i++) {
            var choice=row.BumperChoices[i];if(choice.Pending is null)continue;
            SetStatus("Checking pre-show bumper: "+choice.Title,NormalBrush);
            var video=await service.PrepareAsync(choice.Pending,token);
            row.BumperChoices[i]=choice with{Video=video,Pending=null};row.BumpersChanged();
        }
    }
}
