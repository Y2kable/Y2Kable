using System.Text.Json.Nodes;
using Y2Kable.Core;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Y2Kable.AdminTools;

public sealed class ChannelEditorWindow : MetadataEditorWindow
{
    public TextBox NameEditor { get; } = Input();
    public TextBox NumberEditor { get; } = Input();
    public TextBox LogoEditor { get; } = Input();
    public CheckBox HideBox { get; } = new() { Content = "Hide channel", Foreground = Brushes.White, Margin = new(0, 12, 0, 8) };
    public CheckBox KidsBox { get; } = new() { Content = "Hide during Kid Mode", Foreground = Brushes.White, Margin = new(0, 0, 0, 12) };
    public ComboBox ClonePicker { get; } = new() { MinWidth=200, MaxWidth=420, Margin=new(10,0,0,0), VerticalContentAlignment=VerticalAlignment.Center, Visibility=Visibility.Collapsed };
    public ChannelCloneTemplate? CloneTemplate { get; private set; }
    public bool ChannelDeleted { get; private set; }
    internal Func<string?>? CustomChannelPicker {get;set;}
    internal Func<string, bool>? ConfirmDelete { get; set; }
    public ChannelEditorWindow(ChannelManagerService service, JsonObject original, bool isNew, bool kids,bool import=false)
        : base(isNew ? "Add channel" : "Edit channel", "Channel identity, programming and appearance", 760, 790)
    {
        NameEditor.Text = original["name"]?.GetValue<string>() ?? "";
        NumberEditor.Text = original["number"]?.ToString() ?? "";
        LogoEditor.Text = original["icon"]?["path"]?.GetValue<string>() ?? "";
        HideBox.IsChecked = original["stealth"]?.GetValue<bool>() ?? false;
        KidsBox.IsChecked = kids;
        var panel = new StackPanel();
        var newHint = new TextBlock { Text = "Starts empty using your existing streaming profile. Use Edit Programs afterward to add shows.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
        var branding = new ChannelBugEditor(service.Branding, original["id"]!.GetValue<string>());
        var baseBranding=service.Branding.Load(original["id"]!.ToString());
        var musicEditor=new MusicChannelEditor(baseBranding?.Music,service.Branding,NameEditor.Text);
        var iptvEditor=new IptvChannelEditor(baseBranding?.Iptv);

        var weatherEditor=new WeatherChannelEditor(baseBranding?.Weather);
        if(baseBranding?.Archive is not null)musicEditor.SelectArchive();
        if(baseBranding?.Weather is not null)musicEditor.SelectWeather();
        if(baseBranding?.Iptv is not null)musicEditor.SelectIptv();
        var brandingHost = new ContentControl { Content=branding };
        void UpdateType(){weatherEditor.Visibility=musicEditor.IsWeather?Visibility.Visible:Visibility.Collapsed;iptvEditor.Visibility=musicEditor.IsIptv?Visibility.Visible:Visibility.Collapsed;brandingHost.Visibility=musicEditor.IsMusic?Visibility.Collapsed:Visibility.Visible;newHint.Visibility=musicEditor.IsMusic||musicEditor.IsIptv||musicEditor.IsWeather?Visibility.Collapsed:Visibility.Visible;}
        musicEditor.TypeChanged+=(_,_)=>UpdateType();NameEditor.TextChanged+=(_,_)=>musicEditor.SetChannelName(NameEditor.Text);UpdateType();
        var error = new TextBlock { Foreground = Brushes.Gold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
        var busy = false;
        CustomChannelSelection? imported=null;
        bool selectingPackage=false;
        if(isNew){musicEditor.AllowCustomImport();musicEditor.TypeChanged+=async(_,_)=>{
            if(selectingPackage)return;
            if(!musicEditor.IsImport){if(imported is not null){imported=null;branding=new ChannelBugEditor(service.Branding,original["id"]!.ToString());brandingHost.Content=branding;baseBranding=null;newHint.Text="Starts empty using your existing streaming profile. Use Edit Programs afterward to add shows.";}return;}
            var picker=new Microsoft.Win32.OpenFolderDialog{Title="Import Custom Channel",InitialDirectory=System.IO.Path.Combine(service.SharingRoot,"Custom Channels")};
            var folder=CustomChannelPicker is not null?CustomChannelPicker():picker.ShowDialog(this)==true?picker.FolderName:null;
            if(folder is null){musicEditor.SelectLibrary();return;}
            selectingPackage=true;busy=true;Footer.IsEnabled=Body.IsEnabled=false;
            try{
                imported=await service.PrepareCustomChannelAsync(folder);CloneTemplate=null;
                var package=imported.Package;
                NameEditor.Text=package.Name;NumberEditor.Text=imported.SuggestedNumber.ToString();HideBox.IsChecked=package.Hidden;KidsBox.IsChecked=package.HideDuringKidMode;
                baseBranding=package.Branding;
                var previewStore=new ChannelBrandingStore(imported.Folder);
                var preview=baseBranding with{DefaultAsset=baseBranding.DefaultAsset is {} asset&&System.IO.File.Exists(previewStore.Images.PathFor(asset))?asset:null,Scheduled=baseBranding.Scheduled.Select(b=>b.Asset is {} image&&System.IO.File.Exists(previewStore.Images.PathFor(image))?b:b with{Id=b.Key,Asset=null}).ToArray()};
                branding=new ChannelBugEditor(previewStore,original["id"]!.ToString(),preview){IsEnabled=false};brandingHost.Content=branding;
                musicEditor.Load(baseBranding.Music);iptvEditor.Load(null);weatherEditor.Load(baseBranding.Weather);
                if(baseBranding.Archive is not null)musicEditor.SelectArchive();else if(baseBranding.Weather is not null)musicEditor.SelectWeather();else if(baseBranding.Music is null)musicEditor.SelectLibrary();
                newHint.Text="Review the name and channel number, then select Add channel. "+string.Join(" ",package.Notes);error.Text="";UpdateType();
            }catch(Exception ex){imported=null;musicEditor.SelectLibrary();error.Text=ex.Message;}
            finally{selectingPackage=false;busy=false;Footer.IsEnabled=Body.IsEnabled=true;}
        };}
        if(import)Loaded+=(_,_)=>musicEditor.SelectImport();
        if(isNew)
        {
            var cloneLine=new DockPanel {Margin=new(0,0,0,8)};
            var choose=Button("Clone channel…",()=>{}); choose.Margin=new(0); DockPanel.SetDock(choose,Dock.Left);
            cloneLine.Children.Add(choose);cloneLine.Children.Add(ClonePicker);panel.Children.Add(cloneLine);
            choose.Click+=async(_,_)=>
            {
                if(busy)return; busy=true;choose.IsEnabled=false;
                try { ClonePicker.ItemsSource=await service.CloneChoicesAsync();ClonePicker.Visibility=Visibility.Visible;ClonePicker.IsDropDownOpen=true;error.Text=""; }
                catch(Exception ex){error.Text=ex.Message;}
                finally{busy=false;choose.IsEnabled=true;}
            };
            ClonePicker.SelectionChanged+=async(_,_)=>
            {
                if(ClonePicker.SelectedItem is not ChannelChoice choice || choice.Id is null)return;
                busy=true;Footer.IsEnabled=Body.IsEnabled=false;
                try
                {
                    var selected=await service.PrepareCloneAsync(choice.Id);
                    imported=null;CloneTemplate=selected;
                    NameEditor.Text=selected.NewChannel["name"]!.ToString();NumberEditor.Text=selected.NewChannel["number"]!.ToString();
                    LogoEditor.Text=selected.NewChannel["icon"]?["path"]?.ToString()??"";
                    HideBox.IsChecked=selected.NewChannel["stealth"]?.GetValue<bool>()??false;KidsBox.IsChecked=selected.KidMode;
                    branding=new ChannelBugEditor(service.Branding,original["id"]!.ToString(),selected.Branding);
                    baseBranding=selected.Branding;brandingHost.Content=branding;musicEditor.Load(selected.Branding?.Music);iptvEditor.Load(selected.Branding?.Iptv);if(selected.Branding?.Iptv is not null)musicEditor.SelectIptv();if(selected.Branding?.Archive is not null)musicEditor.SelectArchive();weatherEditor.Load(selected.Branding?.Weather);if(selected.Branding?.Weather is not null)musicEditor.SelectWeather();UpdateType();
                    newHint.Text="Copies this channel’s programming and settings when you click Add channel. You can change the details below. Afterward, the channels are independent.";
                    error.Text="";
                }
                catch(Exception ex){error.Text=ex.Message;}
                finally{busy=false;Footer.IsEnabled=Body.IsEnabled=true;}
            };
        }
        void Field(string label, Control input) { panel.Children.Add(new TextBlock { Text = label, Margin = new(0, 8, 0, 5) }); panel.Children.Add(input); }
        Field("CHANNEL NAME", NameEditor); Field("CHANNEL NUMBER", NumberEditor);
        panel.Children.Add(musicEditor);panel.Children.Add(iptvEditor);panel.Children.Add(weatherEditor);
        panel.Children.Add(HideBox); panel.Children.Add(KidsBox);
        panel.Children.Add(new TextBlock { Text = "Hide uses Tunarr Stealth Mode; it does not delete the channel or prevent direct streaming. Hide during Kid Mode is enforced by Y2Kable clients using the household policy.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSteelBlue });
        if (isNew) panel.Children.Add(newHint);
        panel.Children.Add(brandingHost);
        panel.Children.Add(error);
        Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var save = Button(isNew ? "Add channel" : "Save changes", () => { });
        save.Background = new SolidColorBrush(Color.FromRgb(23, 59, 104)); save.Foreground = Brushes.White; save.IsDefault = true;
        var saving = new ProgressBar { Height=5, Visibility=Visibility.Collapsed };
        panel.Children.Add(saving);
        CompactWindowLayout.PinActivity(this,saving);
        save.Click += async (_, _) =>
        {
            if (busy) return;
            if (!int.TryParse(NumberEditor.Text, out var number)) { error.Text = "Enter a whole channel number."; return; }
            busy = true; Footer.IsEnabled = Body.IsEnabled = false;
            try
            {
                saving.Visibility=Visibility.Visible;
                saving.IsIndeterminate=true;
                error.Text="Saving channel…";
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                var musicDraft=musicEditor.Draft();
                var prepared=musicDraft is not null
                    ? (baseBranding??new ChannelBranding("",TimeZoneInfo.Local.Id,null,[])) with{Music=musicDraft,Iptv=null,Weather=null,Archive=null}
                    : (await branding.PrepareDraftAsync()) with{Music=null,Archive=musicEditor.IsArchive?(baseBranding?.Archive??new ArchiveChannel([])):null,Iptv=musicEditor.IsIptv?iptvEditor.Draft():null,Weather=musicEditor.IsWeather?weatherEditor.Draft():null};
                var draft=new ChannelEditDraft(NameEditor.Text, number, LogoEditor.Text, HideBox.IsChecked == true, KidsBox.IsChecked == true,
                    prepared, branding.ExpectedRevision);
                if(imported is {} package)await Task.Run(()=>service.ImportCustomChannelAsync(package,draft));
                else if(CloneTemplate is {} clone)await Task.Run(()=>service.CloneAsync(clone,draft));
                else await Task.Run(()=>service.SaveAsync(original,draft,isNew,kids));
                busy = false; DialogResult = true;
            }
            catch (Exception ex) { error.Text = ex.Message; }
            finally { saving.IsIndeterminate=false; saving.Visibility=Visibility.Collapsed; busy = false; Footer.IsEnabled = Body.IsEnabled = true; }
        };
        Footer.Children.Add(save);
        if (!isNew)
        {
            var delete = Button("Delete Channel", () => { });
            delete.Background = new SolidColorBrush(Color.FromRgb(153, 42, 42));
            delete.Foreground = Brushes.White;
            delete.HorizontalAlignment = HorizontalAlignment.Left;
            delete.Margin = new Thickness(0, 24, 0, 0);
            delete.Click += async (_, _) =>
            {
                if (busy) return;
                const string message = "Would you also like to remove all content associated with this channel?\n\nSelecting No will retain the content for future use or reassignment.";
                var choice = ConfirmDelete is null
                    ? MessageBox.Show(this, message, "Delete Channel", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No)
                    : ConfirmDelete(message) ? MessageBoxResult.No : MessageBoxResult.Cancel;
                if (choice is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;
                busy = true; Footer.IsEnabled = Body.IsEnabled = false;
                try
                {
                    error.Text = "Deleting channel…";
                    await Task.Run(() => service.DeleteAsync(original, baseBranding?.Revision, kids, choice == MessageBoxResult.Yes));
                    ChannelDeleted = true;
                    busy = false; DialogResult = true;
                }
                catch (Exception ex) { error.Text = ex.Message; }
                finally { busy = false; Footer.IsEnabled = Body.IsEnabled = true; }
            };
            panel.Children.Add(delete);
        }
        Closing += (_, e) => { if (busy) e.Cancel = true; };
    }
}

public sealed class ChannelProgramsWindow : MetadataEditorWindow
{
    private string _sortField = "Name";
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;
    private void ApplyProgramSort()
    {
        if (Programs.ItemsSource is not ListCollectionView view) return;
        static bool IsOther(ChannelProgramRow row) => row.Edit is null && row.Frequency == "" && row.Name == "Other channel entries";
        string Value(ChannelProgramRow row) => _sortField switch { "Frequency" => row.Frequency, "Detail" => row.Detail, _ => row.Name };
        view.CustomSort = System.Collections.Generic.Comparer<ChannelProgramRow>.Create((a, b) =>
        {
            var group = IsOther(a).CompareTo(IsOther(b));
            if (group != 0) return group;
            var order = StringComparer.CurrentCultureIgnoreCase.Compare(Value(a), Value(b));
            return _sortDirection == ListSortDirection.Ascending ? order : -order;
        });
    }
    public DataGrid Programs { get; } = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, RowHeight = 48, Background = new SolidColorBrush(Color.FromRgb(48, 54, 59)), Foreground = Brushes.White, RowBackground = new SolidColorBrush(Color.FromRgb(52, 58, 64)), AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(48, 54, 59)) };
    public ChannelProgramsWindow(string name, Func<Task<IReadOnlyList<ChannelProgramRow>>> load, Action add, Action<ChannelProgramRow>? edit = null, Func<Task>? addAsync=null)
        : base("Edit programs", name + " · open a show to change its channels and Frequency/priority", 920, 620)
    {
        Programs.HeadersVisibility = DataGridHeadersVisibility.Column;
        Programs.ColumnHeaderHeight = 32;
        Programs.HorizontalGridLinesBrush = Programs.VerticalGridLinesBrush = new SolidColorBrush(Color.FromRgb(80,88,94));
        var header = new Style(typeof(DataGridColumnHeader));
        header.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(32,37,42))));
        header.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        header.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8)));
        Programs.ColumnHeaderStyle = header;
        var cell = new Style(typeof(DataGridCell));
        cell.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        var selected = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(23,59,104))));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White)); cell.Triggers.Add(selected);
        Programs.CellStyle = cell;
        Programs.Columns.Add(new DataGridTextColumn { Header = "PROGRAM", Binding = new Binding("DisplayName"), Width = new(1, DataGridLengthUnitType.Star), MinWidth = 230 });
        Programs.Columns.Add(new DataGridTextColumn { Header = "FREQUENCY / PRIORITY", Binding = new Binding("Frequency"), Width = 180 });
        Programs.Columns.Add(new DataGridTextColumn { Header = "STATUS", Binding = new Binding("Detail"), Width = new(1, DataGridLengthUnitType.Star), MinWidth = 260 });
        Programs.Sorting += (_, e) =>
        {
            e.Handled = true;
            _sortField = ((Binding)((DataGridTextColumn)e.Column).Binding).Path.Path;
            _sortDirection = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            foreach (var column in Programs.Columns) column.SortDirection = null;
            e.Column.SortDirection = _sortDirection;
            ApplyProgramSort();
        };
        Body.RowDefinitions.Add(new()); Body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Body.Children.Add(Programs);
        var status = new TextBlock { Text = "Loading channel programs…", TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0), Foreground = Brushes.LightSteelBlue }; Grid.SetRow(status, 1); Body.Children.Add(status);
        async Task Refresh()
        {
            try { Programs.ItemsSource = new ListCollectionView((await load()).ToList()); ApplyProgramSort(); status.Text = Programs.Items.OfType<ChannelProgramRow>().Any(p=>p.LinkedProgram!=null)
                ? "Open a linked Program to change its frequency here. Edit episodes on the source channel."
                : "Select a program, then Edit Program (or double-click). Remove a channel assignment in that editor to remove the show from this channel."; }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        async void Edit()
        {
            if (Programs.SelectedItem is not ChannelProgramRow row) return;
            if(edit is not null){edit(row);await Refresh();return;}
            if (row.Edit is null) { status.Text = row.Detail; return; }
            var editor = new ProgramAdderWindow(row.Edit) { Owner = this };
            if (editor.ShowDialog() == true) await Refresh();
        }
        Footer.Children.Add(Button("Add a program", async () => { if(addAsync!=null)await addAsync();else add();await Refresh(); }));
        Footer.Children.Add(Button("Edit program", Edit));
        Programs.MouseDoubleClick += (_, _) => Edit();
        Loaded += async (_, _) => await Refresh();
    }
}
