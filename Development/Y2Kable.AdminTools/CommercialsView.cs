using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class CommercialsView : UserControl
{
    readonly CommercialLibraryStore store=new();
    CommercialLibrary library=new("",[],[]);
    readonly TabControl tabs=new(){Background=CommercialUi.Dark,BorderThickness=new(0)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,Margin=new(0,10,0,0)};
    readonly DataGrid playlists=CommercialUi.Table(("PLAYLIST","Name",280),("FILES","Count",80),("USED BY","Uses",-1));
    readonly DataGrid channels=CommercialUi.Table(("CHANNEL","Name",240),("OVERALL","Overall",230),("PLACEMENT","Placement",170),("TIME BLOCKS","Overrides",-1));
    readonly StackPanel collections=new();
    readonly HashSet<string> expanded=[CommercialSelections.GeneralId];
    readonly CommercialFileEditor files;
    readonly Dictionary<string,string> channelNames=[];
    bool loaded,busy,dirty;
    CancellationTokenSource? cancellation;
    public bool HasUnsavedChanges=>dirty;
    public bool IsBusy=>busy||files.IsBusy;
    public CommercialsView()
    {
        Foreground=Brushes.White;FontSize=14;Margin=new(34,27,34,30);
        var grid=new Grid();Content=grid;grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new());grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=new StackPanel();header.Children.Add(new TextBlock{Text="FILLER / ADVERTISEMENTS",FontSize=11,Foreground=Brushes.LightSteelBlue});header.Children.Add(new TextBlock{Text="Filler / Advertisements",FontSize=34,Margin=new(0,4,0,6)});
        header.Children.Add(new TextBlock{Text="Advertisements, interstitials, promos and other filler. Playlists collect files; channel settings control placement. Program and time-block bumpers remain separate.",TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,16)});grid.Children.Add(header);
        files=new(()=>library,l=>{library=l;dirty=true;status.Text="Unsaved filler changes.";},LibraryRows,_=>{dirty=true;},RemoveLibrary);
        files.Table.Columns.Insert(1,new DataGridTextColumn{Header="CHANNEL / ALLOWED TIMES",Binding=new System.Windows.Data.Binding("AllowedTimes"),Width=300});
        var libraryPage=new DockPanel();var legacy=new WrapPanel{Margin=new(0,0,0,8)};DockPanel.SetDock(legacy,Dock.Top);libraryPage.Children.Add(legacy);
        legacy.Children.Add(CommercialUi.Button("Rescan folders",files.RescanFolders));legacy.Children.Add(CommercialUi.Button("Assign selected files…",AssignFiles));legacy.Children.Add(CommercialUi.Button("Clear file assignments",ClearAssignments));libraryPage.Children.Add(files);
        legacy.Children.Add(CommercialUi.Button("Import Filler List…", () =>
        {
            if(IsBusy)return;
            var result=FillerListWindow.Pick(Window.GetWindow(this),library,channelNames,null);
            if(result==null)return;
            library=result;dirty=true;Refresh();status.Text="Imported filler list. Save Changes to keep the assignments.";
        }));
        legacy.Children.Add(CommercialUi.Button("Export Filler List…", () =>
        {
            if(!IsBusy)FillerListWindow.Export(Window.GetWindow(this),library,SelectedFiles(),message=>status.Text=message);
        }));
        var overview=new DockPanel();var bar=new WrapPanel();DockPanel.SetDock(bar,Dock.Top);overview.Children.Add(bar);
        bar.Children.Add(CommercialUi.Button("Edit General filler…",()=>OpenChannel(CommercialSelections.GeneralId,"General filler")));
        bar.Children.Add(CommercialUi.Button("Refresh channels",async()=>await LoadChannels()));
        overview.Children.Add(new ScrollViewer{Content=collections,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        AddTab("Filler / Advertisements",overview);
        AddTab("Playlists",Page(playlists,("Create Playlist…",()=>EditPlaylist(true)),("Edit / Rename…",()=>EditPlaylist(false)),("Assign to Channels…",AssignPlaylist),("Delete Playlist…",DeletePlaylist)));
        AddTab("Channel Assignments",Page(channels,("Edit Filler…",()=>{if(channels.SelectedItem is ChannelRow c)OpenChannel(c.Id,c.Name);}), ("Refresh Channels",async()=>await LoadChannels())));
        AddTab("All Imported Files",libraryPage);
        AddTab("Natural Breaks",new ArchiveBreaksView());
        AdminTabs.Apply(tabs);
        playlists.MouseDoubleClick+=(_,_)=>EditPlaylist(false);channels.MouseDoubleClick+=(_,_)=>{if(channels.SelectedItem is ChannelRow c)OpenChannel(c.Id,c.Name);};
        Grid.SetRow(tabs,1);grid.Children.Add(tabs);
        var footer=new StackPanel();var buttons=new WrapPanel{Margin=new(0,12,0,0)};
        buttons.Children.Add(CommercialUi.Button("Save Changes",()=>Save()));buttons.Children.Add(CommercialUi.Button("Apply to Affected Channels",Apply));buttons.Children.Add(CommercialUi.Button("Reload Saved",Reload));buttons.Children.Add(CommercialUi.Button("Cancel Operation",()=>{cancellation?.Cancel();files.Cancel();}));footer.Children.Add(buttons);footer.Children.Add(status);Grid.SetRow(footer,2);grid.Children.Add(footer);
        IsVisibleChanged+=async(_,_)=>{
            if(!IsVisible || loaded)return;
            loaded=true;
            using var activity = (Window.GetWindow(this) as MainWindow)?.TrackActivity();
            var initial=library;
            IsEnabled=false;
            try
            {
                var saved=await Task.Run(()=>store.Load());
                // A channel editor can open directly while the page is loading.
                if(ReferenceEquals(library,initial) && !dirty)library=saved;
                await LoadChannels();
            }
            catch(Exception ex){status.Text=ex.Message;}
            finally{IsEnabled=true;}
        };
    }
    void AddTab(string title,UIElement content)=>tabs.Items.Add(new TabItem{Header=title,Content=new Border{Padding=new(12),Child=content},Foreground=CommercialUi.Dark});
    static Grid Page(DataGrid table,params (string Label,Action Action)[] actions)
    {
        var grid=new Grid();grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new());var bar=new WrapPanel();grid.Children.Add(bar);
        foreach(var action in actions)bar.Children.Add(CommercialUi.Button(action.Label,action.Action));Grid.SetRow(table,1);grid.Children.Add(table);return grid;
    }
    int channelRead;
    async Task LoadChannels()
    {
        var revision=++channelRead;
        using var activity=(Window.GetWindow(this) as MainWindow)?.TrackActivity();
        try
        {
            using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(8)};var data=await http.GetFromJsonAsync<JsonArray>(Y2KableRuntimeConfig.Load().TunarrBaseUrl+"/api/channels")??[];
            var names=data.OrderBy(c=>c?["number"]?.GetValue<int>()??0).ToDictionary(c=>c!["id"]!.ToString(),c=>c!["number"]+" · "+c["name"]);
            var snapshot=library;
            var prepared=await Task.Run(()=>{
                var masks=BuildMasks(snapshot,names);
                return (masks,rows:LibraryRows(snapshot,names,masks).ToArray());
            });
            if(revision!=channelRead)return;
            channelNames.Clear();foreach(var c in names)channelNames.Add(c.Key,c.Value);
            if(ReferenceEquals(library,snapshot))Refresh(prepared.rows,prepared.masks);else Refresh();
        }catch(Exception ex){Refresh();status.Text="Channel list unavailable. Saved playlists are still available. "+ex.Message;}
    }
    internal async Task RefreshAfterReviewAsync()
    {
        if (!loaded || dirty || IsBusy) return;
        var saved = await Task.Run(() => store.Load());
        if (dirty || IsBusy) return;
        library = saved;
        Refresh();
    }

    void Reload()
    {
        if(IsBusy)return;if(dirty&&MessageBox.Show(Window.GetWindow(this),"Discard unsaved filler changes?","Filler / Advertisements",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        try{library=store.Load();dirty=false;Refresh();}catch(Exception ex){status.Text=ex.Message;}
    }
    void Refresh(IEnumerable<CommercialFileEditor.FileRow>? preparedRows=null, Dictionary<string,Dictionary<string,int>>? preparedMasks=null)
    {
        files.Refresh(preparedRows);playlists.ItemsSource=library.Playlists.OrderBy(p=>p.Name).Select(p=>new PlaylistRow(p.Id,p.Name,p.Items.Length,Usage(p.Id))).ToArray();
        string Describe(CommercialSelection s)=>s.Source switch{"playlist"=>library.Playlists.FirstOrDefault(p=>p.Id==s.PlaylistId)?.Name??"Missing playlist","disabled"=>"None / Disabled","manual"=>"Manual selection","inherit"=>"Inherit Overall",_=>"Original file assignments"};
        channels.ItemsSource=new[]{new ChannelRow(CommercialSelections.GeneralId,"General filler",Describe(library.General.Overall),"Each channel’s choice","Shared with all channels · exclusions apply")}.Concat(channelNames.Select(c=>{var settings=CommercialSelections.Channel(library,c.Key);return new ChannelRow(c.Key,c.Value,Describe(settings.Overall),settings.EffectivePlacement.Label,string.Join("; ",settings.Blocks.OrderBy(b=>b.Key).Select(b=>ChannelBranding.BlockLabels[Array.IndexOf(CommercialSelections.Blocks,b.Key)].Split('·')[0].Trim()+": "+Describe(b.Value)))+ (settings.GeneralExcludedBlocks!=0?" · General excluded: "+CommercialTimeAssignments.Describe(settings.GeneralExcludedBlocks):""));})).ToArray();
        RefreshCollections(preparedMasks);
        status.Text=dirty?"Unsaved changes.":library.PendingChannels.Length>0?"Saved. Apply to Affected Channels to refresh schedules now, or use the normal channel rebuild.":"Saved. Playlists reference your existing files; videos stay where they are.";
    }
    internal void RefreshCollections(Dictionary<string,Dictionary<string,int>>? preparedMasks=null)
    {
        collections.Children.Clear();
        var groups=new[]{new KeyValuePair<string,string>(CommercialSelections.GeneralId,"General filler · all channels")}.Concat(channelNames);
        foreach(var group in groups)
        {
            var id=group.Key;var masks=preparedMasks?.GetValueOrDefault(id)??CommercialTimeAssignments.Masks(library,id);
            var config=CommercialSelections.Channel(library,id);
            var expander=new Expander{Header=group.Value+$" · {masks.Count} filler items"+(config.GeneralExcludedBlocks!=0?" · General excluded: "+CommercialTimeAssignments.Describe(config.GeneralExcludedBlocks):""),Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(52,58,64)),Padding=new(10),Margin=new(0,0,0,8)};
            bool built=false;
            void Populate()
            {
                if(built)return;built=true;
                var panel=new DockPanel();var buttons=new WrapPanel{Margin=new(0,8,0,0)};DockPanel.SetDock(buttons,Dock.Top);panel.Children.Add(buttons);
                buttons.Children.Add(CommercialUi.Button(id==CommercialSelections.GeneralId?"Edit General filler…":"Edit Filler…",()=>OpenChannel(id,group.Value)));
                var table=CommercialUi.Table(("FILLER","Title",260),("SOURCE","Origin",135),("ALLOWED TIMES","AllowedTimes",250),("PLACEMENT","Placement",125),("STATUS","Status",-1));
                table.Height=Math.Clamp(40+32*Math.Max(1,masks.Count),110,280);
                var origins=CommercialTimeAssignments.Origins(library,id);
                var rows=library.Items.Where(i=>masks.ContainsKey(i.Id)).Select(i=>new CommercialFileEditor.FileRow(i,"Available")
                {InheritedFromGeneral=id!=CommercialSelections.GeneralId && origins[i.Id]=="General",Origin=origins[i.Id],AllowedTimes=CommercialTimeAssignments.Describe(masks[i.Id]),Placement=id==CommercialSelections.GeneralId?"Per channel":config.EffectivePlacement.Label}).OrderBy(r=>r.Title,StringComparer.OrdinalIgnoreCase).ToArray();
                CommercialUi.SetFillerRows(table,rows);
                table.MouseDoubleClick+=(_,e)=>{if(e.OriginalSource is FrameworkElement hit && DataGridRow.GetRowContainingElement(hit) is not null)OpenChannel(id,group.Value);};
                buttons.Children.Add(CommercialUi.Button("Preview selected",()=>{if(table.SelectedItem is CommercialFileEditor.FileRow row && (ArchiveMedia.TryFrom(row.Path,out _)||File.Exists(row.Path)))new CommercialPreviewWindow(row.Path,row.Title){Owner=Window.GetWindow(this)}.Show();}));
                panel.Children.Add(table);expander.Content=panel;
            }
            expander.Expanded+=(_,_)=>{expanded.Add(id);Populate();};expander.Collapsed+=(_,_)=>expanded.Remove(id);
            collections.Children.Add(expander);expander.IsExpanded=expanded.Contains(id);
        }
    }
    string Usage(string playlist)=>string.Join(", ",library.Channels.Append(library.General).Where(c=>c.Overall.PlaylistId==playlist||c.Blocks.Values.Any(s=>s.PlaylistId==playlist)).Select(c=>c.ChannelId==CommercialSelections.GeneralId?"General filler":channelNames.GetValueOrDefault(c.ChannelId)??c.ChannelId));
    void Accept(CommercialLibrary result){library=result;dirty=true;Save();}
    bool Save()
    {
        if(IsBusy)return false;try{library=store.Save(library,library.Revision);dirty=false;Refresh();return true;}catch(Exception ex){status.Text=ex.Message;return false;}
    }
    public bool SaveBeforeClosing()=>Save();
    void EditPlaylist(bool create)
    {
        if(IsBusy)return;CommercialPlaylist? p=null;if(!create){if(playlists.SelectedItem is not PlaylistRow selected)return;p=library.Playlists.Single(p=>p.Id==selected.Id);}
        var window=new CommercialPlaylistWindow(library,p){Owner=Window.GetWindow(this)};if(window.ShowDialog()==true)Accept(window.Result);
    }
    async void AssignPlaylist()
    {
        if(IsBusy||playlists.SelectedItem is not PlaylistRow row)return;await LoadChannels();if(channelNames.Count==0)return;
        var window=new CommercialPlaylistAssignmentWindow(library,library.Playlists.Single(p=>p.Id==row.Id),channelNames){Owner=Window.GetWindow(this)};if(window.ShowDialog()==true)Accept(window.Result);
    }
    void DeletePlaylist()
    {
        if(IsBusy||playlists.SelectedItem is not PlaylistRow row)return;
        var used=Usage(row.Id);if(used.Length>0){MessageBox.Show(Window.GetWindow(this),"This playlist is used by: "+used+".\nChoose another source for those assignments before deleting it. Their commercials were left unchanged.","Playlist in use");return;}
        if(MessageBox.Show(Window.GetWindow(this),"Delete playlist ‘"+row.Name+"’? Video files will remain untouched.","Delete playlist",MessageBoxButton.YesNo)==MessageBoxResult.Yes)Accept(library with{Playlists=library.Playlists.Where(p=>p.Id!=row.Id).ToArray()});
    }
    public void OpenChannel(string id,string name,Window? owner=null)
    {
        if(IsBusy)return;if(!loaded){loaded=true;Reload();_=LoadChannels();}else if(!dirty){library=store.Load();}
        if(id!=CommercialSelections.GeneralId)channelNames[id]=name;
        var window=new ChannelCommercialWindow(library,id,name,channelNames){Owner=owner??Window.GetWindow(this)};if(window.ShowDialog()==true)Accept(window.Result);else Refresh();
    }
    void RemoveLibrary(string[] ids)
    {
        var referenced=CommercialSelections.Referenced(library);referenced.UnionWith(library.Playlists.SelectMany(p=>p.Items));
        referenced.UnionWith(library.Channels.Append(library.General).SelectMany(c=>c.Blocks.Values.Append(c.Overall)).SelectMany(s=>s.Added.Concat(s.Excluded)));
        referenced.UnionWith(library.Channels.SelectMany(c=>c.GeneralFileExclusions.Keys));
        if(ids.Any(referenced.Contains)){MessageBox.Show(Window.GetWindow(this),"Some selected files are still used by playlists or channel settings. Remove them there first. No videos were deleted.","Files in use");return;}
        library=library with{Items=library.Items.Where(i=>!ids.Contains(i.Id)).ToArray(),
            Channels=library.Channels.Select(c=>c with{ExportFiller=c.ExportFiller.Except(ids).ToArray()}).ToArray()};dirty=true;
    }
    string[] SelectedFiles()=>files.Table.SelectedItems.OfType<CommercialFileEditor.FileRow>().Select(r=>r.Item.Id).ToArray();
    IEnumerable<CommercialFileEditor.FileRow> LibraryRows()=>LibraryRows(library,channelNames,BuildMasks(library,channelNames));
    static Dictionary<string,Dictionary<string,int>> BuildMasks(CommercialLibrary library,Dictionary<string,string> names)
    {
        var known=names.Keys.Union(library.Channels.Select(c=>c.ChannelId)).Union(library.Items.SelectMany(i=>i.Rules.SelectMany(r=>r.Channels)));
        return known.ToDictionary(c=>c,c=>CommercialTimeAssignments.Masks(library,c));
    }
    static IEnumerable<CommercialFileEditor.FileRow> LibraryRows(CommercialLibrary library, Dictionary<string,string> channelNames, Dictionary<string,Dictionary<string,int>> masks)
    {
        return library.Items.Select(i=>new CommercialFileEditor.FileRow(i,"Library")
        {AllowedTimes=string.Join("; ",masks.Where(c=>c.Value.GetValueOrDefault(i.Id)!=0).Select(c=>(channelNames.GetValueOrDefault(c.Key)??c.Key)+": "+CommercialTimeAssignments.Describe(c.Value[i.Id]))) });
    }
    async void AssignFiles()
    {
        if(IsBusy)return;var ids=SelectedFiles();if(ids.Length==0)return;
        try
        {
            using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(8)};var data=await http.GetFromJsonAsync<JsonArray>(Y2KableRuntimeConfig.Load().TunarrBaseUrl+"/api/channels")??[];
            var current=dirty?library:store.Load();
            if(ids.Except(current.Items.Select(i=>i.Id)).Any()){status.Text="A selected file was removed. Reload the library and select again.";return;}
            var window=new CommercialAssignmentWindow(data,current,ids){Owner=Window.GetWindow(this)};
            if(window.ShowDialog()==true && !ReferenceEquals(window.Result,current))
            {
                library=window.Result;dirty=true;Refresh();status.Text="Filler assignments updated. Save Changes to keep them.";
            }
        }
        catch(Exception ex){status.Text=ex.Message;}
    }
    void ClearAssignments()
    {
        if(IsBusy)return;var ids=SelectedFiles();
        library=library with{Items=library.Items.Select(i=>ids.Contains(i.Id)?i with{Rules=[]}:i).ToArray()};
        library=CommercialTimeAssignments.Apply(library,CommercialSelections.GeneralId,ids,0);
        foreach(var channel in channelNames.Keys.Union(library.Channels.Select(c=>c.ChannelId)).ToArray())library=CommercialTimeAssignments.Apply(library,channel,ids,0);
        dirty=true;Refresh();
    }
    async void Apply()
    {
        if(IsBusy||!Save())return;using var activity = (Window.GetWindow(this) as MainWindow)?.TrackActivity();busy=true;tabs.IsEnabled=false;cancellation=new();
        try{using var service=new CommercialService(store:store);await service.ApplyAsync(library.Revision,new Progress<string>(s=>status.Text=s),cancellation.Token);library=store.Load();Refresh();status.Text="Affected schedules updated. Missing or changed files are skipped; recheck them in the library.";}
        catch(Exception ex){status.Text=ex is OperationCanceledException?"Canceled. Saved selections remain available to apply later.":ex.Message;try{library=store.Load();}catch{}}
        finally{cancellation.Dispose();cancellation=null;busy=false;tabs.IsEnabled=true;}
    }
    sealed record PlaylistRow(string Id,string Name,int Count,string Uses);
    sealed record ChannelRow(string Id,string Name,string Overall,string Placement,string Overrides);
}
