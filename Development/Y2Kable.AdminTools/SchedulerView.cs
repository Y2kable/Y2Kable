using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed partial class SchedulerView : UserControl
{
    private SchedulerPlaybook _book = new();
    private readonly SchedulerPlaybookStore _store = new();
    private ChannelChoice[] _channels = [];
    private ProgramInventoryRow[] _programs = [];
    private ScheduledEventEntry[] _scheduled = [];
    private readonly Grid _body = new() { Margin = new Thickness(24) };
    private readonly ComboBox _channel = new() { MinWidth = 210 };
    private readonly ComboBox _rebuildChannel = new() { MinWidth=260,HorizontalAlignment=HorizontalAlignment.Left };
    private readonly TextBox _search = new() { MinWidth=210,ToolTip="Search saved event names, shows and movies" };
    private readonly ComboBox _range=new(){ItemsSource=new[]{"Current schedule","All saved events"},SelectedIndex=0,MinWidth=150};
    private readonly CheckBox _default = new() { Content = "Default: in order from a random start", Foreground = Brushes.White };
    private readonly CheckBox _automatic = new() { Content = "Automatic events on", Foreground = Brushes.White, Margin=new Thickness(0,12,16,12) };
    internal static readonly string[] FrequencyLabels=["Seldom","Rare","Normal","Frequent","Very frequent"];
    private readonly ComboBox _frequency = new() { MinWidth=180, ItemsSource=FrequencyLabels };
    private readonly ListBox _rules = new() { MinHeight=130,MaxHeight=260 };
    private readonly DataGrid _events = new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,MinHeight=180,Background=new SolidColorBrush(Color.FromRgb(51,58,64)),Foreground=Brushes.White,RowBackground=new SolidColorBrush(Color.FromRgb(51,58,64)),AlternatingRowBackground=new SolidColorBrush(Color.FromRgb(45,52,58))};
    private readonly TextBlock _status = new() { TextWrapping=TextWrapping.Wrap,Foreground=Brushes.White,Margin=new Thickness(0,10,0,0) };
    private bool _loaded,_busy,_loading;
    public bool HasUnsavedChanges {get;private set;}
    public bool Busy=>_busy;
    internal static T Copy<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    public SchedulerView()
    {
        Content=_body;
        _body.RowDefinitions.Add(new(){Height=GridLength.Auto});_body.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});_body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var heading=new TextBlock{Text="Scheduler",FontSize=30,Foreground=Brushes.White,Margin=new Thickness(0,0,0,16)};_body.Children.Add(heading);
        var tabs=new TabControl{Background=new SolidColorBrush(Color.FromRgb(37,42,47)),BorderBrush=new SolidColorBrush(Color.FromRgb(88,97,104))};Grid.SetRow(tabs,1);_body.Children.Add(tabs);Grid.SetRow(_status,2);_body.Children.Add(_status);
        foreach(var control in new ItemsControl[]{_channel,_rebuildChannel,_frequency,_rules,_range})SchedulerLightItems.Apply(control);
        var schedule=new DockPanel{Margin=new Thickness(12)};tabs.Items.Add(new TabItem{Header="Scheduled Events",Foreground=Brushes.Black,Content=schedule});
        var toolbar=new WrapPanel{Margin=new Thickness(0,0,0,10)};DockPanel.SetDock(toolbar,Dock.Top);schedule.Children.Add(toolbar);
        toolbar.Children.Add(_channel);toolbar.Children.Add(_range);toolbar.Children.Add(new TextBlock{Text="Search",Foreground=Brushes.White,Margin=new Thickness(12,5,6,0)});toolbar.Children.Add(_search);
        toolbar.Children.Add(Action("Refresh",async()=>await Reload()));
        var actions=new WrapPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(actions,Dock.Top);schedule.Children.Add(actions);
        actions.Children.Add(Action("Add custom event",()=>EditEvent(null)));
        actions.Children.Add(Action("View / edit selected",OpenSelected));
        actions.Children.Add(Action("Remove Event",async()=>await RemoveSelected()));
        foreach(var (title,path,width) in new[]{("DATE / START","When",180d),("END","Until",85d),("CHANNEL","Channel",190d),("EVENT","Name",300d),("SOURCE","Source",95d),("STATUS","Status",125d)})
            _events.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path),Width=path=="Name"?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),MinWidth=path=="Name"?160:65});
        var headerStyle=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));headerStyle.Setters.Add(new Setter(Control.BackgroundProperty,new SolidColorBrush(Color.FromRgb(29,35,40))));headerStyle.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));headerStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8)));_events.ColumnHeaderStyle=headerStyle;
        schedule.Children.Add(_events);_events.MouseDoubleClick+=(_,e)=>{if(ItemsControl.ContainerFromElement(_events,e.OriginalSource as DependencyObject) is DataGridRow)OpenSelected();};
        _search.TextChanged+=(_,_)=>Filter();_channel.SelectionChanged+=(_,_)=>Filter();_range.SelectionChanged+=(_,_)=>Filter();
        var automatic=Page(tabs,"Automatic Events");Text(automatic,"Choose how often automatic events appear. Their generated dates and contents are in Scheduled Events.");
        automatic.Children.Add(_automatic);Text(automatic,"How often — across all channels");automatic.Children.Add(_frequency);Text(automatic,"Weekly totals across the whole lineup: Seldom ≈ 1 · Rare ≈ 2 · Normal ≈ 4 · Frequent ≈ 6 · Very frequent ≈ 8. Eligible channels share these events; more channels do not add more events. Allowed times and available content may reduce the total.");
        automatic.Children.Add(Action("More options…",MoreOptions));automatic.Children.Add(Action("Save and apply",async()=>await SaveAsync()));
        _automatic.Click+=(_,_)=>{if(_loading)return;_book.AutomaticEvents.Enabled=_automatic.IsChecked==true;HasUnsavedChanges=true;};
        _frequency.SelectionChanged+=(_,_)=>{if(_loading)return;_book.AutomaticEvents.Frequency=FrequencyValue(_frequency.SelectedIndex);HasUnsavedChanges=true;};
        AddDailyTabs(tabs);
        var continuity=Page(tabs,"Episode Order");Text(continuity,"Choose how normal programming continues between events.");continuity.Children.Add(_default);Text(continuity,"Specific show, channel and time rules override the default.");continuity.Children.Add(_rules);
        _default.Click+=(_,_)=>{if(_loading)return;_book.DefaultContinuity=_default.IsChecked==true;HasUnsavedChanges=true;};
        var ruleButtons=new WrapPanel();continuity.Children.Add(ruleButtons);ruleButtons.Children.Add(Action("Add rule",AddRule));ruleButtons.Children.Add(Action("Remove selected rule",()=>{if(_rules.SelectedIndex>=0){_book.Continuity.RemoveAt(_rules.SelectedIndex);HasUnsavedChanges=true;Refresh();}}));
        continuity.Children.Add(Action("Save and apply",async()=>await SaveAsync()));
        var rebuild=Page(tabs,"Rebuild Schedules");
        Text(rebuild,"Generate a fresh two-week lineup using saved settings. Custom events keep their reservations; automatic events can be chosen again.");
        Text(rebuild,"Channel");rebuild.Children.Add(_rebuildChannel);
        var rebuildButtons=new WrapPanel{Margin=new Thickness(0,12,0,0)};rebuild.Children.Add(rebuildButtons);
        rebuildButtons.Children.Add(Action("Rebuild this channel",async()=>await Rebuild(false)));
        rebuildButtons.Children.Add(Action("Rebuild all schedules",async()=>await Rebuild(true)));
        AdminTabs.Apply(tabs);
        IsVisibleChanged+=async(_,_)=>{if(IsVisible&&!_loaded)await LoadAsync();};
    }
    private static StackPanel Page(TabControl tabs,string title){var panel=new StackPanel{Margin=new Thickness(18)};tabs.Items.Add(new TabItem{Header=title,Foreground=Brushes.Black,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});return panel;}
    private static void Text(StackPanel panel,string text)=>panel.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.White,Margin=new Thickness(0,10,0,10)});
    private static Button Action(string label,Action action){var b=new Button{Content=label,Foreground=Brushes.Black,Padding=new Thickness(12,7,12,7),Margin=new Thickness(4),HorizontalAlignment=HorizontalAlignment.Left};b.Click+=(_,_)=>action();return b;}
    internal static string FrequencyValue(int index)=>index switch{0=>"seldom",2=>"normal",3=>"frequent",4=>"very-frequent",_=>"rare"};
    internal static int FrequencyIndex(string? value)=>AutomaticEventSettings.NormalizeFrequency(value) switch{"seldom"=>0,"normal"=>2,"frequent"=>3,"very-frequent"=>4,_=>1};
    private string ProgramName(string? p)=>p is null?"All shows":_programs.FirstOrDefault(r=>r.Edit.LibraryFolder.Equals(p,StringComparison.OrdinalIgnoreCase))?.DisplayName??p;
    private string ChannelName(string? c)=>c is null?"All channels":_channels.FirstOrDefault(r=>r.Id==c)?.ToString()??c;
    private void Filter()
    {
        var id=(_events.SelectedItem as ScheduledEventEntry)?.Id;
        var now=DateTime.Now;
        _events.ItemsSource=_scheduled.Where(e=>(_range.SelectedIndex==1 || e.Scheduled&&e.End>now) && (_channel.SelectedItem is not ChannelChoice c || e.ChannelId==c.Id) && e.Matches(_search.Text)).ToArray();
        if(id is not null)_events.SelectedItem=_events.Items.Cast<ScheduledEventEntry>().FirstOrDefault(e=>e.Id==id);
    }
    private void Refresh()
    {
        _loading=true;
        try{_automatic.IsChecked=_book.AutomaticEvents.Enabled;_frequency.SelectedIndex=FrequencyIndex(_book.AutomaticEvents.Frequency);_default.IsChecked=_book.DefaultContinuity;
            _rules.ItemsSource=_book.Continuity.Select(r=>$"{ProgramName(r.Program)} · {ChannelName(r.Channel)} · {(r.Blocks==0?"All times":string.Join(", ",SchedulerRuleWindow.Blocks.Where(b=>(r.Blocks&b.Flag)!=0).Select(b=>b.Label)))} · {(r.InOrder?"In order from random start":"Existing order")}").ToArray();Filter();RefreshDaily();}
        finally{_loading=false;}
    }
    private async Task LoadAsync()
    {
        if(_busy)return;using var activity = (Window.GetWindow(this) as MainWindow)?.TrackActivity();_busy=true;_body.IsEnabled=false;_status.Text="Reading scheduled events…";
        try
        {
            using var service=new ProgramImportService();var previous=(_channel.SelectedItem as ChannelChoice)?.Id;
            _channels=(await service.GetChannelsAsync()).Where(c=>!c.IsLibraryOnly).ToArray();_programs=(await Task.Run(()=>ProgramInventory.Load().Concat(ArchiveSchedulerLibrary.Inventory()))).Where(p=>p.Enabled).ToArray();_book=_store.Load();
            _scheduled=await Task.Run(()=>service.GetScheduledEventsAsync());
            _channel.ItemsSource=new object[]{"All channels"}.Concat(_channels).ToArray();_channel.SelectedItem=_channels.FirstOrDefault(c=>c.Id==previous)??(object)"All channels";
            var rebuildId=(_rebuildChannel.SelectedItem as ChannelChoice)?.Id;_rebuildChannel.ItemsSource=_channels;_rebuildChannel.SelectedItem=_channels.FirstOrDefault(c=>c.Id==rebuildId)??_channels.FirstOrDefault();
            _loaded=true;HasUnsavedChanges=false;Refresh();_status.Text=$"{_scheduled.Count(e=>e.Scheduled&&e.End>DateTime.Now)} current events. Double-click an event for its contents, name and editing options.";
        }
        catch(Exception ex){_status.Text="Could not load events: "+ex.Message;}
        finally{_busy=false;_body.IsEnabled=true;}
    }
    private async Task Reload(){if(HasUnsavedChanges&&MessageBox.Show("Discard unsaved scheduler preferences?","Scheduler",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;await LoadAsync();}
    private void MoreOptions(){var dialog=new AutomaticOptionsWindow(_book.AutomaticEvents,_channels,_programs){Owner=Window.GetWindow(this)};if(dialog.ShowDialog()==true){_book.AutomaticEvents=dialog.Settings;HasUnsavedChanges=true;Refresh();_status.Text="Preferences ready. Save and apply to update schedules.";}}
    public bool SaveBeforeClosing()
    {
        if(_busy)return false;
        try{using var service=new ProgramImportService();var saved=Task.Run(()=>service.SaveSchedulerAsync(Copy(_book))).GetAwaiter().GetResult();_book=saved.Book;HasUnsavedChanges=false;return true;}
        catch(Exception ex){_status.Text=ex.Message;return false;}
    }
    private Task<bool> SaveAsync()=>ApplyDraft(Copy(_book));
    private async Task<bool> ApplyDraft(SchedulerPlaybook draft)
    {
        if(_busy)return false;
        using var activity = (Window.GetWindow(this) as MainWindow)?.TrackActivity();
        _busy=true;_body.IsEnabled=false;_status.Text="Checking events and updating schedules…";
        try
        {
            using var service=new ProgramImportService();var saved=await Task.Run(()=>service.SaveSchedulerAsync(draft));_book=saved.Book;HasUnsavedChanges=false;
            try{_scheduled=await Task.Run(()=>service.GetScheduledEventsAsync());}catch(Exception ex){_status.Text="Saved. Refresh events when the server is available: "+ex.Message;Refresh();return true;}
            Refresh();_status.Text=$"Saved and applied to {saved.Channels} channels.";
            if(saved.Notices.Length>0)MessageBox.Show(Window.GetWindow(this),string.Join("\n",saved.Notices.Take(12))+(saved.Notices.Length>12?"\nMore details are shown in the daily schedule tab.":""),"Daily schedule notices",MessageBoxButton.OK,MessageBoxImage.Information);
            return true;
        }
        catch(Exception ex){if(ex is SchedulerApplyException restore)_book=_book with{Revision=restore.RestoredRevision};_status.Text="Not applied: "+ex.Message;MessageBox.Show(Window.GetWindow(this),ex.Message,"Scheduler — not applied",MessageBoxButton.OK,MessageBoxImage.Information);return false;}
        finally{_busy=false;_body.IsEnabled=true;}
    }
    private async Task Rebuild(bool all)
    {
        if(_busy)return;if(HasUnsavedChanges){_status.Text="Save or reload scheduler preferences before rebuilding.";return;}
        if(!all&&_rebuildChannel.SelectedItem is not ChannelChoice){_status.Text="Choose a channel first.";return;}
        using var activity = (Window.GetWindow(this) as MainWindow)?.TrackActivity();
        _busy=true;_body.IsEnabled=false;_status.Text="Rebuilding schedules…";
        var selectedId=(_rebuildChannel.SelectedItem as ChannelChoice)?.Id;
        try{using var service=new ProgramImportService();var plans=await Task.Run(()=>service.RebuildSavedSchedulesAsync(true,all?null:selectedId,skipUnmanaged:all));_book=_store.Load();_scheduled=await Task.Run(()=>service.GetScheduledEventsAsync());Refresh();_status.Text=$"Rebuilt {plans.Count} channels.";}
        catch(Exception ex){_status.Text=ex.Message;}finally{_busy=false;_body.IsEnabled=true;}
    }
    private void AddRule(){var dialog=new SchedulerRuleWindow(_channels,_programs){Owner=Window.GetWindow(this)};if(dialog.ShowDialog()==true){_book.Continuity.Add(dialog.Rule);HasUnsavedChanges=true;Refresh();}}
    private void OpenSelected()
    {
        if(_busy||_events.SelectedItem is not ScheduledEventEntry entry)return;
        var dialog=new ScheduledEventDetailsWindow(entry,()=>{var names=new ScheduledEventNames().Load();foreach(var row in _scheduled)row.ApplyName(names);Filter();_status.Text="Event name saved. Schedule and playback unchanged.";}){Owner=Window.GetWindow(this)};
        if(dialog.ShowDialog()==true)EditEvent(entry);
    }
    private async Task RemoveSelected()
    {
        if(_busy||_events.SelectedItem is not ScheduledEventEntry row)return;
        var message=row.End>DateTime.Now?$"Remove {row.Name} and rebuild its channel? Regular programming will fill the opening. If it is playing, the current file finishes first.":$"Remove {row.Name} from the event list?";
        if(MessageBox.Show(Window.GetWindow(this),message,"Remove Event",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        var draft=Copy(_book);row.RemoveFrom(draft);await ApplyDraft(draft);
    }
    private void EditEvent(ScheduledEventEntry? entry)
    {
        if(_busy)return;
        try
        {
            var original=entry is null?new ScheduleEventRule{Flexible=true,Type="automatic",Hours=0,AutomaticOrder=true,Name="",Channel=(_channel.SelectedItem as ChannelChoice)?.Id??""}:Copy(entry.EditableRule());
            var dialog=new SchedulerEventWindow(original,_channels,_programs,async rule=>
            {
                if(entry is not null && JsonSerializer.Serialize(rule with{Name="",RequestedDate=original.RequestedDate,RequestedTime=original.RequestedTime})==JsonSerializer.Serialize(original with{Name=""}))
                {
                    new ScheduledEventNames().Save(rule.Channel,rule.Id,rule.Name);var labels=new ScheduledEventNames().Load();foreach(var row in _scheduled)row.ApplyName(labels);Filter();_status.Text="Event name saved. Schedule unchanged.";return true;
                }
                var draft=Copy(_book);var index=draft.Events.FindIndex(e=>e.Id==rule.Id);if(index<0)draft.Events.Add(rule);else draft.Events[index]=rule;
                if(!await ApplyDraft(draft))return false;
                new ScheduledEventNames().Save(rule.Channel,rule.Id,rule.Name);var names=new ScheduledEventNames().Load();foreach(var row in _scheduled)row.ApplyName(names);Filter();return true;
            }){Owner=Window.GetWindow(this)};dialog.ShowDialog();
        }
        catch(Exception ex){_status.Text=ex.Message;}
    }
}

internal sealed class ScheduledEventDetailsWindow : MetadataEditorWindow
{
    public ScheduledEventDetailsWindow(ScheduledEventEntry entry,Action renamed):base("Scheduled event",$"{entry.Channel} · {entry.Start:ddd MMM d, h:mm tt}–{entry.End:h:mm tt} · {entry.Source}",850,650)
    {
        var panel=new StackPanel();Body.Children.Add(SchedulerFields.Scroll(panel));
        var name=SchedulerFields.Field(panel,"Event name — leave blank to use show and movie titles",entry.ExplicitName);
        SchedulerFields.Label(panel,"Content name: "+entry.DefaultName);
        var result=new TextBlock{Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap};
        panel.Children.Add(Button("Save name",()=>{try{new ScheduledEventNames().Save(entry.ChannelId,entry.Id,name.Text);renamed();result.Text="Name saved. Schedule and playback unchanged.";}catch(Exception ex){result.Text=ex.Message;}}));panel.Children.Add(result);
        SchedulerFields.Label(panel,"Playback order");var list=new ListBox{ItemsSource=entry.Files.Select((f,i)=>$"{i+1}. {f.Label}  ·  {TimeSpan.FromMilliseconds(f.Duration):h\\:mm\\:ss}").ToArray(),MinHeight=180,MaxHeight=330};SchedulerLightItems.Apply(list);panel.Children.Add(list);
        if(entry.Warning.Length>0)SchedulerFields.Label(panel,entry.Warning);
        var edit=Button("Edit schedule…",()=>DialogResult=true);edit.IsEnabled=entry.Warning.Length==0&&entry.End>DateTime.Now;Footer.Children.Add(edit);
    }
}

internal sealed class SchedulerRuleWindow : MetadataEditorWindow
{
    public ContinuityRule Rule {get;private set;}=new();
    internal static readonly (int Flag,string Label)[] Blocks=[(1,"Morning"),(2,"Day"),(4,"Evening"),(8,"Night"),(16,"Late night")];
    internal static ComboBox Combo(StackPanel panel,string label,IEnumerable<object> values,int index=0)
    {panel.Children.Add(new TextBlock{Text=label,Foreground=Brushes.White,Margin=new Thickness(0,10,0,3)});var c=new ComboBox{ItemsSource=values.ToArray(),SelectedIndex=index,Foreground=Brushes.Black,MinHeight=28};SchedulerLightItems.Apply(c);panel.Children.Add(c);return c;}
    public SchedulerRuleWindow(ChannelChoice[] channels,ProgramInventoryRow[] programs):base("Episode continuity","Specific choices override the general default.",640,440)
    {
        var panel=new StackPanel();var show=Combo(panel,"Show",new object[]{"All shows"}.Concat(programs.Select(p=>(object)p.DisplayName)));
        var channel=Combo(panel,"Channel",new object[]{"All channels"}.Concat(channels.Cast<object>()));
        var order=Combo(panel,"Episode order",new object[]{"In order from a random start","Use existing order"});
        panel.Children.Add(new TextBlock{Text="Time blocks — none selected means all",Foreground=Brushes.White,Margin=new Thickness(0,12,0,5)});
        var boxes=Blocks.Select(b=>new CheckBox{Content=b.Label,Tag=b.Flag,Foreground=Brushes.White,Margin=new Thickness(5)}).ToArray();var wrap=new WrapPanel();foreach(var b in boxes)wrap.Children.Add(b);panel.Children.Add(wrap);Body.Children.Add(panel);
        Footer.Children.Add(Button("Save",()=>{Rule=new(){Program=show.SelectedIndex<=0?null:programs[show.SelectedIndex-1].Edit.LibraryFolder,Channel=channel.SelectedIndex<=0?null:channels[channel.SelectedIndex-1].Id,InOrder=order.SelectedIndex==0,Blocks=boxes.Where(b=>b.IsChecked==true).Sum(b=>(int)b.Tag)};DialogResult=true;}));
    }
}

internal static class SchedulerLightItems
{
    internal static void Apply(ItemsControl control, string displayPath = ".")
    {
        var dark = control is ListBox;
        var foreground = dark ? Brushes.White : Brushes.Black;
        control.Foreground = foreground;
        if(dark){
            control.SetResourceReference(FrameworkElement.StyleProperty,"AdminDarkListBox");
            control.Background=new SolidColorBrush(Color.FromRgb(32,37,42));control.BorderBrush=new SolidColorBrush(Color.FromRgb(89,97,104));
            control.Resources[SystemColors.ControlBrushKey]=control.Background;
            control.Resources[SystemColors.WindowBrushKey]=control.Background;
        }
        // MainWindow's white TextBlock style otherwise wins over inherited control text colors.
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(displayPath));
        text.SetValue(TextBlock.ForegroundProperty, foreground);
        control.ItemTemplate = new DataTemplate { VisualTree = text };
        var highlight = new SolidColorBrush(dark ? Color.FromRgb(23,59,104) : Color.FromRgb(210, 230, 250));
        control.Resources[SystemColors.HighlightBrushKey] = highlight;
        control.Resources[SystemColors.HighlightTextBrushKey] = foreground;
        control.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = highlight;
        control.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = foreground;
    }
}
