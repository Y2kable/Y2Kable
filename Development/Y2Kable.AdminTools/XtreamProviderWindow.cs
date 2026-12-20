using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
internal static class IptvTransportWarning
{
    public static bool Confirm(Window? owner,params string?[] addresses)
    {
        if(!addresses.Any(a=>Uri.TryCreate(a,UriKind.Absolute,out var uri)&&uri.Scheme=="http"))return true;
        return MessageBox.Show(owner,"This source uses HTTP, which is not encrypted. Network operators could read its traffic and any credentials it sends. Use an HTTPS address if your provider offers one.\n\nContinue with HTTP?","Unencrypted IPTV connection",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes;
    }
}
public sealed class XtreamProviderWindow : MetadataEditorWindow
{
    readonly TextBox address=new(),username=new(),search=new();readonly PasswordBox password=new();
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)};
    readonly DataGrid grid=new(){MinHeight=150,AutoGenerateColumns=false,IsReadOnly=true,EnableRowVirtualization=true,SelectionMode=DataGridSelectionMode.Extended};
    readonly CancellationTokenSource cancel=new();XtreamStation[] stations=[];XtreamProvider? connected;bool busy,closed;
    public string? ProviderId {get;private set;}public XtreamStation[] Selected {get;private set;}=[];
    public XtreamProviderWindow(bool multiple=false):base("IPTV provider","Connect using an Xtream-compatible account, then choose your stations.",880,720)
    {
        var panel=new DockPanel();var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
        void Field(string label,Control input){top.Children.Add(new TextBlock{Text=label,Margin=new(0,6,0,3)});top.Children.Add(input);}
        Field("Provider address",address);Field("Username",username);Field("Password",password);
        var connect=Button("Connect",()=>{});connect.HorizontalAlignment=HorizontalAlignment.Left;top.Children.Add(connect);
        connect.Click+=async(_,_)=>{
            if(busy)return;
            var draft=new XtreamProvider(address.Text.Trim(),username.Text.Trim(),password.Password);
            try{draft.Validate();}catch(ArgumentException ex){status.Text=ex.Message;return;}
            if(!IptvTransportWarning.Confirm(this,draft.BaseUrl))return;
            busy=true;connect.IsEnabled=false;connected=null;stations=[];Filter();status.Text="Loading provider stations…";
            try{var items=await XtreamApi.Channels(draft,cancel.Token);if(closed)return;stations=items;connected=draft;Filter();}
            catch(OperationCanceledException){if(!closed)status.Text="The provider did not respond in time. Try again.";}
            catch(Exception){if(!closed)status.Text="Could not connect. Check the provider address, username, password and internet connection.";}
            finally{busy=false;if(!closed)connect.IsEnabled=true;}
        };
        Field("Search stations",search);search.TextChanged+=(_,_)=>Filter();top.Children.Add(status);
        foreach(var (title,path,width) in new[]{("STATION","Name",400d),("CATEGORY","Category",110d),("GUIDE ID","EpgId",220d)})grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path),MinWidth=100,Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
        grid.SelectionMode=multiple?DataGridSelectionMode.Extended:DataGridSelectionMode.Single;
        if(multiple)top.Children.Add(new TextBlock{Text="Ctrl-click to choose several stations. Only your selection is imported.",TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,8)});
        else grid.MouseDoubleClick+=(_,_)=>Choose();
        panel.Children.Add(grid);Body.Children.Add(panel);Footer.Children.Add(Button(multiple?"Use selected stations":"Use selected station",Choose));
        Closed+=(_,_)=>{closed=true;cancel.Cancel();password.Clear();connected=null;};
    }
    void Filter(){var query=search.Text.Trim();grid.ItemsSource=stations.Where(s=>query.Length==0||(s.Name+" "+s.Category+" "+s.EpgId).Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();status.Text=$"{stations.Length:N0} stations available";}
    void Choose()
    {
        if(busy||connected is null)return;var selected=grid.SelectedItems.OfType<XtreamStation>().ToArray();if(selected.Length==0){status.Text="Choose at least one station.";return;}
        try{ProviderId=new IptvCredentialStore().Save(connected);Selected=selected;DialogResult=true;}
        catch{status.Text="The host could not securely save this account. Check folder permissions and try again.";}
    }
}
