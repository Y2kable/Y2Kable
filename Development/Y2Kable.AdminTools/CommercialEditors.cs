using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal static class CommercialUi
{
    public static Brush Dark => new SolidColorBrush(Color.FromRgb(32,37,42));
    public static Button Button(string title,Action action)
    {
        var b=new Button{Content=title,Padding=new(12,7,12,7),Margin=new(0,0,8,6)};
        b.SetResourceReference(FrameworkElement.StyleProperty,"AdminSilverButton");
        b.Click+=(_,_)=>action();return b;
    }
    public static DataGrid Table(params (string Name,string Property,double Width)[] columns)=>Configure(new DataGrid(),columns);
    internal static CommercialFileTable FileTable(params (string Name,string Property,double Width)[] columns)=>Configure(new CommercialFileTable(),columns);
    internal static void SetFillerRows(DataGrid table,CommercialFileEditor.FileRow[] rows)
    {
        if(!rows.Any(r=>r.InheritedFromGeneral)){table.ItemsSource=rows;return;}

        // Keep a flat, virtualized view. Native WPF groups make restoring large
        // selections expensive. The divider belongs to the first visible inherited row.
        var view=new ListCollectionView(rows);
        var section=new System.ComponentModel.SortDescription(nameof(CommercialFileEditor.FileRow.InheritedFromGeneral),
            System.ComponentModel.ListSortDirection.Ascending);
        table.ItemsSource=view;
        using(view.DeferRefresh())
        {
            view.SortDescriptions.Add(section);
            view.SortDescriptions.Add(new(nameof(CommercialFileEditor.FileRow.Title),System.ComponentModel.ListSortDirection.Ascending));
        }
        CommercialFileEditor.FileRow? first=null;
        void PositionDivider()
        {
            var next=view.Cast<CommercialFileEditor.FileRow>().FirstOrDefault(r=>r.InheritedFromGeneral);
            if(ReferenceEquals(next,first))return;
            first?.SetDivider(false);
            next?.SetDivider(true);
            first=next;
        }
        ((System.Collections.Specialized.INotifyCollectionChanged)view).CollectionChanged+=(_,_)=>PositionDivider();
        PositionDivider();
        if(table.RowStyle.Triggers.OfType<DataTrigger>().Any(t=>t.Binding is Binding b && b.Path.Path==nameof(CommercialFileEditor.FileRow.ShowGeneralDivider)))return;
        var style=new Style(typeof(DataGridRow),table.RowStyle);
        var trigger=new DataTrigger{Binding=new Binding(nameof(CommercialFileEditor.FileRow.ShowGeneralDivider)),Value=true};
        trigger.Setters.Add(new Setter(Control.TemplateProperty,table.FindResource("FillerDividerRow")));
        style.Triggers.Add(trigger);
        table.RowStyle=style;
        table.MinRowHeight=Math.Max(32,table.MinRowHeight);
        table.RowHeight=double.NaN;
        table.Sorting+=SortFillerRows;
    }
    static void SortFillerRows(object sender, DataGridSortingEventArgs e)
    {
        var table=(DataGrid)sender;
        if(table.ItemsSource is not ListCollectionView current || current.SortDescriptions.Count==0 ||
            current.SortDescriptions[0].PropertyName!=nameof(CommercialFileEditor.FileRow.InheritedFromGeneral))return;
        var section=current.SortDescriptions[0];
        e.Handled=true;
        var column=e.Column;
        if(string.IsNullOrEmpty(column.SortMemberPath))return;
        var direction=column.SortDirection==System.ComponentModel.ListSortDirection.Ascending
            ?System.ComponentModel.ListSortDirection.Descending:System.ComponentModel.ListSortDirection.Ascending;
        using(current.DeferRefresh())
        {
            if((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift)==0)
            {
                current.SortDescriptions.Clear();
                current.SortDescriptions.Add(section);
                foreach(var c in table.Columns)c.SortDirection=null;
            }
            var sorts=current.SortDescriptions;
            var previous=sorts.FirstOrDefault(s=>s.PropertyName==column.SortMemberPath);
            var index=sorts.IndexOf(previous);
            var sort=new System.ComponentModel.SortDescription(column.SortMemberPath,direction);
            if(index>=1)sorts[index]=sort;else sorts.Add(sort);
            column.SortDirection=direction;
        }
    }
    static T Configure<T>(T table,(string Name,string Property,double Width)[] columns) where T:DataGrid
    {
        table.MinHeight=150;table.AutoGenerateColumns=false;table.IsReadOnly=true;table.CanUserAddRows=false;table.SelectionMode=DataGridSelectionMode.Extended;
        table.SelectionUnit=DataGridSelectionUnit.FullRow;table.HeadersVisibility=DataGridHeadersVisibility.Column;table.RowHeight=32;
        table.Background=Dark;table.Foreground=Brushes.White;table.RowBackground=new SolidColorBrush(Color.FromRgb(52,58,64));
        table.AlternatingRowBackground=new SolidColorBrush(Color.FromRgb(48,54,59));table.GridLinesVisibility=DataGridGridLinesVisibility.Horizontal;
        table.HorizontalGridLinesBrush=Brushes.DimGray;
        var header=new Style(typeof(DataGridColumnHeader));header.Setters.Add(new Setter(Control.BackgroundProperty,Dark));
        header.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));header.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8)));table.ColumnHeaderStyle=header;
        var rowStyle=new Style(typeof(DataGridRow));rowStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Path")));table.RowStyle=rowStyle;
        foreach(var c in columns)table.Columns.Add(new DataGridTextColumn{Header=c.Name,Binding=new Binding(c.Property),MinWidth=c.Width<0?140:Math.Min(c.Width,100),Width=new DataGridLength(c.Width<0?2:Math.Max(1,c.Width/100),DataGridLengthUnitType.Star)});
        return table;
    }
}

