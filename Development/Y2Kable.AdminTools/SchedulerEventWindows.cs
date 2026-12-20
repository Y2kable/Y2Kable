using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal static class SchedulerFields
{
    internal static TextBlock Label(Panel parent,string text)
    {
        var label=new TextBlock{Text=text,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,5)};parent.Children.Add(label);return label;
    }
    internal static CheckBox[] Checks(Panel parent,string label,(int Flag,string Label)[] choices,int mask)
    {
        Label(parent,label);var row=new WrapPanel();parent.Children.Add(row);
        var boxes=choices.Select(c=>new CheckBox{Content=c.Label,Tag=c.Flag,IsChecked=(mask&c.Flag)!=0,Foreground=Brushes.White,Margin=new Thickness(0,3,12,3)}).ToArray();foreach(var box in boxes)row.Children.Add(box);return boxes;
    }
    internal static int Mask(CheckBox[] boxes)=>boxes.Where(b=>b.IsChecked==true).Sum(b=>(int)b.Tag);
    internal static readonly (int Flag,string Label)[] Days=Enumerable.Range(0,7).Select(d=>(1<<d,((DayOfWeek)d).ToString()[..3])).ToArray();
    internal static TextBox Field(Panel parent,string label,string value)
    {
        Label(parent,label);var input=new TextBox{Text=value,Foreground=Brushes.Black,Padding=new Thickness(5),MinHeight=28};parent.Children.Add(input);return input;
    }
    internal static ScrollViewer Scroll(UIElement content)=>new(){Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
}

internal sealed class AutomaticOptionsWindow : MetadataEditorWindow
{
    public AutomaticEventSettings Settings {get;private set;}
    private readonly ChannelChoice[] _channels;
    private readonly ProgramInventoryRow[] _programs;
    private Action _read=()=>{};
    public AutomaticOptionsWindow(AutomaticEventSettings settings,ChannelChoice[] channels,ProgramInventoryRow[] programs)
        :base("Automatic event options","Every choice is optional. Unselected settings mean Automatic.",900,690)
    {
        Settings=SchedulerView.Copy(settings);_channels=channels;_programs=programs.DistinctBy(p=>p.Edit.LibraryFolder,StringComparer.OrdinalIgnoreCase).ToArray();
        Footer.Children.Add(Button("Reset to automatic",()=>{Settings=Settings.Reset();Render();}));
        Footer.Children.Add(Button("Use these options",()=>{_read();Settings.Validate();DialogResult=true;}));Render();
    }
    private void Render()
    {
        Body.Children.Clear();var tabs=new TabControl{Background=Gunmetal,Foreground=Brushes.Black};Body.Children.Add(tabs);
        StackPanel Tab(string name){var panel=new StackPanel{Margin=new Thickness(10)};tabs.Items.Add(new TabItem{Header=name,Content=SchedulerFields.Scroll(panel),Background=Silver,Foreground=Brushes.Black});return panel;}
        var general=Tab("General");SchedulerFields.Label(general,"Unchecked choices are left to the scheduler. Reset clears all extras and keeps the main On/Off and How often settings.");
        var types=SchedulerFields.Checks(general,"Event types — none selected = Automatic",[(1,"Mini marathon"),(2,"Heavy marathon"),(4,"Build to a movie")],Settings.Types.Aggregate(0,(m,t)=>m|(t=="mini"?1:t=="heavy"?2:4)));
        var days=SchedulerFields.Checks(general,"Days — none selected = Automatic",SchedulerFields.Days,Settings.Days);
        var blocks=SchedulerFields.Checks(general,"When events may start — none selected = Automatic (favor Day / Evening)",SchedulerRuleWindow.Blocks,Settings.Blocks);
        var order=new CheckBox{Content="Follow the show's episode order for marathons",IsChecked=Settings.FollowShowEpisodeOrder,Foreground=Brushes.White,Margin=new Thickness(0,16,0,4)};general.Children.Add(order);
        SchedulerFields.Label(general,"Paired and sequential shows play in order; other shows stay random. Unchecked uses random episode groups. Movie lead-ins keep their story order.");
        SchedulerFields.Label(general,"Events can finish after their start block. Each file still obeys its program’s time restrictions. Movie nights are available under Custom Events.");
        var channelTab=Tab("Channels");SchedulerFields.Label(channelTab,"Channel preferences change the chance of receiving an event from the shared total. They never add extra events. Automatic gives a normal share; Disabled excludes the channel. Blank day/time selections follow General.");
        var rows=new List<(ChannelChoice Channel,ComboBox Frequency,CheckBox[] Days,CheckBox[] Blocks)>();
        foreach(var channel in _channels)
        {
            var pref=Settings.ChannelPreferences.FirstOrDefault(c=>c.Channel==channel.Id);
            var panel=new StackPanel{Margin=new Thickness(8)};channelTab.Children.Add(new Border{Child=panel,BorderBrush=Silver,BorderThickness=new Thickness(0,0,0,1)});
            var disabled=pref?.Disabled==true || (Settings.Channels.Length>0&&!Settings.Channels.Contains(channel.Id!));
            var frequency=SchedulerRuleWindow.Combo(panel,channel+" — chance of receiving an event",new[]{"Automatic"}.Concat(SchedulerView.FrequencyLabels).Append("Disabled").Cast<object>().ToArray(),disabled?6:pref?.Frequency is {} f?SchedulerView.FrequencyIndex(f)+1:0);
            var d=SchedulerFields.Checks(panel,"Days",SchedulerFields.Days,pref?.Days??0);
            var b=SchedulerFields.Checks(panel,"Start blocks",SchedulerRuleWindow.Blocks,pref?.Blocks??0);rows.Add((channel,frequency,d,b));
        }
        var showTab=Tab("Shows");SchedulerFields.Label(showTab,"This changes which show is picked when an event happens. It does not create extra events or change ordinary programming weights.");
        var shows=new List<(string Path,ComboBox Choice)>();int[] weights=[50,0,10,25,50,75,100];
        foreach(var program in _programs)
        {
            var found=Settings.ShowPreferences.FirstOrDefault(p=>p.Key.Equals(program.Edit.LibraryFolder,StringComparison.OrdinalIgnoreCase));
            var index=found.Key is null?0:Array.IndexOf(weights,found.Value,1);
            var pref=SchedulerRuleWindow.Combo(showTab,program.DisplayName,new object[]{"Automatic","Exclude from automatic events","Seldom picked","Less likely","Normal","Favored","Strongly favored"},Math.Max(0,index));
            shows.Add((program.Edit.LibraryFolder,pref));
        }
        AdminTabs.Apply(tabs);
        _read=()=>
        {
            Settings.Types=types.Where(b=>b.IsChecked==true).Select(b=>(int)b.Tag==1?"mini":(int)b.Tag==2?"heavy":"build-to-movie").ToArray();Settings.Days=SchedulerFields.Mask(days);Settings.Blocks=SchedulerFields.Mask(blocks);Settings.Channels=[];
            Settings.ChannelPreferences=rows.Where(r=>r.Frequency.SelectedIndex>0||SchedulerFields.Mask(r.Days)>0||SchedulerFields.Mask(r.Blocks)>0).Select(r=>new AutomaticChannelPreference{Channel=r.Channel.Id!,Disabled=r.Frequency.SelectedIndex==6,Frequency=r.Frequency.SelectedIndex is >0 and <6?SchedulerView.FrequencyValue(r.Frequency.SelectedIndex-1):null,Days=SchedulerFields.Mask(r.Days),Blocks=SchedulerFields.Mask(r.Blocks)}).ToList();
            Settings.ShowPreferences=shows.Where(s=>s.Choice.SelectedIndex>0).ToDictionary(s=>s.Path,s=>weights[s.Choice.SelectedIndex],StringComparer.OrdinalIgnoreCase);
            Settings.FollowShowEpisodeOrder=order.IsChecked==true;Settings.EpisodeOrder=null;Settings.ShowOrders.Clear();
        };
    }
}

