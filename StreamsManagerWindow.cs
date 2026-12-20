using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Interop;
using Y2Kable.Core;

namespace Y2Kable.Shared;

public sealed class StreamsManagerWindow : Window
{
    public StreamsManagerView View { get; }
    public StreamsManagerWindow(Func<StreamsRequest,Task<StreamsSnapshot>> operation,bool requirePin)
    {
        Title="External Video";Width=820;Height=590;MinWidth=540;MinHeight=440;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=StreamsManagerView.Panel;
        Content=View=new StreamsManagerView(operation,requirePin);
        Loaded+=(_,_)=>View.SetActive(true);Closed+=(_,_)=>View.Dispose();
    }
}

public sealed class StreamsManagerView : UserControl, IDisposable
{
    public static readonly Brush Panel=Brush("#343a40");
    readonly Func<StreamsRequest,Task<StreamsSnapshot>> send;
    readonly bool requirePin;
    readonly StackPanel auth=new();
    readonly PasswordBox password=new(){MinHeight=30};
    readonly Grid editor=new();
    readonly DataGrid list=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,RowHeaderWidth=0,Background=Brush("#2c3237"),Foreground=Brushes.White,BorderBrush=Brush("#596168"),RowBackground=Panel,AlternatingRowBackground=Panel,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Brush("#596168"),MinRowHeight=36};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0),Foreground=Brushes.White};
    readonly TextBlock empty=new(){Text="No external videos yet.",Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    readonly Button add,edit,delete,unlock;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(5)};
    StreamsSnapshot snapshot=new("",[]);
    string? pin;
    bool busy,active,closed,loaded;
    int epoch;
    public Func<IntPtr>? NativeOwner {get;set;}
    internal Window? ActiveDialog {get;private set;}
    public StreamsManagerView(Func<StreamsRequest,Task<StreamsSnapshot>> operation,bool requirePin)
    {
        send=operation;this.requirePin=requirePin;
        FontFamily=new FontFamily("Arial");FontSize=14;Foreground=Brushes.White;Background=Panel;
        var outer=new Grid{Margin=new Thickness(24)};Content=outer;
        outer.RowDefinitions.Add(new(){Height=GridLength.Auto});outer.RowDefinitions.Add(new());outer.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=new StackPanel{Margin=new Thickness(0,0,0,20)};outer.Children.Add(header);
        header.Children.Add(new TextBlock{Text="External Video",FontSize=24,FontWeight=FontWeights.Bold});
        header.Children.Add(new TextBlock{Text="Watch your saved videos in On Demand → External Video.",Margin=new Thickness(0,8,0,0),TextWrapping=TextWrapping.Wrap});
        auth.Width=300;auth.HorizontalAlignment=HorizontalAlignment.Left;auth.VerticalAlignment=VerticalAlignment.Top;Grid.SetRow(auth,1);outer.Children.Add(auth);
        auth.Children.Add(new TextBlock{Text="Enter the host’s admin PIN",Margin=new Thickness(0,0,0,10)});auth.Children.Add(password);
        unlock=Button("Unlock",true);unlock.Margin=new Thickness(0,12,0,0);auth.Children.Add(unlock);
        unlock.Click+=async(_,_)=>await Run(Unlock);password.KeyDown+=async(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;await Run(Unlock);}};
        Grid.SetRow(editor,1);outer.Children.Add(editor);editor.RowDefinitions.Add(new(){Height=GridLength.Auto});editor.RowDefinitions.Add(new());
        var bar=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,15)};editor.Children.Add(bar);
        add=Button("ADD VIDEO",true);edit=Button("EDIT");delete=Button("DELETE");bar.Children.Add(add);bar.Children.Add(edit);bar.Children.Add(delete);
        add.Click+=async(_,_)=>await Edit(null);edit.Click+=async(_,_)=>{if(list.SelectedItem is SavedStream item)await Edit(item);};delete.Click+=async(_,_)=>await Run(Delete);
        list.Columns.Add(new DataGridTextColumn{Header="NAME",Binding=new System.Windows.Data.Binding("Name"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        list.Columns.Add(new DataGridTextColumn{Header="WEB ADDRESS",Binding=new System.Windows.Data.Binding("Link"),Width=new DataGridLength(1.6,DataGridLengthUnitType.Star)});
        var textStyle=new Style(typeof(TextBlock));textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));textStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(6,8,6,8)));
        foreach(DataGridTextColumn column in list.Columns)column.ElementStyle=textStyle;
        var head=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));head.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#20252a")));head.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));head.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8)));list.ColumnHeaderStyle=head;
        var row=new Style(typeof(DataGridRow));var selected=new Trigger{Property=DataGridRow.IsSelectedProperty,Value=true};selected.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#173b68")));selected.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));row.Triggers.Add(selected);list.RowStyle=row;
        var cell=new Style(typeof(DataGridCell));cell.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(0)));var chosen=new Trigger{Property=DataGridCell.IsSelectedProperty,Value=true};chosen.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#173b68")));chosen.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));cell.Triggers.Add(chosen);list.CellStyle=cell;
        var table=new Grid();Grid.SetRow(table,1);editor.Children.Add(table);table.Children.Add(list);table.Children.Add(empty);
        list.SelectionChanged+=(_,_)=>EnableControls();list.MouseDoubleClick+=async(_,_)=>{if(list.SelectedItem is SavedStream item)await Edit(item);};
        Grid.SetRow(status,2);outer.Children.Add(status);
        auth.Visibility=requirePin?Visibility.Visible:Visibility.Collapsed;editor.Visibility=requirePin?Visibility.Collapsed:Visibility.Visible;
        timer.Tick+=async(_,_)=>{if(active&&!busy&&ActiveDialog is null&&(!requirePin||pin is not null))await Refresh();};
        EnableControls();
    }
    static Brush Brush(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static Button Button(string text,bool primary=false)
    {
        var b=new Button{Content=text,MinHeight=36,MinWidth=92,Padding=new Thickness(16,6,16,6),Margin=new Thickness(0,0,10,0),Background=Brush(primary?"#173b68":"#c9cfd1"),Foreground=primary?Brushes.White:Brushes.Black,FontWeight=FontWeights.Bold,BorderBrush=Brush("#171c20"),BorderThickness=new Thickness(2)};
        var border=new FrameworkElementFactory(typeof(Border));border.SetValue(Border.CornerRadiusProperty,new CornerRadius(13));
        foreach(var pair in new[]{(Border.BackgroundProperty,Control.BackgroundProperty),(Border.BorderBrushProperty,Control.BorderBrushProperty),(Border.BorderThicknessProperty,Control.BorderThicknessProperty),(Border.PaddingProperty,Control.PaddingProperty)})border.SetBinding(pair.Item1,new System.Windows.Data.Binding{RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),Path=new PropertyPath(pair.Item2)});
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);border.AppendChild(presenter);b.Template=new ControlTemplate(typeof(Button)){VisualTree=border};var style=new Style(typeof(Button));var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};disabled.Setters.Add(new Setter(UIElement.OpacityProperty,0.45));style.Triggers.Add(disabled);b.Style=style;return b;
    }
    public void SetActive(bool value){active=value;if(value&&!closed){timer.Start();if(!requirePin&&!loaded)_=Refresh();}else timer.Stop();}
    public void LockAccess(){epoch++;pin=null;password.Clear();ActiveDialog?.Close();ActiveDialog=null;status.Text="";if(requirePin){snapshot=new("",[]);Render();auth.Visibility=Visibility.Visible;editor.Visibility=Visibility.Collapsed;}timer.Stop();}
    async Task<StreamsSnapshot> Request(StreamsRequest request){var stamp=epoch;var result=await send(request);if(closed||stamp!=epoch)throw new OperationCanceledException();return result;}
    async Task Unlock(){var entered=password.Password;if(string.IsNullOrWhiteSpace(entered))throw new ArgumentException("Enter the host’s admin PIN.");snapshot=await Request(new("list",entered));pin=entered;password.Clear();auth.Visibility=Visibility.Collapsed;editor.Visibility=Visibility.Visible;Render();timer.Start();}
    async Task Refresh(){await Run(async()=>{snapshot=await Request(new("list",pin));loaded=true;Render();});}
    void Render(){var id=(list.SelectedItem as SavedStream)?.Id;list.ItemsSource=snapshot.Items;list.SelectedItem=snapshot.Items.FirstOrDefault(i=>i.Id==id);empty.Visibility=snapshot.Items.Length==0?Visibility.Visible:Visibility.Collapsed;EnableControls();}
    void EnableControls(){add.IsEnabled=!busy;edit.IsEnabled=delete.IsEnabled=!busy&&list.SelectedItem is SavedStream;unlock.IsEnabled=!busy;password.IsEnabled=!busy;list.IsEnabled=!busy;}
    async Task Run(Func<Task> work){if(busy||closed)return;busy=true;EnableControls();try{await work();status.Text="";}catch(OperationCanceledException){}catch(UnauthorizedAccessException ex){LockAccess();status.Text=ex.Message;}catch(Exception ex){status.Text=ex.Message;}finally{busy=false;EnableControls();}}
    Window Dialog(string title,FrameworkElement content)
    {
        var w=new Window{Title=title,Width=560,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Background=Panel,Foreground=Brushes.White,FontFamily=FontFamily,FontSize=14,Content=content,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        if(Window.GetWindow(this) is Window owner)w.Owner=owner;else if(NativeOwner?.Invoke() is IntPtr handle&&handle!=IntPtr.Zero)new WindowInteropHelper(w).Owner=handle;
        return w;
    }
    async Task Edit(SavedStream? item)
    {
        if(busy||ActiveDialog is not null)return;
        var revision=snapshot.Revision;var originalIds=snapshot.Items.Select(i=>i.Id).ToHashSet();
        var body=new StackPanel{Margin=new Thickness(24)};body.Children.Add(new TextBlock{Text=item is null?"Add Video":"Edit Video",FontWeight=FontWeights.Bold,FontSize=22,Margin=new Thickness(0,0,0,20)});
        var name=new TextBox{Text=item?.Name??"",MaxLength=200,MinHeight=30};var link=new TextBox{Text=item?.Link??"",MaxLength=8192,MinHeight=30};
        body.Children.Add(new TextBlock{Text="Name",Margin=new Thickness(0,0,0,6)});body.Children.Add(name);body.Children.Add(new TextBlock{Text="Web address",Margin=new Thickness(0,16,0,6)});body.Children.Add(link);
        var error=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)};body.Children.Add(error);
        var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};body.Children.Add(bar);var save=Button("Save",true);var cancel=Button("Cancel");bar.Children.Add(save);bar.Children.Add(cancel);
        var dialog=Dialog(item is null?"Add Video":"Edit Video",body);ActiveDialog=dialog;cancel.IsCancel=true;cancel.Click+=(_,_)=>dialog.Close();save.IsDefault=true;
        save.Click+=async(_,_)=>{
            if(busy)return;busy=true;EnableControls();save.IsEnabled=cancel.IsEnabled=false;
            try{if(string.IsNullOrWhiteSpace(name.Text))throw new ArgumentException("Enter a name for this video.");StreamsLibrary.ValidateLink(link.Text.Trim());
                snapshot=await Request(new(item is null?"add":"edit",pin,revision,item?.Id,name.Text,link.Text));Render();list.SelectedItem=snapshot.Items.FirstOrDefault(i=>item is null?!originalIds.Contains(i.Id):i.Id==item.Id);status.Text="Video saved.";dialog.Close();
            }catch(OperationCanceledException){}catch(UnauthorizedAccessException ex){LockAccess();status.Text=ex.Message;}catch(Exception ex){error.Text=ex.Message;}
            finally{busy=false;EnableControls();save.IsEnabled=cancel.IsEnabled=true;}
        };
        dialog.ContentRendered+=(_,_)=>name.Focus();dialog.ShowDialog();ActiveDialog=null;await Task.CompletedTask;
    }
    async Task Delete()
    {
        if(list.SelectedItem is not SavedStream item)return;var revision=snapshot.Revision;
        var body=new StackPanel{Margin=new Thickness(24)};body.Children.Add(new TextBlock{Text="Delete “"+item.Name+"”?",TextWrapping=TextWrapping.Wrap,FontSize=20,Margin=new Thickness(0,0,0,20)});
        var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(bar);var cancel=Button("Cancel");var remove=Button("Delete",true);bar.Children.Add(cancel);bar.Children.Add(remove);
        var dialog=Dialog("Delete Video",body);ActiveDialog=dialog;cancel.IsCancel=true;cancel.Click+=(_,_)=>dialog.Close();remove.Click+=(_,_)=>dialog.DialogResult=true;
        var confirmed=dialog.ShowDialog()==true;ActiveDialog=null;if(!confirmed)return;
        snapshot=await Request(new("delete",pin,revision,item.Id));Render();
    }
    public void Dispose(){if(closed)return;LockAccess();closed=true;timer.Stop();}
}
