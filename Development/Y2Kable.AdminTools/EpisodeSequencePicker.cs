using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Y2Kable.AdminTools;

internal sealed record EpisodeChoice(string Id,string Label,int? Season){public override string ToString()=>Label;}
internal sealed class EpisodeSequencePicker : Grid
{
    internal readonly ListBox Available=new(){SelectionMode=SelectionMode.Extended,MinHeight=170};
    internal readonly ListBox Selected=new(){SelectionMode=SelectionMode.Extended,MinHeight=170};
    internal readonly ComboBox Season=new(){MinWidth=125};
    internal readonly TextBox Search=new(){MinWidth=150,ToolTip="Search episode title or number"};
    private readonly ObservableCollection<EpisodeChoice> _selected=[];
    private EpisodeChoice[] _available=[];
    private bool _updating;
    public string[] ItemIds=>_selected.Select(e=>e.Id).ToArray();
    public EpisodeSequencePicker()
    {
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=new GridLength(220)});
        ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var header=new DockPanel{Margin=new Thickness(0,8,0,8)};SetColumnSpan(header,4);Children.Add(header);
        var filters=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(filters,Dock.Right);
        filters.Children.Add(Season);filters.Children.Add(new TextBlock{Text="Search",Foreground=System.Windows.Media.Brushes.White,Margin=new Thickness(12,4,6,0)});filters.Children.Add(Search);header.Children.Add(filters);
        header.Children.Add(new TextBlock{Text="Specific episodes",Foreground=System.Windows.Media.Brushes.White,VerticalAlignment=VerticalAlignment.Center});
        Add(new TextBlock{Text="Available episodes",Foreground=System.Windows.Media.Brushes.White},1,0);
        Add(new TextBlock{Text="Selected episodes — playback order",Foreground=System.Windows.Media.Brushes.White},1,2);
        SchedulerLightItems.Apply(Available);SchedulerLightItems.Apply(Selected);SchedulerLightItems.Apply(Season);
        Add(Available,2,0);Add(Selected,2,2);Selected.ItemsSource=_selected;
        var transfer=new StackPanel{VerticalAlignment=VerticalAlignment.Center};Add(transfer,2,1);
        transfer.Children.Add(Action("Add →",AddSelected));transfer.Children.Add(Action("← Remove",RemoveSelected));
        var order=new StackPanel{VerticalAlignment=VerticalAlignment.Center};Add(order,2,3);
        order.Children.Add(Action("Move Up",()=>Move(-1)));order.Children.Add(Action("Move Down",()=>Move(1)));order.Children.Add(Action("Clear All",()=>{_selected.Clear();Filter();}));
        Available.MouseDoubleClick+=(_,e)=>{if(FindItem(e.OriginalSource as DependencyObject) is ListBoxItem item && item.DataContext is EpisodeChoice choice){AddItems([choice]);e.Handled=true;}};
        Season.SelectionChanged+=(_,_)=>{if(!_updating)Filter();};Search.TextChanged+=(_,_)=>Filter();
    }
    private static ListBoxItem? FindItem(DependencyObject? d)
    {
        while(d is not null && d is not ListBoxItem)d=d is System.Windows.Media.Visual || d is System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d):LogicalTreeHelper.GetParent(d);
        return d as ListBoxItem;
    }
    private void Add(UIElement child,int row,int col){SetRow(child,row);SetColumn(child,col);Children.Add(child);}
    private static Button Action(string text,Action click){var b=new Button{Content=text,Foreground=System.Windows.Media.Brushes.Black,Padding=new Thickness(9,6,9,6),Margin=new Thickness(5)};b.Click+=(_,_)=>click();return b;}
    public void SetAvailable(IEnumerable<EpisodeChoice> choices,bool reset=false,IEnumerable<string>? initial=null)
    {
        _available=choices.DistinctBy(c=>c.Id).ToArray();
        if(reset)
        {
            _selected.Clear();
            foreach(var id in initial??[]){var c=_available.FirstOrDefault(c=>c.Id==id);_selected.Add(c??new(id,"Unavailable episode — "+id,null));}
        }
        var previous=Season.SelectedItem;_updating=true;
        Season.ItemsSource=new object[]{"All seasons"}.Concat(_available.Where(c=>c.Season.HasValue).Select(c=>c.Season!.Value).Distinct().OrderBy(n=>n).Cast<object>()).ToArray();
        Season.SelectedItem=previous is int n && Season.Items.Contains(n)?n:"All seasons";_updating=false;Filter();
    }
    public void Filter()=>Available.ItemsSource=_available.Where(c=>!_selected.Any(s=>s.Id==c.Id) && (Season.SelectedItem is not int season || c.Season==season) && c.Label.Contains(Search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
    public void AddItems(IEnumerable<EpisodeChoice> choices){foreach(var c in choices.ToArray())if(!_selected.Any(s=>s.Id==c.Id))_selected.Add(c);Filter();}
    public void AddSelected()=>AddItems(Available.SelectedItems.Cast<EpisodeChoice>());
    public void RemoveSelected(){foreach(var c in Selected.SelectedItems.Cast<EpisodeChoice>().ToArray())_selected.Remove(c);Filter();}
    public void Move(int direction)
    {
        var picked=Selected.SelectedItems.Cast<EpisodeChoice>().ToHashSet();
        if(direction<0){for(int i=1;i<_selected.Count;i++)if(picked.Contains(_selected[i])&&!picked.Contains(_selected[i-1]))_selected.Move(i,i-1);}
        else {for(int i=_selected.Count-2;i>=0;i--)if(picked.Contains(_selected[i])&&!picked.Contains(_selected[i+1]))_selected.Move(i,i+1);}
        foreach(var c in picked)if(!Selected.SelectedItems.Contains(c))Selected.SelectedItems.Add(c);
    }
}