internal sealed class SchedulerEventWindow : MetadataEditorWindow
{
    public ScheduleEventRule Rule {get;private set;}
    private sealed record FileChoice(string Id,string Label,ProgramItemKind Kind){public override string ToString()=>Label;}
    public SchedulerEventWindow(ScheduleEventRule original,ChannelChoice[] channels,ProgramInventoryRow[] programs,Func<ScheduleEventRule,Task<bool>>? save=null)
        :base("Custom event","Pick a channel and the details you care about. Everything else can be Automatic.",1080,820)
    {
        programs=programs.DistinctBy(p=>p.Edit.LibraryFolder,StringComparer.OrdinalIgnoreCase).ToArray();
        Rule=original;var panel=new StackPanel();Body.Children.Add(SchedulerFields.Scroll(panel));
        var error=new TextBlock{Foreground=Brushes.LightSalmon,TextWrapping=TextWrapping.Wrap};
        var name=SchedulerFields.Field(panel,"Name — optional",original.Name=="New event"?"":original.Name);
        var channel=SchedulerRuleWindow.Combo(panel,"Channel",new object[]{"Choose a channel…"}.Concat(channels.Cast<object>()),Math.Max(0,Array.FindIndex(channels,c=>c.Id==original.Channel)+1));
        var types=new[]{"automatic","mini","heavy","movie-night","movies","build-to-movie","episodes"};
        var type=SchedulerRuleWindow.Combo(panel,"Event type",new object[]{"Automatic","Mini marathon","Heavy marathon","Movie night — one movie","Movie marathon","Build to a movie","Specific episodes"},Math.Max(0,Array.IndexOf(types,original.Type)));
        SchedulerFields.Label(panel,"Date — optional; blank chooses a date in the next two weeks");
        var date=new DatePicker{SelectedDate=original.Resolved?original.Start.Date:original.Flexible?original.RequestedDate:original.Start.Date,Foreground=Brushes.Black,MinHeight=28};panel.Children.Add(date);
        var days=SchedulerFields.Checks(panel,"Day preference — optional",SchedulerFields.Days,original.Days);
        var blocks=SchedulerFields.Checks(panel,"Start block — optional",SchedulerRuleWindow.Blocks,original.Blocks);
        var exact=SchedulerFields.Field(panel,"Exact start time — optional (e.g. 21:00)",original.Resolved?original.Start.ToString("HH:mm:ss"):original.Flexible?original.RequestedTime?.ToString(@"hh\:mm")??"":original.Start.ToString("HH:mm"));
        var duration=SchedulerFields.Field(panel,"Duration in hours — optional; selected episodes / a single movie use their own length",original.Flexible&&original.Resolved?"":original.Hours>0?original.Hours.ToString():"");
        var order=SchedulerRuleWindow.Combo(panel,"Episode order",new object[]{"Automatic","Random","In order"},original.AutomaticOrder?0:original.InOrder?2:1);
        SchedulerFields.Label(panel,"Show / movie pool — optional; no selection uses this channel’s eligible programming");
        var pool=new ListBox{SelectionMode=SelectionMode.Extended,Height=115};SchedulerLightItems.Apply(pool,"DisplayName");panel.Children.Add(pool);
        var movie=SchedulerRuleWindow.Combo(panel,"Movie — optional; Automatic chooses an eligible one",new object[]{"Automatic"});
        void MovieState(){movie.IsEnabled=types[type.SelectedIndex] is "automatic" or "movie-night" or "build-to-movie";if(!movie.IsEnabled)movie.SelectedIndex=0;}
        type.SelectionChanged+=(_,_)=>MovieState();MovieState();
        var episodes=new EpisodeSequencePicker();panel.Children.Add(episodes);
        SchedulerFields.Label(panel,"Add episodes on the left. The list on the right plays from top to bottom.");panel.Children.Add(error);
        var catalog=programs.ToDictionary(p=>p.Edit.LibraryFolder,p=>ArchiveSchedulerLibrary.Manifest(p));
        bool updating=false;
        void RefreshFiles(bool initial=false)
        {
            var selected=pool.SelectedItems.Cast<ProgramInventoryRow>().ToArray();
            var eligible=pool.Items.Cast<ProgramInventoryRow>().Where(p=>selected.Length==0||selected.Contains(p));
            var choices=eligible.SelectMany(p=>(catalog[p.Edit.LibraryFolder]?.Items??[]).Where(i=>i.Enabled&&AiringFrequency.Resolve(catalog[p.Edit.LibraryFolder]!.Tags,i.Tags??[],i.Season)>0).OrderBy(i=>i.Season).ThenBy(i=>i.Episode).Select(i=>new FileChoice(i.Id,$"{p.DisplayName} · S{i.Season:00}E{i.Episode:00} · {i.Title}",i.Kind))).ToArray();
            var previous=initial?original.EpisodeItemIds:episodes.ItemIds;
            if(initial && previous.Length==0 && original.Resolved && original.ResolvedItemIds.Length>0 && original.ResolvedItemIds.All(id=>catalog.Values.Any(m=>m?.Items.Any(i=>i.Id==id&&i.Kind==ProgramItemKind.Episode)==true)))
                previous=original.ResolvedItemIds.Distinct().ToArray();
            var movieId=initial?original.MovieItemId:(movie.SelectedItem as FileChoice)?.Id;
            episodes.SetAvailable(eligible.SelectMany(p=>(catalog[p.Edit.LibraryFolder]?.Items??[]).Where(i=>i.Enabled && i.Kind==ProgramItemKind.Episode && AiringFrequency.Resolve(catalog[p.Edit.LibraryFolder]!.Tags,i.Tags??[],i.Season)>0).OrderBy(i=>i.Season).ThenBy(i=>i.Episode).Select(i=>new EpisodeChoice(i.Id,$"{p.DisplayName} · S{i.Season:00}E{i.Episode:00} · {i.Title}",i.Season))),initial,previous);
            movie.ItemsSource=new object[]{"Automatic"}.Concat(choices.Where(c=>c.Kind==ProgramItemKind.Movie)).ToArray();movie.SelectedIndex=0;
            if(movieId is not null)movie.SelectedItem=movie.Items.OfType<FileChoice>().FirstOrDefault(c=>c.Id==movieId)??(object)"Automatic";
        }
        void RefreshPool(bool initial=false)
        {
            updating=true;var id=(channel.SelectedItem as ChannelChoice)?.Id;
            pool.ItemsSource=programs.Where(p=>p.Edit.EffectiveChannels.Any(c=>c.ChannelId==id)).ToArray();
            if(initial)foreach(var p in pool.Items.Cast<ProgramInventoryRow>().Where(p=>original.Programs.Contains(p.Edit.LibraryFolder,StringComparer.OrdinalIgnoreCase)))pool.SelectedItems.Add(p);
            updating=false;RefreshFiles(initial);
        }
        channel.SelectionChanged+=(_,_)=>{episodes.SetAvailable([],true);RefreshPool();};pool.SelectionChanged+=(_,_)=>{if(!updating)RefreshFiles();};RefreshPool(true);
        string ContentFingerprint()=>System.Text.Json.JsonSerializer.Serialize(new{Type=type.SelectedIndex,Hours=duration.Text,Order=order.SelectedIndex,Pool=pool.SelectedItems.Cast<ProgramInventoryRow>().Select(p=>p.Edit.LibraryFolder).OrderBy(p=>p).ToArray(),Movie=(movie.SelectedItem as FileChoice)?.Id,Episodes=episodes.ItemIds});
        var initialContent=ContentFingerprint();
        var saving=false;
        Closing+=(_,e)=>{if(saving)e.Cancel=true;};
        Footer.Children.Add(Button("Save event",async()=>
        {
            if(saving)return;
            try
            {
                if(channel.SelectedItem is not ChannelChoice picked)throw new InvalidDataException("Choose a channel.");
                TimeSpan? time=null;if(!string.IsNullOrWhiteSpace(exact.Text)){if(!TimeSpan.TryParseExact(exact.Text.Trim(),new[]{@"h\:mm",@"hh\:mm",@"hh\:mm\:ss"},System.Globalization.CultureInfo.InvariantCulture,out var parsed)||parsed>=TimeSpan.FromDays(1))throw new InvalidDataException("Enter a start time as HH:mm, or leave it blank for Automatic.");time=parsed;}
                var hours=string.IsNullOrWhiteSpace(duration.Text)?0:double.TryParse(duration.Text,out var parsedHours)?parsedHours:throw new InvalidDataException("Enter a number of hours, or leave duration blank.");
                var selectedIds=episodes.ItemIds;
                if(type.SelectedIndex==6&&selectedIds.Length==0)throw new InvalidDataException("Select the episodes, or choose Automatic event type.");
                if(types[type.SelectedIndex] is "movie-night" or "movies" or "build-to-movie" && selectedIds.Length>0)throw new InvalidDataException("Clear the episode selection for a movie event. Build to a movie selects its lead-in from the saved placement.");
                Rule=original with{Flexible=true,Automatic=false,Resolved=false,ResolvedItemIds=[],ResolvedDurations=[],Name=name.Text.Trim(),Channel=picked.Id!,Type=types[type.SelectedIndex],RequestedDate=date.SelectedDate,RequestedTime=time,Days=SchedulerFields.Mask(days),Blocks=SchedulerFields.Mask(blocks),Hours=hours,AutomaticOrder=order.SelectedIndex==0,InOrder=order.SelectedIndex==2,Programs=pool.SelectedItems.Cast<ProgramInventoryRow>().Select(p=>p.Edit.LibraryFolder).ToArray(),MovieItemId=(movie.SelectedItem as FileChoice)?.Id,EpisodeItemIds=selectedIds};
                if(selectedIds.Length>0)Rule=Rule with{Programs=catalog.Where(p=>p.Value?.Items.Any(i=>selectedIds.Contains(i.Id))==true).Select(p=>p.Key).ToArray()};
                if(original.Resolved && initialContent==ContentFingerprint() && picked.Id==original.Channel && date.SelectedDate is {} exactDate && time is {} exactTime)
                {
                    var start=exactDate.Date+exactTime;
                    Rule=Rule with{Resolved=true,ResolvedItemIds=original.ResolvedItemIds,ResolvedDurations=original.ResolvedDurations,EpisodeItemIds=original.EpisodeItemIds,Programs=original.Programs,Start=start,Hours=original.Hours,Expires=start.AddHours(original.Hours)};
                }
                new SchedulerPlaybook{Events=[Rule]}.Validate();
                if(save is not null)
                {
                    saving=true;Body.IsEnabled=false;Footer.IsEnabled=false;error.Text="Checking availability and conflicts…";
                    bool accepted;
                    try{accepted=await save(Rule);}finally{saving=false;Body.IsEnabled=true;Footer.IsEnabled=true;}
                    if(!accepted){error.Text="Not saved. Your choices are still here; adjust the event and try again.";return;}
                }
                DialogResult=true;
            }
            catch(Exception ex){error.Text=ex.Message;}
        }));
    }
}
