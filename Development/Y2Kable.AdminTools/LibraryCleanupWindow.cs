using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Y2Kable.Library;

namespace Y2Kable.AdminTools;

public sealed class CleanupMediaRow(RetainedMedia media)
{
    public bool Selected { get; set; }
    public RetainedMedia Media => media;
    public string Show => media.Show;
    public string Episode => media.Season.HasValue ? $"S{media.Season:00} E{media.Episode:00}" : "Standalone / extra";
    public string Title => media.Title;
    public string Path => media.Path;
}
public sealed class LibraryCleanupWindow : MetadataEditorWindow
{
    private readonly LibraryMaintenance _maintenance = new();
    private readonly ObservableCollection<CleanupMediaRow> _rows = [];
    private readonly DataGrid _grid = new() { AutoGenerateColumns=false, CanUserAddRows=false, HeadersVisibility=DataGridHeadersVisibility.Column, RowHeight=36, Background=new SolidColorBrush(Color.FromRgb(48,54,59)), RowBackground=new SolidColorBrush(Color.FromRgb(52,58,64)), Foreground=Brushes.White };
    private readonly ComboBox _show = new() { MinWidth=180, Foreground=Brushes.Black };
    private readonly ComboBox _season = new() { MinWidth=150, Foreground=Brushes.Black, Margin=new(12,0,0,0) };
    private readonly TextBlock _status = new() { Foreground=Brushes.LightSteelBlue, TextWrapping=TextWrapping.Wrap, Margin=new(0,12,0,0) };
    private bool _busy;
    public LibraryCleanupWindow() : base("Clean up library", "Missing content stays saved until you explicitly choose Forget selected content.", 1080, 720)
    {
        MinWidth=800; MinHeight=540;
        Footer.Children.Clear();
        Body.RowDefinitions.Add(new() {Height=GridLength.Auto}); Body.RowDefinitions.Add(new()); Body.RowDefinitions.Add(new() {Height=GridLength.Auto});
        var filters=new WrapPanel {Margin=new(0,0,0,12)}; filters.Children.Add(_show); filters.Children.Add(_season);
        filters.Children.Add(Button("Select listed",()=>SelectListed(true))); filters.Children.Add(Button("Clear selection",()=>{foreach(var row in _rows) row.Selected=false; _grid.Items.Refresh();}));
        Body.Children.Add(filters);
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header="FORGET", Binding=new Binding("Selected") {Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged}, Width=70 });
        foreach(var (header,path,width) in new[]{("SERIES / MOVIE","Show",220d),("EPISODE","Episode",120d),("TITLE","Title",360d)})
            _grid.Columns.Add(new DataGridTextColumn { Header=header, Binding=new Binding(path), Width=width, IsReadOnly=true });
        _grid.Columns.Add(new DataGridTextColumn {Header="FILE",Binding=new Binding("Path"),Width=350,IsReadOnly=true});
        _grid.ItemsSource=_rows; Grid.SetRow(_grid,1); Body.Children.Add(_grid);
        var headerStyle=new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty,new SolidColorBrush(Color.FromRgb(32,37,42))));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8)));
        _grid.ColumnHeaderStyle=headerStyle;
        _grid.CanUserDeleteRows=false;
        var cellStyle=new Style(typeof(DataGridCell));
        cellStyle.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));
        cellStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,4,8,4)));
        var selected=new Trigger {Property=DataGridCell.IsSelectedProperty,Value=true};
        selected.Setters.Add(new Setter(Control.BackgroundProperty,new SolidColorBrush(Color.FromRgb(23,59,104))));
        selected.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));
        cellStyle.Triggers.Add(selected); _grid.CellStyle=cellStyle;
        Grid.SetRow(_status,2); Body.Children.Add(_status);
        _show.SelectionChanged+=(_,_)=> { _season.ItemsSource=new[]{"All seasons"}.Concat(_rows.Where(r=>Equals(_show.SelectedItem,"All programs")||r.Show==_show.SelectedItem?.ToString()).Select(r=>r.Media.Season?.ToString()??"Standalone / extra").Distinct()); _season.SelectedIndex=0; Filter(); };
        _season.SelectionChanged+=(_,_)=>Filter();
        var cancel=Button("Cancel",()=>Close()); cancel.IsCancel=true; Footer.Children.Add(cancel);
        Footer.Children.Add(Button("Inspect again",()=>_ = InspectAsync()));
        var forget=Button("Forget selected content",()=>_ = ForgetAsync()); forget.Background=new SolidColorBrush(Color.FromRgb(23,59,104)); forget.Foreground=Brushes.White; Footer.Children.Add(forget);
        Loaded+=async(_,_)=>await InspectAsync();
        Closing+=(_,e)=>{if(_busy)e.Cancel=true;}; Closed+=(_,_)=>_maintenance.Dispose();
    }
    private void Filter()
    { CollectionViewSource.GetDefaultView(_rows).Filter=o=>o is CleanupMediaRow r && (Equals(_show.SelectedItem,"All programs")||r.Show==_show.SelectedItem?.ToString()) && (Equals(_season.SelectedItem,"All seasons")||(r.Media.Season?.ToString()??"Standalone / extra")==_season.SelectedItem?.ToString()); }
    private void SelectListed(bool value) { foreach(CleanupMediaRow row in _grid.Items) row.Selected=value; _grid.Items.Refresh(); }
    private void Busy(bool value) { _busy=value; Body.IsEnabled=Footer.IsEnabled=!value; }
    internal void SetRows(IEnumerable<RetainedMedia> rows)
    {
        _rows.Clear(); foreach(var row in rows)_rows.Add(new(row));
        _show.ItemsSource=new[]{"All programs"}.Concat(_rows.Select(r=>r.Show).Distinct()); _show.SelectedIndex=0;
    }
    private async Task InspectAsync()
    {
        if(_busy)return; Busy(true); _status.Text="Checking files and active schedules…";
        try
        {
            var result=await Task.Run(async()=>{await _maintenance.ReconcileAsync(true); return _maintenance.Missing();});
            SetRows(result);
            _status.Text=$"{_rows.Count} missing files kept for later. Filter by series/season, or check individual entries. Existing and deliberately unchecked files are not cleanup candidates. Forgetting removes Y2Kable records and channel entries, not video files. Tunarr's internal trash cache is not emptied.";
            if(_maintenance.Load().Channels.Values.Any(c=>c.NeedsReview))_status.Text+=" Some channels changed after content went missing; restore their content through the program editor rather than overwriting newer schedules.";
        }
        catch(Exception ex) { _status.Text=ex.Message; }
        finally{Busy(false);}
    }
    private async Task ForgetAsync()
    {
        if(_busy)return; _grid.CommitEdit(DataGridEditingUnit.Cell,true); _grid.CommitEdit(DataGridEditingUnit.Row,true);
        var selected=_rows.Where(r=>r.Selected).Select(r=>r.Media).ToArray();
        if(selected.Length==0){_status.Text="Check the missing content you want to forget.";return;}
        var names=string.Join("\n",selected.GroupBy(r=>r.Show).Select(g=>$"{g.Key}: {g.Count()} file(s)"));
        if(MessageBox.Show(this,$"Forget {selected.Length} selected missing files across {selected.SelectMany(r=>r.Channels).Distinct().Count()} channel(s)?\n\n{names}\n\nTheir saved setup will be removed. No video files will be deleted. Content you keep for later is untouched. Recoverable administrative backups are retained.","Confirm permanent forgetting",MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
        Busy(true);
        try { await Task.Run(()=>_maintenance.ForgetAsync(selected)); Busy(false); await InspectAsync(); _status.Text="Selected content forgotten. Videos were not deleted; other missing content remains kept for later."; }
        catch(Exception ex){_status.Text="Cleanup did not finish: "+ex.Message;}
        finally{Busy(false);}
    }
}
