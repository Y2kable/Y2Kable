using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Y2Kable;

// The same UI runs against real services and isolated test delegates.
internal sealed class ConnectionUiServices
{
    public Func<ConnectionSettings?> Load {get;init;}=ClientRuntime.LoadSettings;
    public Func<Task<IReadOnlyList<ServerAdvertisement>>> Discover {get;init;}=ClientRuntime.DiscoverAsync;
    public Func<string,Task<ServerAdvertisement>> Manual {get;init;}=ClientRuntime.ManualAsync;
    public Func<ServerAdvertisement,Task> Connect {get;init;}=ClientRuntime.ConnectHostAsync;
    public Func<Task> Reconnect {get;init;}=ClientRuntime.ReconnectAsync;
    public Action? Launch {get;init;}
    public bool IsTest {get;init;}
}
public sealed partial class ConnectionWindow : Window
{
    enum Step { Hosts, Manual, Saved }
    Step step,manualBack;
    readonly ConnectionUiServices services;
    readonly ListBox servers=new(){Background=Brush("#252C31"),Foreground=Brushes.White,MinHeight=120,MaxHeight=220};
    readonly TextBox address=new(){MinHeight=34},port=new(){Text="9899",MinHeight=34,Width=150,HorizontalAlignment=HorizontalAlignment.Left};
    readonly TextBlock status=Text(""),heading=Text(""),singleName=Text(""),singleAddress=Text(""),savedName=Text("");
    readonly Button primary=Button("Continue"),back=Button("Back");
    readonly StackPanel hostPanel=new(),manualPanel=new(),savedPanel=new(),body=new();
    readonly Border singleCard=new(){Background=Brush("#252C31"),BorderBrush=Brush("#64717A"),BorderThickness=new(1),CornerRadius=new(7),Padding=new(12,6,12,6)};
    readonly System.Windows.Threading.DispatcherTimer reconnect=new(){Interval=TimeSpan.FromSeconds(10)};
    readonly bool settingsOnly;
    readonly string? initialConnectionError;
    readonly Action? connected;
    bool busy,launched,closed,aux3Open;
    ConnectionSettings? saved;
    ServerAdvertisement[] found=[];
    ServerAdvertisement? Selected=>servers.SelectedItem is ListBoxItem {Tag:ServerAdvertisement s}?s:found.Length==1?found[0]:null;
    static SolidColorBrush Brush(string value)=>(SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
    static TextBlock Text(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,6)};
    static Button Button(string value)=>new(){Content=value,MinHeight=36,Padding=new(14,6,14,6),Margin=new(0,5,8,5)};
    public ConnectionWindow(bool settingsOnly=false,Action? onConnected=null,string? connectionError=null):this(settingsOnly,onConnected,new(),connectionError){}
    internal ConnectionWindow(bool settingsOnly,Action? onConnected,ConnectionUiServices services,string? connectionError=null)
    {
        this.services=services;this.settingsOnly=settingsOnly;connected=onConnected;initialConnectionError=connectionError;
        Title="Y2Kable Client — Connect";var work=SystemParameters.WorkArea;
        Width=Math.Min(650,work.Width);Height=Math.Min(650,work.Height);MinWidth=Math.Min(360,work.Width);MinHeight=Math.Min(320,work.Height);WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=Brush("#343A40");Foreground=Brushes.White;FontFamily=new("Segoe UI");FontSize=15;
        Resources.MergedDictionaries.Add(new(){Source=new Uri("/Y2Kable.Client;component/Setup/AdminControls.xaml",UriKind.Relative)});
        Resources.MergedDictionaries.Add(new(){Source=new Uri("/Y2Kable.Client;component/Setup/ConnectionControls.xaml",UriKind.Relative)});
        Resources[typeof(Button)]=new Style(typeof(Button),(Style)FindResource("AdminSilverButton"));
        Resources[typeof(TextBox)]=new Style(typeof(TextBox),(Style)FindResource("AdminTableEditor"));
        Resources[SystemColors.HighlightBrushKey]=Brush("#173B68");Resources[SystemColors.HighlightTextBrushKey]=Brushes.White;
        Icon=new BitmapImage(new Uri("pack://application:,,,/Y2Kable.Client;component/Assets/Y2Kable.ico"));
        var root=new DockPanel{Background=Background};Content=root;
        var header=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(18,12,18,6)};
        var image=new BitmapImage(new Uri("pack://application:,,,/Y2Kable.Client;component/Assets/Y2Kable.png"));
        header.Children.Add(new Image{Source=new CroppedBitmap(image,new Int32Rect(365,244,2269,1123)),Width=129,Height=64,Stretch=Stretch.Uniform,Margin=new(0,0,16,0)});
        header.Children.Add(new TextBlock{Text="CLIENT SETUP",FontSize=21,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center});DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new StackPanel{Margin=new(18,5,18,10)};var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};back.MinWidth=90;primary.MinWidth=150;primary.IsDefault=true;actions.Children.Add(back);actions.Children.Add(primary);footer.Children.Add(actions);
        footer.Children.Add(new TextBlock{Text="Tab / arrows: move     Enter: select     Esc: back",FontSize=11,Foreground=Brush("#C8D3DB"),HorizontalAlignment=HorizontalAlignment.Right});DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        body.Margin=new(18,6,18,10);root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        heading.FontSize=23;heading.FontWeight=FontWeights.Bold;body.Children.Add(heading);body.Children.Add(status);AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        body.Children.Add(hostPanel);body.Children.Add(manualPanel);body.Children.Add(savedPanel);
        var cardContent=new StackPanel();singleName.FontSize=20;singleName.FontWeight=FontWeights.Bold;singleAddress.FontSize=13;cardContent.Children.Add(singleName);cardContent.Children.Add(singleAddress);singleCard.Child=cardContent;hostPanel.Children.Add(singleCard);hostPanel.Children.Add(servers);AutomationProperties.SetName(servers,"Available Y2Kable Hosts");
        var hostActions=new WrapPanel();Add(hostActions,"Retry Search",()=>_=Work(Discover));Add(hostActions,"Manual Connect",OpenManual);hostPanel.Children.Add(hostActions);
        manualPanel.Children.Add(Text("Enter the Host's IP address or computer name."));manualPanel.Children.Add(address);AutomationProperties.SetName(address,"Host IP address or hostname");
        var options=new StackPanel();options.Children.Add(Text("Host portal port"));options.Children.Add(port);options.Children.Add(Text("Keep 9899 unless your Host uses a different portal port."));manualPanel.Children.Add(new Expander{Header="Connection options",Content=options,Foreground=Brushes.White,Margin=new(0,10,0,6)});AutomationProperties.SetName(port,"Host portal port");
        savedName.FontSize=20;savedName.FontWeight=FontWeights.Bold;savedPanel.Children.Add(savedName);
        savedPanel.Children.Add(Text("Your settings stay saved. You can retry, choose another Host or enter its address manually."));
        var savedActions=new WrapPanel();Add(savedActions,"Choose another Host",()=>{reconnect.Stop();_=Work(Discover);});Add(savedActions,"Manual Connect",OpenManual);savedPanel.Children.Add(savedActions);
        if(!services.IsTest){
            var utility=new WrapPanel{Margin=new(0,14,0,0)};body.Children.Add(utility);
            if(!settingsOnly){
                var aux=Add(utility,"Watch AUX 3 · LAN stream",()=>{
                    if(Aux3Runtime.Get(ClientRuntime.DataRoot).IsHidden)return;reconnect.Stop();aux3Open=true;
                    try{new OfflineAux3Window(ClientRuntime.DataRoot,w=>ClientSettingsLauncher.Open(w)){Owner=this}.ShowDialog();}
                    finally{aux3Open=false;if(saved is not null&&step==Step.Saved)reconnect.Start();}
                });
                var availability=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
                void RefreshAux()=>aux.Visibility=Aux3Runtime.Get(ClientRuntime.DataRoot).IsHidden?Visibility.Collapsed:Visibility.Visible;
                availability.Tick+=(_,_)=>RefreshAux();Loaded+=(_,_)=>{RefreshAux();availability.Start();};Closed+=(_,_)=>availability.Stop();
            }
            Add(utility,"Open Settings",()=>ClientSettingsLauncher.Open(this));
            if(connected is null)InitializeSetupBridge(()=>_=PrimaryAsync());
        }
        primary.Click+=async(_,_)=>await PrimaryAsync();back.Click+=(_,_)=>GoBack();
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&back.IsVisible&&back.IsEnabled){GoBack();e.Handled=true;}};
        servers.SelectionChanged+=(_,_)=>Refresh();
        Loaded+=async(_,_)=>await Work(async()=>{
            saved=services.Load();
            if(saved is not null){SetStep(Step.Saved);if(!settingsOnly){reconnect.Start();if(initialConnectionError is null)await ConnectSaved();else status.Text=initialConnectionError;}else status.Text="Your saved Host connection.";}
            else await Discover();
        });
        reconnect.Tick+=async(_,_)=>{if(step==Step.Saved&&!aux3Open)await Work(ConnectSaved);};
        Y2Kable.RemoteInput.PlayerBridge? remoteBridge=null;
        if(!services.IsTest)SourceInitialized+=(_,_)=>remoteBridge=new(this,()=>IsActive,input=>{if(input.Action==Y2Kable.RemoteInput.RemoteAction.Select&&!input.Packet.Released&&!input.Repeat)_=PrimaryAsync();},()=>{},()=>{Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();});
        Closed+=async(_,_)=>{closed=true;reconnect.Stop();remoteBridge?.Dispose();if(!services.IsTest&&!launched&&connected is null){await ClientRuntime.CloseAsync();Application.Current.Shutdown();}};
        SetStep(Step.Hosts);
    }
    Button Add(Panel parent,string label,Action action){var button=Button(label);button.Click+=(_,_)=>action();parent.Children.Add(button);return button;}
    void SetStep(Step value){step=value;status.Text="";Refresh();}
    void OpenManual(){if(busy)return;reconnect.Stop();manualBack=step;SetStep(Step.Manual);address.Focus();}
    void GoBack(){if(busy)return;if(step==Step.Manual)SetStep(manualBack);else if(saved is not null)SetStep(Step.Saved);}
    async Task Discover(){
        reconnect.Stop();SetStep(Step.Hosts);status.Text="Looking for your Y2Kable Host…";
        var results=await services.Discover();if(closed)return;
        found=results.ToArray();servers.Items.Clear();
        foreach(var host in found){var row=new StackPanel();row.Children.Add(new TextBlock{Text=host.ServerName,FontSize=18});row.Children.Add(Text(host.Address));servers.Items.Add(new ListBoxItem{Content=row,Tag=host,Foreground=Brushes.White,Padding=new(10,6,10,6),HorizontalContentAlignment=HorizontalAlignment.Stretch});}
        servers.SelectedIndex=found.Length==0?-1:Math.Max(0,Array.FindIndex(found,h=>saved is not null&&ClientRuntime.SameServer(h,saved.Server)));
        status.Text=found.Length switch{0=>"Make sure the Host is running on the same local network. Retry Search or enter its address manually.",1=>"Host detected and ready.",_=>"Choose the computer that supplies your channels."};Refresh();
    }
    void Refresh(){
        hostPanel.Visibility=step==Step.Hosts?Visibility.Visible:Visibility.Collapsed;manualPanel.Visibility=step==Step.Manual?Visibility.Visible:Visibility.Collapsed;savedPanel.Visibility=step==Step.Saved?Visibility.Visible:Visibility.Collapsed;
        heading.Text=step switch{Step.Manual=>"Connect to a Host manually",Step.Saved=>settingsOnly?"Your Host connection":"Reconnect to your Host",_=>found.Length switch{0=>busy?"Looking for your Y2Kable Host":"No Y2Kable Host found",1=>"Y2Kable Host Found",_=>"Choose your Y2Kable Host"}};
        singleCard.Visibility=found.Length==1?Visibility.Visible:Visibility.Collapsed;servers.Visibility=found.Length>1?Visibility.Visible:Visibility.Collapsed;
        if(found.Length==1){singleName.Text=found[0].ServerName;singleAddress.Text=found[0].Address;}
        savedName.Text=saved?.Server.ServerName??"";
        primary.Content=step switch{Step.Manual=>"Connect",Step.Saved=>"Retry",_=>found.Length==0?"Retry Search":"Continue"};
        primary.IsEnabled=!busy;back.Visibility=step==Step.Manual||step==Step.Hosts&&saved is not null?Visibility.Visible:Visibility.Collapsed;back.IsEnabled=!busy;body.IsEnabled=!busy;
    }
    async Task PrimaryAsync()=>await Work(async()=>{
        if(step==Step.Saved){await ConnectSaved();return;}
        ServerAdvertisement target;
        if(step==Step.Manual){
            if(!int.TryParse(port.Text,out var number)||number is <1 or >65535)throw new ArgumentException("Enter a port from 1 to 65535.");
            var text=address.Text.Trim();var uri=ClientRuntime.PortalAddress(text);
            if(number!=9899)uri=new UriBuilder(uri){Port=number}.Uri;
            status.Text="Contacting your Host…";target=await services.Manual(uri.AbsoluteUri);
        }else{if(Selected is null){await Discover();return;}target=Selected;}
        if(closed)return;status.Text=$"Connecting to {target.ServerName}…";
        await services.Connect(target);if(closed)return;saved=services.Load();Launch();
    });
    async Task ConnectSaved(){status.Text=$"Connecting to {saved?.Server.ServerName??"your saved Host"}…";await services.Reconnect();if(!closed)Launch();}
    async Task Work(Func<Task> action){
        if(busy||closed)return;busy=true;Refresh();
        try{await action();}
        catch(Exception ex){if(!closed)status.Text=ex switch{
            System.Net.Http.HttpRequestException=>"Couldn't reach a compatible Y2Kable Host. Check its address and that the Host is running. Your settings were kept.",
            OperationCanceledException=>"The Host did not respond in time. Retry or use Manual Connect. Your settings were kept.",
            _=>ex.Message};}
        finally{busy=false;if(!closed){Refresh();if(step==Step.Manual)address.Focus();else primary.Focus();}}
    }
    void Launch(){
        if(closed||!IsVisible||aux3Open)return;reconnect.Stop();
        if(services.IsTest){services.Launch?.Invoke();return;}
        if(connected is not null){launched=true;connected();Close();return;}
        var window=new MainWindow{Title="Y2Kable Client"};Application.Current.MainWindow=window;launched=true;window.Show();Close();
    }
}