// Both editing contexts use this exact control and scanner. It only edits references.
public sealed class CommercialFileEditor : UserControl
{
    internal readonly CommercialFileTable Table=CommercialUi.FileTable(("FILLER","Title",220),("SOURCE","Source",120),("LENGTH","Length",80),("VIDEO / AUDIO","Format",125),("STATUS","Status",190),("FILE","Path",-1));
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,0),Foreground=Brushes.LightSteelBlue};
    readonly WrapPanel actions=new();
    readonly TextBox search=new(){Width=180,Padding=new(5),Margin=new(0,0,8,6),ToolTip="Search titles and file paths",Background=CommercialUi.Dark,Foreground=Brushes.White,CaretBrush=Brushes.White};
    readonly Func<CommercialLibrary> get;
    readonly Action<CommercialLibrary> set;
    readonly Func<IEnumerable<FileRow>> rows;
    readonly Action<string[]> add,remove;
    CancellationTokenSource? scanCancellation;
    CancellationTokenSource? availabilityCancellation;
    FileRow[] currentRows=[];
    (FileRow[] Rows,CancellationTokenSource Cancellation)? pendingAvailability;
    bool checkingAvailability;
    bool refreshingSelection;
    internal event Action? SelectionUpdated;
    readonly Button cancel=CommercialUi.Button("Cancel scan",()=>{});
    public void Cancel()=>scanCancellation?.Cancel();
    public bool IsBusy{get;private set;}
    public bool Editable{get;set;}=true;
    public CommercialFileEditor(Func<CommercialLibrary> get,Action<CommercialLibrary> set,Func<IEnumerable<FileRow>> rows,Action<string[]> add,Action<string[]> remove,Action<string[]>? restore=null)
    {
        this.get=get;this.set=set;this.rows=rows;this.add=add;this.remove=remove;
        Table.RowHeight=double.NaN;
        Table.MinRowHeight=32;
        var titleColumn=(DataGridTextColumn)Table.Columns[0];
        var titleStyle=new Style(typeof(TextBlock),titleColumn.ElementStyle);
        var importedTitle=new DataTrigger{Binding=new Binding(nameof(FileRow.IsImported)),Value=true};
        importedTitle.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        titleStyle.Triggers.Add(importedTitle);
        titleColumn.ElementStyle=titleStyle;
        Table.EnableRowVirtualization=true;
        VirtualizingPanel.SetVirtualizationMode(Table,VirtualizationMode.Recycling);
        Table.SelectionChanged+=(_,_)=>{if(!refreshingSelection)SelectionUpdated?.Invoke();};
        Loaded+=(_,_)=>QueueAvailability(currentRows);
        Unloaded+=(_,_)=>{availabilityCancellation?.Cancel();if(pendingAvailability is {} pending){pending.Cancellation.Dispose();pendingAvailability=null;if(ReferenceEquals(availabilityCancellation,pending.Cancellation))availabilityCancellation=null;}};
        var grid=new Grid();Content=grid;grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new());grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.Children.Add(actions);
        actions.Children.Add(new TextBlock{Text="Search",Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,6)});actions.Children.Add(search);search.TextChanged+=(_,_)=>Filter();
        actions.Children.Add(CommercialUi.Button("Add Folder…",AddFolder));actions.Children.Add(CommercialUi.Button("Add Files…",AddFiles));
        actions.Children.Add(CommercialUi.Button("Add Internet Archive Link…",AddArchive));
        actions.Children.Add(CommercialUi.Button("Preview",Preview));actions.Children.Add(CommercialUi.Button("Remove Selected",()=>{if(!IsBusy){remove(Selected());Refresh();}}));
        if(restore is not null)actions.Children.Add(CommercialUi.Button("Restore Selected",()=>{if(!IsBusy){restore(Selected());Refresh();}}));
        actions.Children.Add(CommercialUi.Button("Recheck Files",()=>Recheck(rows().Select(r=>r.Item).ToArray())));
        var seasonButton=new FrameworkElementFactory(typeof(Button));
        seasonButton.SetResourceReference(FrameworkElement.StyleProperty,"AdminSilverButton");
        seasonButton.SetBinding(ContentControl.ContentProperty,new Binding(nameof(FileRow.SeasonalButtonLabel)));
        seasonButton.SetBinding(IsEnabledProperty,new Binding(nameof(FileRow.CanEditSeason)));
        seasonButton.SetValue(Control.PaddingProperty,new Thickness(9,2,9,2));seasonButton.SetValue(MarginProperty,new Thickness(2));
        seasonButton.SetValue(Control.FontSizeProperty,11d);seasonButton.SetValue(ToolTipProperty,"Choose seasonal live TV dates for this filler file.");
        seasonButton.AddHandler(Button.ClickEvent,new RoutedEventHandler((sender,e)=>{if(sender is Button{DataContext:FileRow row})EditSeasons(row);e.Handled=true;}));
        Table.Columns.Insert(1,new DataGridTemplateColumn{Header="SEASONAL LIVE TV",Width=150,MinWidth=150,CellTemplate=new DataTemplate{VisualTree=seasonButton}});
        Grid.SetRow(Table,1);grid.Children.Add(Table);
        var footer=new DockPanel();cancel.Visibility=Visibility.Collapsed;cancel.Click+=(_,_)=>Cancel();DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);footer.Children.Add(status);Grid.SetRow(footer,2);grid.Children.Add(footer);
        Table.MouseDoubleClick+=(_,e)=>{for(var node=e.OriginalSource as DependencyObject;node is not null&&node!=Table;node=node is FrameworkContentElement content?content.Parent:VisualTreeHelper.GetParent(node))if(node is ButtonBase)return;if(e.OriginalSource is FrameworkElement hit && DataGridRow.GetRowContainingElement(hit) is not null)Preview();};Refresh();
    }
    void EditSeasons(FileRow row)
    {
        if(IsBusy||!Editable)return;
        var item=row.Item;
        var dialog=new SeasonalFileWindow(item.Title,row.SeasonChannel is {} scope?item.ChannelSeasons.GetValueOrDefault(scope,item.SeasonalTags):item.SeasonalTags,filler:true){Owner=Window.GetWindow(this)};
        if(dialog.ShowDialog()==true){var library=get();set(library with{Items=library.Items.Select(i=>i.Id==item.Id?row.SeasonChannel is {} editScope?i with{ChannelSeasons=new(i.ChannelSeasons){[editScope]=dialog.SelectedTags}}:i with{SeasonalTags=dialog.SelectedTags}:i).ToArray()});Refresh();}
    }
    internal string[] Selected()=>Table.SelectedItems.OfType<FileRow>().Select(r=>r.Item.Id).ToArray();
    public void Refresh(IEnumerable<FileRow>? preparedRows=null)
    {
        var selected=Selected();
        var all=(preparedRows??rows()).Select(r=>r with{CanEditSeason=Editable}).OrderBy(r=>r.Title,StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var row in all)row.SetCheckedStatus(row.Item.ArchiveSource is null?"Checking file…":row.Item.Ready?row.Context:row.Item.Status);
        currentRows=all;
        // Replacing ItemsSource resets WPF's selection transaction, so batch
        // only the restored rows and coalesce our editor notification separately.
        refreshingSelection=true;
        try{CommercialUi.SetFillerRows(Table,all);Filter();Select(selected);}
        finally{refreshingSelection=false;}
        SelectionUpdated?.Invoke();actions.IsEnabled=Editable&&!IsBusy;
        status.Text=$"{all.Length} files · {all.Count(r=>r.Context.StartsWith("Excluded"))} not scheduled · Checking file availability…";
        QueueAvailability(all);
    }
    internal void Select(IEnumerable<string> ids)
    {
        var wanted=ids.ToHashSet();
        var selected=Table.Items.OfType<FileRow>().Where(r=>wanted.Contains(r.Item.Id)).ToArray();
        if(selected.Length>0 && selected.Length==Table.Items.Count){Table.SelectAll();return;}
        Table.BatchSelection(()=>{Table.SelectedItems.Clear();foreach(var row in selected)Table.SelectedItems.Add(row);});
    }
    void QueueAvailability(FileRow[] all)
    {
        availabilityCancellation?.Cancel();
        // One worker per editor, including when an unavailable share takes time
        // to return. Refreshing must not accumulate blocked filesystem workers.
        pendingAvailability?.Cancellation.Dispose();
        availabilityCancellation=new();pendingAvailability=(all,availabilityCancellation);
        if(!checkingAvailability){checkingAvailability=true;Dispatcher.BeginInvoke(new Action(CheckAvailability));}
    }
    async void CheckAvailability()
    {
        try
        {
            while(pendingAvailability is {} pending)
            {
                pendingAvailability=null;
                var token=pending.Cancellation.Token;
                try
                {
                    var values=await Task.Run(()=>pending.Rows.Select(row=>{token.ThrowIfCancellationRequested();return row.ReadAvailability();}).ToArray(),token);
                    if(token.IsCancellationRequested||!ReferenceEquals(currentRows,pending.Rows))continue;
                    for(int i=0;i<values.Length;i++)pending.Rows[i].SetCheckedStatus(values[i].Status);
                    if(!IsBusy)status.Text=$"{pending.Rows.Length} files · {pending.Rows.Count(r=>r.Context.StartsWith("Excluded"))} not scheduled · {values.Count(v=>!v.Available)} unavailable. Shift-click for a range; Ctrl-click for individual files. Videos are never deleted.";
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){}
                finally{if(ReferenceEquals(availabilityCancellation,pending.Cancellation))availabilityCancellation=null;pending.Cancellation.Dispose();}
            }
        }
        finally{checkingAvailability=false;}
    }
    void Filter(){if(Table.ItemsSource is not null)CollectionViewSource.GetDefaultView(Table.ItemsSource).Filter=o=>o is FileRow row&&(row.Title+" "+row.Path).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase);}
    void AddFolder(){var d=new OpenFolderDialog{Title="Add filler folder"};if(d.ShowDialog(Window.GetWindow(this))==true){try{Scan(CommercialScanner.FilesIn(d.FolderName),true,d.FolderName);}catch(Exception ex){status.Text=ex.Message;}}}
    void AddFiles(){var d=new OpenFileDialog{Title="Add filler files",Multiselect=true,Filter="Video files|*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.flv;*.webm;*.mpg;*.mpeg;*.m4v;*.ts;*.m2ts"};if(d.ShowDialog(Window.GetWindow(this))==true)Scan(d.FileNames,true);}
    async void AddArchive()
    {
        if(IsBusy||!Editable)return;var dialog=new ArchiveAddressWindow(false,""){Owner=Window.GetWindow(this)};if(dialog.ShowDialog()!=true)return;
        IsBusy=true;actions.IsEnabled=Table.IsEnabled=false;scanCancellation=new();cancel.Visibility=Visibility.Visible;
        try{
            var videos=await ArchiveCatalog.Load(dialog.Address,scanCancellation.Token);
            var scanner=new CommercialScanner(CommercialScanner.FindProbe());
            var result=await scanner.ScanArchiveVideosAsync(get(),videos,new Progress<string>(s=>status.Text=s),scanCancellation.Token);
            set(result);add(videos.Select(v=>v.Id).Distinct().ToArray());Refresh();
        }catch(Exception ex){status.Text=ex is OperationCanceledException?"Scan canceled; existing selections kept.":ex.Message;}
        finally{scanCancellation.Dispose();scanCancellation=null;cancel.Visibility=Visibility.Collapsed;IsBusy=false;actions.IsEnabled=Editable;Table.IsEnabled=true;}
    }
    void Recheck(CommercialItem[] items, IEnumerable<string>? folderPaths=null)
    {
        var paths=items.Where(i=>i.ImportOrigin is null).Select(i=>i.Path)
            .Concat(folderPaths??[]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Scan(paths,false,imported:items.Where(i=>i.ImportOrigin is not null).ToArray());
    }
    async void Scan(string[] paths,bool append,string? folder=null,CommercialItem[]? imported=null)
    {
        if(IsBusy)return;IsBusy=true;actions.IsEnabled=false;Table.IsEnabled=false;scanCancellation=new();cancel.Visibility=Visibility.Visible;
        try
        {
            var scanner=new CommercialScanner(CommercialScanner.FindProbe());var progress=new Progress<string>(s=>status.Text=s);
            var library=get();var result=await Task.Run(()=>scanner.ScanFilesAsync(library,paths,progress,scanCancellation.Token));
            if(imported is { Length: > 0 })
            {
                var statuses=new Dictionary<string,string>();
                foreach(var group in imported.GroupBy(i=>i.Path))
                {
                    scanCancellation.Token.ThrowIfCancellationRequested();
                    string outcome;
                    try { await ArchiveCatalog.Load(group.Key,scanCancellation.Token); outcome="Ready"; }
                    catch(Exception ex) when(ex is IOException or System.Net.Http.HttpRequestException or ArgumentException) { outcome="Archive source unavailable"; }
                    foreach(var copy in group) statuses[copy.Id]=outcome;
                }
                result=result with{Items=result.Items.Select(i=>statuses.TryGetValue(i.Id,out var outcome)?i with{Status=outcome}:i).ToArray()};
            }
            if(folder is not null)result=result with{Folders=result.Folders.Append(Path.GetFullPath(folder)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()};set(result);
            if(append)add(paths.Select(CommercialLibraryStore.IdFor).Where(id=>result.Items.Any(i=>i.Id==id)).Distinct().ToArray());
            Refresh();
        }
        catch(Exception ex){status.Text=ex is OperationCanceledException?"Scan canceled; existing selections kept.":ex.Message;}
        finally{scanCancellation.Dispose();scanCancellation=null;cancel.Visibility=Visibility.Collapsed;IsBusy=false;actions.IsEnabled=Editable;Table.IsEnabled=true;}
    }
    public void RescanFolders()
    {
        if(IsBusy)return;
        try{Recheck(get().Items,get().Folders.Where(Directory.Exists).SelectMany(CommercialScanner.FilesIn));}
        catch(Exception ex){status.Text=ex.Message;}
    }
    void Preview()
    {
        if(Table.SelectedItem is FileRow r && (r.Item.ArchiveSource is not null||File.Exists(r.Path)))new CommercialPreviewWindow(r.Path,r.Title){Owner=Window.GetWindow(this)}.Show();
        else status.Text="Select an available video to preview.";
    }
    public sealed record FileRow(CommercialItem Item,string Context="") : System.ComponentModel.INotifyPropertyChanged
    {
        // Status updates and binding subscriptions must not change a row's hash
        // while WPF stores it in the selected-items collection.
        public bool Equals(FileRow? other)=>ReferenceEquals(this,other);
        public override int GetHashCode()=>System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
        string? checkedStatus;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        internal void SetCheckedStatus(string value){checkedStatus=value;PropertyChanged?.Invoke(this,new(nameof(Status)));}
        internal (bool Available,string Status) ReadAvailability()
        {
            if(Item.ArchiveSource is not null)return (Item.Ready,Item.Ready?Context:Item.Status);
            try
            {
                var file=new FileInfo(Item.Path);
                if(!file.Exists)return (false,"Missing file · skipped");
                if(!Item.Ready)return (false,Item.Status);
                return file.Length==Item.Size&&file.LastWriteTimeUtc.Ticks==Item.ModifiedTicks?(true,Context):(false,"Changed file · recheck");
            }
            catch{return (false,"File unavailable · skipped");}
        }
        public bool InheritedFromGeneral {get;init;}
        public bool ShowGeneralDivider {get;private set;}
        internal void SetDivider(bool show){ShowGeneralDivider=show;PropertyChanged?.Invoke(this,new(nameof(ShowGeneralDivider)));}
        public bool CanChangeExport {get;init;}
        internal Func<bool>? ReadExport {get;init;}
        internal Action<bool>? WriteExport {get;init;}
        public bool IncludedInExport {get=>ReadExport?.Invoke()==true;set=>WriteExport?.Invoke(value);}
        public string? SeasonChannel{get;init;}
        public string Origin{get;init;}="";public string AllowedTimes{get;init;}="";public string Placement{get;init;}="";
        public bool IsImported=>Item.ImportOrigin is not null;
        public string Title=>Item.ImportOrigin is {} origin ? $"{Item.Title} (Internet Archive) ({origin.Name})" : Item.Title;public string Path=>Item.Path;
        public string Source=>Item.ArchiveSource is null?"Local file":"Internet Archive";
        public bool CanEditSeason{get;init;}=true;
        string[] EffectiveSeasons=>SeasonChannel is {} scope?Item.ChannelSeasons.GetValueOrDefault(scope,Item.SeasonalTags):Item.SeasonalTags;
        public string SeasonalButtonLabel=>EffectiveSeasons.Any(SeasonalCalendar.IsTag)&&!EffectiveSeasons.Contains("seasonal:all",StringComparer.OrdinalIgnoreCase)?"Edit Season":"Add Season";
        public string Length=>Item.DurationMs>0?TimeSpan.FromMilliseconds(Item.DurationMs).ToString(@"h\:mm\:ss"):"—";
        public string Format=>Item.VideoCodec+" / "+Item.AudioCodec;
        public string Status=>checkedStatus??ReadAvailability().Status;
    }
}

public sealed class CommercialPlaylistWindow : MetadataEditorWindow
{
    public CommercialLibrary Result{get;private set;}
    readonly string id;
    readonly TextBox name=Input();
    readonly CommercialFileEditor files;
    public CommercialPlaylistWindow(CommercialLibrary library,CommercialPlaylist? playlist=null):base("Edit shared playlist","Changes here affect every channel that uses this playlist.",1080,690)
    {
        id=playlist?.Id??Guid.NewGuid().ToString();Result=playlist is null?library with{Playlists=library.Playlists.Append(new(id,"New playlist",[])).ToArray()}:library;
        name.Text=playlist?.Name??"";name.ToolTip="Playlist name";name.Margin=new(0,0,0,12);
        Body.RowDefinitions.Add(new(){Height=GridLength.Auto});Body.RowDefinitions.Add(new());var namePanel=new StackPanel();namePanel.Children.Add(new TextBlock{Text="PLAYLIST NAME",Margin=new(0,0,0,6)});namePanel.Children.Add(name);Body.Children.Add(namePanel);
        files=new(()=>Result,l=>Result=l,()=>Result.Items.Where(i=>Current().Items.Contains(i.Id)).Select(i=>new CommercialFileEditor.FileRow(i,"Playlist")),
            ids=>Change(Current().Items.Union(ids).ToArray()),ids=>Change(Current().Items.Except(ids).ToArray()));
        Grid.SetRow(files,1);Body.Children.Add(files);
        Footer.Children.Add(Button("Save playlist",()=>
        {
            if(files.IsBusy)return;
            Result=Result with{Playlists=Result.Playlists.Select(p=>p.Id==id?p with{Name=name.Text.Trim()}:p).ToArray()};
            try{CommercialSelections.Validate(Result);DialogResult=true;}catch(Exception ex){MessageBox.Show(this,ex.Message,"Playlist");}
        }));
        Closing+=(_,e)=>{if(files.IsBusy){files.Cancel();e.Cancel=true;}};
    }
    CommercialPlaylist Current()=>Result.Playlists.Single(p=>p.Id==id);
    void Change(string[] ids)=>Result=Result with{Playlists=Result.Playlists.Select(p=>p.Id==id?p with{Items=ids}:p).ToArray()};
}

public sealed class ChannelCommercialWindow : MetadataEditorWindow
{
    public CommercialLibrary Result{get;private set;}
    readonly string channel;
    readonly bool general;
    internal readonly CommercialTimePicker GeneralExclusions=new();
    internal readonly ComboBox Block=new(){MinWidth=210,Margin=new(0,0,10,8)};
    internal readonly CheckBox BetweenShows=new(){Content="Between shows",Foreground=Brushes.White,Margin=new(0,4,0,0)};
    internal readonly CheckBox Halfway=new(){Content="Halfway through episodes",Foreground=Brushes.White,Margin=new(0,4,0,0)};
    internal readonly CheckBox DetectedBreaks=new(){Content="At detected commercial breaks",Foreground=Brushes.White,Margin=new(0,4,0,0)};
    internal readonly ComboBox BreakCount=new(){MinWidth=230,Margin=new(10,0,0,10)};
    internal readonly ComboBox Source=new(){MinWidth=260,Margin=new(0,0,10,8)};
    internal readonly CommercialTimePicker Times=new();
    internal readonly CommercialFileEditor Files;
    readonly TextBlock feedback=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8),Foreground=Brushes.LightSteelBlue};
    bool refreshing, pendingTimes;
    int block;
    sealed record Choice(string Id,string Label){public override string ToString()=>Label;}
    public ChannelCommercialWindow(CommercialLibrary library,string channel,string name,IReadOnlyDictionary<string,string>? channelNames=null):base(channel==CommercialSelections.GeneralId?"General filler":"Channel filler items",name+" · Select files, check their allowed times, then Apply to Selected.",1180,820)
    {
        Result=library;this.channel=channel;general=channel==CommercialSelections.GeneralId;
        var top=new StackPanel();
        var placementRow=new StackPanel();placementRow.Children.Add(new TextBlock{Text="Filler placement"});
        var placement=CommercialSelections.Channel(library,channel).EffectivePlacement;
        BetweenShows.IsChecked=placement.BetweenShows;Halfway.IsChecked=placement.Halfway;DetectedBreaks.IsChecked=placement.Detected;
        placementRow.Children.Add(BetweenShows);placementRow.Children.Add(Halfway);placementRow.Children.Add(DetectedBreaks);
        placementRow.Children.Add(new TextBlock{Text="Detected commercial breaks are not always accurate. Y2Kable looks for natural pauses and transitions, but may miss some breaks or identify the wrong spots. If no suitable break is found, no commercial is inserted using this method.",TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Brushes.LightSlateGray,Margin=new(0,6,0,12)});
        placementRow.Children.Add(new TextBlock{Text="Programs without completed scans will not use natural breaks yet. Check named program status below; completed results apply on your next schedule rebuild.",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,Margin=new(0,0,0,6)});
        placementRow.Children.Add(CommercialUi.Button("Program scan status / Scan in background",()=>new NaturalBreakStatusWindow(channel){Owner=this}.ShowDialog()));
        if(!general)top.Children.Add(placementRow);
        var countRow=new WrapPanel();countRow.Children.Add(new TextBlock{Text="Filler items per break",VerticalAlignment=VerticalAlignment.Center});
        if(!general)BreakCount.Items.Add($"Use General setting ({CommercialSelections.BreakCount(library,CommercialSelections.GeneralId)})");
        for(var count=1;count<=CommercialSelections.MaxCommercialsPerBreak;count++)BreakCount.Items.Add(count==1?"1 filler item":$"{count} filler items");
        var savedCount=CommercialSelections.Channel(library,channel).CommercialsPerBreak;
        BreakCount.SelectedIndex=general?CommercialSelections.BreakCount(library,channel)-1:savedCount??0;
        countRow.Children.Add(BreakCount);top.Children.Add(countRow);
        BreakCount.SelectionChanged+=(_,_)=>Result=CommercialSelections.SetBreakCount(Result,channel,general?BreakCount.SelectedIndex+1:BreakCount.SelectedIndex==0?null:BreakCount.SelectedIndex);
        top.Children.Add(new TextBlock{Text="Applies between files and within program breaks. Shorter breaks are used if eligible filler cannot fit. Small pools may repeat filler.",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,Margin=new(0,0,0,8)});
        if(!general)
        {
            var timed=CommercialSelections.Channel(library,channel).TimedBreaks;
            var expander=new Expander{Header="Timed breaks for Sports and Movies",Foreground=Brushes.White,Margin=new(0,0,0,10),IsExpanded=timed.Enabled};
            var options=new StackPanel();expander.Content=options;top.Children.Add(expander);
            void Row(string label,bool movie,int? saved)
            {
                var row=new WrapPanel();var enabled=new CheckBox{Content=label,IsChecked=saved.HasValue,Foreground=Brushes.White,MinWidth=160,VerticalAlignment=VerticalAlignment.Center};
                var interval=new ComboBox{MinWidth=155,Margin=new(10,0,0,6),ItemsSource=TimedCommercialBreaks.Intervals.Select(n=>"Every "+n+" minutes").ToArray(),SelectedIndex=Array.IndexOf(TimedCommercialBreaks.Intervals,saved??30),IsEnabled=saved.HasValue};
                void Change(){interval.IsEnabled=enabled.IsChecked==true;int? value=enabled.IsChecked==true?TimedCommercialBreaks.Intervals[Math.Max(0,interval.SelectedIndex)]:null;timed=movie?timed with{MovieMinutes=value}:timed with{SportsMinutes=value};Result=CommercialSelections.SetTimedBreaks(Result,channel,timed);}
                enabled.Click+=(_,_)=>Change();interval.SelectionChanged+=(_,_)=>Change();row.Children.Add(enabled);row.Children.Add(interval);options.Children.Add(row);
            }
            Row("Sports",false,timed.SportsMinutes);Row("Movies",true,timed.MovieMinutes);
            options.Children.Add(new TextBlock{Text="Uses this channel’s filler items and filler-per-break setting. Ordinary episodes keep their existing placement. Breaks shorten or skip when ads cannot fit before a fixed start.",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,MaxWidth=900});
        }
        if(general)
        {
            top.Children.Add(new TextBlock{Text="Available to every channel unless excluded. Each channel keeps its own filler placement.",TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)});
            top.Children.Add(CommercialUi.Button("Channel exclusions…",()=>
            {
                if(Files!.IsBusy)return;
                var window=new GeneralCommercialExclusionsWindow(Result,channelNames??new Dictionary<string,string>(),Files.Selected()){Owner=this};
                if(window.ShowDialog()==true){Result=window.Result;Refresh();}
            }));
        }
        else
        {
            var boundary=new Expander{Header="Exclude General filler items during…",Foreground=Brushes.White,Margin=new(0,0,0,10),IsExpanded=CommercialSelections.Channel(Result,channel).GeneralExcludedBlocks!=0};
            GeneralExclusions.SetMasks([CommercialSelections.Channel(Result,channel).GeneralExcludedBlocks]);boundary.Content=GeneralExclusions;top.Children.Add(boundary);
            GeneralExclusions.Changed+=()=>{Result=CommercialSelections.ExcludeGeneral(Result,channel,GeneralExclusions.Mask);Refresh();feedback.Text="General pool excluded during checked times. Channel-specific filler items stay available.";};
        }
        foreach(var box in new[]{BetweenShows,Halfway,DetectedBreaks})box.Click+=(_,_)=>{Result=CommercialSelections.SetPlacements(Result,channel,new(BetweenShows.IsChecked==true,Halfway.IsChecked==true,DetectedBreaks.IsChecked==true));Files?.Refresh();};

        // Playlist/source controls remain available, but never filter the file table.
        var sources=new Expander{Header="Playlists and time-block sources",Foreground=Brushes.White,Margin=new(0,0,0,12)};
        var sourcePanel=new StackPanel();sources.Content=sourcePanel;top.Children.Add(sources);
        var selectors=new WrapPanel();sourcePanel.Children.Add(selectors);selectors.Children.Add(Block);selectors.Children.Add(Source);
        selectors.Children.Add(CommercialUi.Button("Reset source customizations…",()=>
        {
            if(Files!.IsBusy)return;
            if(MessageBox.Show(this,"Clear additions and exclusions for this source and restore "+(block==0?"original file assignments?":"inheritance from Overall?"),"Reset source",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            Result=CommercialSelections.Set(Result,channel,block,new(block==0?(general?"manual":"legacy"):"inherit"));Refresh();
        }));
        sourcePanel.Children.Add(new TextBlock{Text="Source changes affect this channel only. The table always shows all its filler items.",Foreground=Brushes.LightSteelBlue,TextWrapping=TextWrapping.Wrap});
        top.Children.Add(new TextBlock{Text="ALLOWED TIMES · SELECTED FILLER",FontWeight=FontWeights.Bold,Margin=new(0,0,0,5)});
        top.Children.Add(Times);
        var applyRow=new WrapPanel();applyRow.Children.Add(CommercialUi.Button("Apply to Selected",ApplySelected));
        applyRow.Children.Add(CommercialUi.Button("Use source times",RestoreSelected));top.Children.Add(applyRow);top.Children.Add(feedback);
        Body.RowDefinitions.Add(new(){Height=GridLength.Auto});Body.RowDefinitions.Add(new());Body.Children.Add(top);
        Files=new(()=>Result,l=>Result=l,Rows,ids=>
        {
            // Existing entries keep their times. New entries wait for explicit Apply.
            var known=Rows().Select(r=>r.Item.Id).ToHashSet();
            var added=ids.Where(id=>!known.Contains(id)).ToArray();
            Result=CommercialTimeAssignments.Apply(Result,channel,added,0);
            Dispatcher.BeginInvoke(new Action(()=>
            {
                Files!.Refresh();Files.Select(added.Length>0?added:ids);
                if(added.Length>0){Times.SetMasks([31]);pendingTimes=true;feedback.Text="Choose allowed times, then Apply to Selected. New files are not scheduled yet.";}
            }));
        },ids=>Result=CommercialTimeAssignments.Apply(Result,channel,ids,0));
        applyRow.Children.Add(CommercialUi.Button("Import Filler List…", () =>
        {
            if(Files.IsBusy)return;
            if(pendingTimes){feedback.Text="Apply your pending time choices before importing a list.";return;}
            var destinations=new Dictionary<string,string> { [channel]=general?"General Filler":name };
            var result=FillerListWindow.Pick(this,Result,destinations,channel);
            if(result==null)return;
            Result=result;Refresh();feedback.Text="Imported filler list. Save to keep the assignments.";
        }));
        Files.Table.Columns.Insert(1,new DataGridTextColumn{Header="ALLOWED TIMES",Binding=new Binding("AllowedTimes"),Width=265,MinWidth=265});
        Files.Table.Columns.Insert(2,new DataGridTextColumn{Header="SOURCE",Binding=new Binding("Origin"),Width=130});
        if(!general)Files.Table.Columns.Insert(3,new DataGridTextColumn{Header="PLACEMENT",Binding=new Binding("Placement"),Width=105});
        if(!general)
        {
            var check=new FrameworkElementFactory(typeof(CheckBox));
            check.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            check.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            check.SetBinding(ToggleButton.IsCheckedProperty,new Binding(nameof(CommercialFileEditor.FileRow.IncludedInExport)){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
            check.SetBinding(UIElement.IsEnabledProperty,new Binding(nameof(CommercialFileEditor.FileRow.CanChangeExport)));
            check.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding("Title"){StringFormat="Include {0} in channel export"});
            var caption=new FrameworkElementFactory(typeof(TextBlock));
            caption.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
            caption.SetBinding(TextBlock.TextProperty,new Binding());
            Files.Table.Columns.Insert(1,new DataGridTemplateColumn{Header="Include in "+name+" export",HeaderTemplate=new DataTemplate{VisualTree=caption},CellTemplate=new DataTemplate{VisualTree=check},MinWidth=172,Width=172});
        }
        Grid.SetRow(Files,1);Body.Children.Add(Files);
        Files.SelectionUpdated+=()=>{if(!refreshing)LoadSelectedTimes();};
        Times.Changed+=()=>{pendingTimes=true;feedback.Text="Apply to Selected to use these times. Unchecked times will not air these files.";};
        Block.Items.Add(new Choice("0","Overall"));for(int i=0;i<CommercialSelections.Blocks.Length;i++)Block.Items.Add(new Choice(CommercialSelections.Blocks[i].ToString(),ChannelBranding.BlockLabels[i]));
        Block.SelectionChanged+=(_,_)=>{if(!refreshing && Block.SelectedItem is Choice choice){if(Files.IsBusy)return;block=int.Parse(choice.Id);Refresh();}};
        Source.SelectionChanged+=(_,_)=>
        {
            if(refreshing||Source.SelectedItem is not Choice choice)return;
            if(Files.IsBusy){Refresh();return;}
            var s=Current();var playlist=choice.Id.StartsWith("p:");
            Result=CommercialSelections.Set(Result,channel,block,s with{Source=playlist?"playlist":choice.Id,PlaylistId=playlist?choice.Id[2..]:null});Refresh();
        };
        Block.SelectedIndex=0;
        Footer.Children.Add(Button("Save",()=>
        {
            if(Files.IsBusy)return;
            if(pendingTimes){feedback.Text="Click Apply to Selected before saving your time choices.";return;}
            try{CommercialSelections.Validate(Result);DialogResult=true;}catch(Exception ex){feedback.Text=ex.Message;}
        }));
        Closing+=(_,e)=>{if(Files.IsBusy){Files.Cancel();e.Cancel=true;}};
    }
    CommercialSelection Current()=>CommercialSelections.Selection(CommercialSelections.Channel(Result,channel),block);
    IEnumerable<CommercialFileEditor.FileRow> Rows()
    {
        var settings=CommercialSelections.Channel(Result,channel);
        var masks=CommercialTimeAssignments.Masks(Result,channel);
        var generalIds=CommercialSelections.GeneralItems(Result);var origins=CommercialTimeAssignments.Origins(Result,channel);
        var visible=masks.Keys.Concat(settings.Blocks.Values.Append(settings.Overall).SelectMany(s=>s.Added.Concat(s.Excluded))).Concat(settings.GeneralFileExclusions.Keys).Concat(generalIds).ToHashSet();
        return Result.Items.Where(i=>visible.Contains(i.Id)).Select(i=>new CommercialFileEditor.FileRow(i,masks.GetValueOrDefault(i.Id)==0?"Excluded · not scheduled":"Available")
        {InheritedFromGeneral=!general && origins[i.Id]=="General",CanChangeExport=masks.GetValueOrDefault(i.Id)!=0||settings.ExportFiller.Contains(i.Id),
         ReadExport=()=>CommercialSelections.Channel(Result,channel).ExportFiller.Contains(i.Id),
         WriteExport=value=>Result=CommercialSelections.SetExportFiller(Result,channel,i.Id,value),
         SeasonChannel=general?null:channel,Origin=origins[i.Id],AllowedTimes=CommercialTimeAssignments.Describe(masks.GetValueOrDefault(i.Id)),Placement=settings.EffectivePlacement.Label});
    }
    void LoadSelectedTimes()
    {
        var masks=CommercialTimeAssignments.Masks(Result,channel);var ids=Files.Selected();
        Times.SetMasks(ids.Select(id=>masks.GetValueOrDefault(id)));pendingTimes=false;
        feedback.Text=ids.Length==0?"Select filler items to assign their times.":Times.Mixed?$"{ids.Length} selected · mixed times. Check or uncheck each mixed box before applying.":$"{ids.Length} selected · check times, then Apply to Selected.";
    }
    internal void ApplySelected()
    {
        if(Files.IsBusy)return;var ids=Files.Selected();
        if(ids.Length==0){feedback.Text="Select at least one filler item.";return;}
        if(Times.Mixed){feedback.Text="Selected files have mixed times. Check or uncheck the mixed boxes, or choose All day.";return;}
        Result=CommercialTimeAssignments.Apply(Result,channel,ids,Times.Mask);pendingTimes=false;
        Refresh();feedback.Text=$"Applied to {ids.Length} filler items. Save to keep these changes.";
    }
    void RestoreSelected()
    {
        if(Files.IsBusy)return;var ids=Files.Selected();if(ids.Length==0)return;
        foreach(var b in CommercialSelections.Blocks)
        {
            var s=CommercialSelections.Selection(CommercialSelections.Channel(Result,channel),b);
            Result=CommercialSelections.Set(Result,channel,b,s with{Additions=s.Added.Except(ids).ToArray(),Exclusions=s.Excluded.Except(ids).ToArray()});
        }
        if(!general)Result=CommercialSelections.ExcludeGeneralFiles(Result,channel,ids,0);
        pendingTimes=false;Refresh();
    }
    void Refresh()
    {
        refreshing=true;var s=Current();Source.Items.Clear();
        if(block!=0)Source.Items.Add(new Choice("inherit","Inherit Overall"));
        if(!general)Source.Items.Add(new Choice("legacy","Original file assignments"));Source.Items.Add(new Choice("manual","Manual selection"));Source.Items.Add(new Choice("disabled","None / Disabled"));
        foreach(var p in Result.Playlists.OrderBy(p=>p.Name))Source.Items.Add(new Choice("p:"+p.Id,p.Name));
        Source.SelectedItem=Source.Items.OfType<Choice>().FirstOrDefault(c=>c.Id==(s.Source=="playlist"?"p:"+s.PlaylistId:s.Source));
        Files.Refresh();refreshing=false;LoadSelectedTimes();
    }
}

public sealed class CommercialPlaylistAssignmentWindow : MetadataEditorWindow
{
    public CommercialLibrary Result{get;private set;}
    public CommercialPlaylistAssignmentWindow(CommercialLibrary library,CommercialPlaylist playlist,IReadOnlyDictionary<string,string> channels):base("Assign playlist",playlist.Name+" · Select channels and allowed time blocks.",780,650)
    {
        Result=library;var panel=new StackPanel();Body.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var overall=new CheckBox{Content="Use as Overall source",Foreground=Brushes.White,IsChecked=true,Margin=new(0,0,0,12)};panel.Children.Add(overall);
        var times=new CommercialTimePicker{IsEnabled=false};times.SetMasks([31]);panel.Children.Add(times);
        overall.Checked+=(_,_)=>times.IsEnabled=false;overall.Unchecked+=(_,_)=>times.IsEnabled=true;
        var all=new CheckBox{Content="All current channels",Foreground=Brushes.White,Margin=new(0,0,0,12)};panel.Children.Add(all);
        var boxes=channels.Select(c=>(c.Key,Box:new CheckBox{Content=c.Value,Foreground=Brushes.White,Margin=new(0,5,0,5)})).ToArray();
        foreach(var c in boxes)panel.Children.Add(c.Box);
        all.Checked+=(_,_)=>{foreach(var c in boxes)c.Box.IsChecked=true;};all.Unchecked+=(_,_)=>{foreach(var c in boxes)c.Box.IsChecked=false;};
        panel.Children.Add(new TextBlock{Text="Replaces sources for the checked blocks. Existing channel additions and exclusions are kept; unchecked blocks stay unchanged.",TextWrapping=TextWrapping.Wrap,Margin=new(0,16,0,0)});
        Footer.Children.Add(Button("Assign playlist",()=>
        {
            var selected=boxes.Where(c=>c.Box.IsChecked==true).ToArray();if(selected.Length==0){MessageBox.Show(this,"Select at least one channel.");return;}
            var blocks=overall.IsChecked==true?new[]{0}:CommercialSelections.Blocks.Where(b=>(times.Mask&b)!=0).ToArray();
            if(blocks.Length==0){MessageBox.Show(this,"Check at least one time block.");return;}
            foreach(var c in selected)foreach(var b in blocks){var s=CommercialSelections.Selection(CommercialSelections.Channel(Result,c.Key),b);Result=CommercialSelections.Set(Result,c.Key,b,s with{Source="playlist",PlaylistId=playlist.Id});}
            DialogResult=true;
        }));
    }
}
