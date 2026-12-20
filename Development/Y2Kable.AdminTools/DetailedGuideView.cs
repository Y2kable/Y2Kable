using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public sealed class DetailedGuideView:UserControl
{
    readonly Grid rows=new();readonly Grid timeRow=new();readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(15)};
    readonly ComboBox zoom=new(){ItemsSource=new[]{30,60,120},SelectedIndex=1,MinWidth=85};
    DateTimeOffset from=DateTimeOffset.Now;AdminGuideChannel[] data=[];bool busy,pending;CancellationTokenSource? cancel;
    public DetailedGuideView()
    {
        Foreground=Brushes.White;Margin=new(16);
        SchedulerLightItems.Apply(zoom);
        var grid=new Grid();grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new());grid.RowDefinitions.Add(new(){Height=GridLength.Auto});Content=grid;
        var header=new StackPanel();header.Children.Add(new TextBlock{Text="DETAILED ADMIN GUIDE",FontSize=23,FontWeight=FontWeights.Bold});
        header.Children.Add(new TextBlock{Text="Read-only schedule. Gold tiles are filler; gray tiles are bumpers. Click a tile for details. Use the mouse wheel to scroll; zoom in to inspect short entries.",TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)});
        var actions=new WrapPanel();header.Children.Add(actions);
        actions.Children.Add(CommercialUi.Button("Earlier",()=>{from=from.AddMinutes(-(int)zoom.SelectedItem);_=Refresh();}));
        actions.Children.Add(CommercialUi.Button("Now",()=>{from=DateTimeOffset.Now;_=Refresh();}));
        actions.Children.Add(CommercialUi.Button("Later",()=>{from=from.AddMinutes((int)zoom.SelectedItem);_=Refresh();}));
        actions.Children.Add(new TextBlock{Text="Minutes shown: ",VerticalAlignment=VerticalAlignment.Center});actions.Children.Add(zoom);
        actions.Children.Add(CommercialUi.Button("Refresh",()=>_=Refresh()));zoom.SelectionChanged+=(_,_)=>_=Refresh();grid.Children.Add(header);
        var scroll=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=rows};Grid.SetRow(scroll,2);grid.Children.Add(scroll);
        // The time ruler stays outside vertical scrolling but shares the exact
        // body width and horizontal offset, including the scrollbar gutter.
        var timeScroll=new ScrollViewer{Height=34,HorizontalAlignment=HorizontalAlignment.Left,HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,IsHitTestVisible=false,Focusable=false,Content=timeRow};
        timeRow.SetBinding(WidthProperty,new System.Windows.Data.Binding(nameof(ActualWidth)){Source=rows});
        timeScroll.SetBinding(WidthProperty,new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportWidth)){Source=scroll});
        scroll.ScrollChanged+=(_,_)=>timeScroll.ScrollToHorizontalOffset(scroll.HorizontalOffset);
        Grid.SetRow(timeScroll,1);grid.Children.Add(timeScroll);Grid.SetRow(status,3);grid.Children.Add(status);
        timer.Tick+=(_,_)=>{if(!busy)_=Refresh();};IsVisibleChanged+=(_,_)=>{if(IsVisible){timer.Start();_=Refresh();}else{timer.Stop();cancel?.Cancel();}};Unloaded+=(_,_)=>{timer.Stop();cancel?.Cancel();};
    }
    async Task Refresh()
    {
        if(!IsVisible)return;
        if(busy){pending=true;cancel?.Cancel();return;}
        using var activity = (Window.GetWindow(this) as MainWindow)?.TrackActivity();
        busy=true;pending=false;cancel=new();
        var start=from;var minutes=(int)zoom.SelectedItem;
        status.Text="Reading schedules…";
        try{var loaded=await DetailedGuideService.Load(Y2KableRuntimeConfig.Load(),start,start.AddMinutes(minutes),cancel.Token);if(cancel.IsCancellationRequested)return;data=loaded;Draw(start,minutes);status.Text=$"Updated {DateTime.Now:t}. Actual schedule entries; no playback or rotation changes.";}
        catch(OperationCanceledException){}catch(Exception ex){status.Text="Refresh failed; previously displayed data may be out of date. "+ex.Message;}
        finally{cancel.Dispose();cancel=null;busy=false;if(pending&&IsVisible)_=Refresh();}
    }
    void Draw(DateTimeOffset start,int minutes)
    {
        rows.Children.Clear();rows.RowDefinitions.Clear();rows.ColumnDefinitions.Clear();rows.MinWidth=900;
        rows.ColumnDefinitions.Add(new(){Width=new(180)});rows.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
        timeRow.Children.Clear();timeRow.ColumnDefinitions.Clear();timeRow.ColumnDefinitions.Add(new(){Width=new(180)});timeRow.ColumnDefinitions.Add(new());
        var times=new Grid();for(int i=0;i<4;i++){times.ColumnDefinitions.Add(new());var text=new TextBlock{Text=start.AddMinutes(minutes*i/4d).ToString("ddd h:mm tt"),Margin=new(6),FontWeight=FontWeights.Bold};Grid.SetColumn(text,i);times.Children.Add(text);}Grid.SetColumn(times,1);timeRow.Children.Add(times);
        for(int i=0;i<data.Length;i++){
            var row=data[i];rows.RowDefinitions.Add(new(){Height=new(64)});
            var label=new TextBlock{Text=row.Name,TextWrapping=TextWrapping.Wrap,Margin=new(8),VerticalAlignment=VerticalAlignment.Center};Grid.SetRow(label,i);rows.Children.Add(label);
            var canvas=new Canvas{Background=CommercialUi.Dark,ClipToBounds=true,Focusable=true,ToolTip="Click to inspect entries at this time"};Grid.SetColumn(canvas,1);Grid.SetRow(canvas,i);rows.Children.Add(canvas);
            void Layout(){canvas.Children.Clear();double width=canvas.ActualWidth;if(width<=0)return;
                if(row.Error is {} error){canvas.Children.Add(new TextBlock{Text=error,Foreground=Brushes.Gold,TextWrapping=TextWrapping.Wrap,Width=width,Margin=new(5)});return;}
                foreach(var entry in row.Entries){double left=Math.Max(0,(entry.Start-start.ToUnixTimeMilliseconds())/(minutes*60000d)*width);double right=Math.Min(width,(entry.Stop-start.ToUnixTimeMilliseconds())/(minutes*60000d)*width);if(right<=left)continue;
                    var color=entry.Kind.Contains("Filler")?Color.FromRgb(137,105,24):entry.Kind=="Bumper"?Color.FromRgb(96,102,108):entry.Category switch{"movies"=>Color.FromRgb(115,80,149),"sports"=>Color.FromRgb(47,123,45),"kids"=>Color.FromRgb(79,134,190),_=>Color.FromRgb(23,59,104)};
                    var tile=new Border{Width=right-left,Height=62,Background=new SolidColorBrush(color),BorderBrush=Brushes.Gray,BorderThickness=new(.5),IsHitTestVisible=false,ClipToBounds=true};
                    if(right-left>30)tile.Child=new TextBlock{Text=entry.Name,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(4),VerticalAlignment=VerticalAlignment.Center};Canvas.SetLeft(tile,left);canvas.Children.Add(tile);
                }}
            canvas.SizeChanged+=(_,_)=>Layout();canvas.Loaded+=(_,_)=>Layout();
            canvas.MouseLeftButtonUp+=(_,e)=>{
                var x=e.GetPosition(canvas).X;var at=start.ToUnixTimeMilliseconds()+x/Math.Max(1,canvas.ActualWidth)*minutes*60000;
                var tolerance=4/Math.Max(1,canvas.ActualWidth)*minutes*60000;
                var near=row.Entries.Where(p=>p.Start<=at+tolerance&&p.Stop>at-tolerance).ToArray();
                if(near.Length==1)Details(canvas,near[0]);else if(near.Length>1){var menu=new ContextMenu();foreach(var p in near){var item=new MenuItem{Header=DateTimeOffset.FromUnixTimeMilliseconds(p.Start).ToLocalTime().ToString("HH:mm:ss")+" · "+p.Name};item.Click+=(_,_)=>Details(canvas,p);menu.Items.Add(item);}canvas.ContextMenu=menu;menu.IsOpen=true;}
            };
        }
    }
    static void Details(FrameworkElement target,AdminGuideEntry entry)
    {
        var popup=new System.Windows.Controls.Primitives.Popup{PlacementTarget=target,Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint,StaysOpen=false,AllowsTransparency=true};
        var panel=new StackPanel{MaxWidth=420,Margin=new(12)};panel.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,Brushes.White);
        panel.Children.Add(new TextBlock{Text=entry.Name,FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.Wrap});
        if(!string.IsNullOrWhiteSpace(entry.EpisodeTitle))panel.Children.Add(new TextBlock{Text="Episode: "+entry.EpisodeTitle,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)});
        panel.Children.Add(new TextBlock{Text=$"File: {(entry.File.Length==0?"Not available":System.IO.Path.GetFileName(entry.File))}\nType: {entry.Kind}\nDuration: {TimeSpan.FromMilliseconds(entry.Stop-entry.Start)}\nStart: {DateTimeOffset.FromUnixTimeMilliseconds(entry.Start).ToLocalTime():G}\nEnd: {DateTimeOffset.FromUnixTimeMilliseconds(entry.Stop).ToLocalTime():G}",TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)});
        panel.Children.Add(CommercialUi.Button("Close",()=>popup.IsOpen=false));popup.Child=new Border{Background=CommercialUi.Dark,BorderBrush=Brushes.Silver,BorderThickness=new(1),Child=panel};popup.IsOpen=true;
    }
}
