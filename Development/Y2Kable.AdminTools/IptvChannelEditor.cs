using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public sealed class IptvChannelEditor : StackPanel
{
    readonly TextBox url=new(),epg=new(),epgId=new();string? playlist,id,name,userAgent,referrer;bool loading;bool? guideFromPlaylist;IptvChannel? provider;
    public IptvChannelEditor(IptvChannel? source)
    {
        void Field(string title,TextBox input){Children.Add(new TextBlock{Text=title,Margin=new(0,8,0,4)});input.Foreground=Brushes.Black;Children.Add(input);}
        Field("Station stream URL",url);
        var providerButton=new Button{Content="Choose station from provider…",Padding=new(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,8,0,4)};Children.Add(providerButton);
        providerButton.Click+=(_,_)=>{var dialog=new XtreamProviderWindow(){Owner=Window.GetWindow(this)};if(dialog.ShowDialog()==true&&dialog.Selected.FirstOrDefault() is {} selected){provider=new IptvChannel("",EpgId:selected.EpgId){ProviderId=dialog.ProviderId,ProviderStreamId=selected.Id,ProviderFormat=selected.Format};loading=true;guideFromPlaylist=false;playlist=id=name=userAgent=referrer=null;url.Text="Provider station: "+selected.Name;epg.Text="";epgId.Text=selected.EpgId;loading=false;}};
        var pick=new Button{Content="Choose one station from a playlist…",Padding=new(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,8,0,4)};Children.Add(pick);
        pick.Click+=(_,_)=>{var dialog=new IptvPlaylistWindow(){Owner=Window.GetWindow(this)};if(dialog.ShowDialog()==true&&dialog.Selected is {} chosen){bool keepManual=(guideFromPlaylist==false || guideFromPlaylist is null && epg.Text.Length>0 && epg.Text!=chosen.EpgUrl) && playlist==dialog.SourceUrl && id==chosen.Id && name==chosen.Name;
            provider=null;loading=true;url.Text=chosen.Url;playlist=dialog.SourceUrl;id=chosen.Id;name=chosen.Name;userAgent=chosen.UserAgent;referrer=chosen.Referrer;
            if(!keepManual){guideFromPlaylist=true;epgId.Text=chosen.Id;epg.Text=chosen.EpgUrl??"";}
            loading=false;}};
        Field("XMLTV guide URL (optional)",epg);Field("XMLTV channel ID",epgId);
        Children.Add(new TextBlock{Text="The host stores source credentials securely. Direct Internet sends the selected stream connection to your player. Missing guide listings appear as Live Broadcast. Availability and rewind depend on the station.",Foreground=Brushes.LightSteelBlue,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,12)});
        epg.TextChanged+=(_,_)=>{if(!loading)guideFromPlaylist=false;};
        epgId.TextChanged+=(_,_)=>{if(!loading)guideFromPlaylist=false;};
        url.TextChanged+=(_,_)=>{if(!loading){provider=null;playlist=id=name=null;userAgent=referrer=null;}};Load(source);
    }
    public void Load(IptvChannel? source)
    {
        loading=true;provider=null;
        try{if(source?.SourceId is {} secret)source=new IptvCredentialStore().LoadSource(secret);guideFromPlaylist=source?.GuideFromPlaylist;if(source?.ProviderId is not null)provider=source;url.Text=provider is null?source?.Url??"":"Provider station: "+source?.ProviderStreamId;epg.Text=source?.EpgUrl??"";epgId.Text=source?.EpgId??"";playlist=source?.PlaylistUrl;id=source?.PlaylistId;name=source?.PlaylistName;userAgent=source?.UserAgent;referrer=source?.Referrer;}
        catch(IOException){url.Text="";epg.Text="";epgId.Text="";MessageBox.Show(Window.GetWindow(this),"This host could not open the saved source. Enter the source or provider account again.","IPTV source");}
        finally{loading=false;}
    }
    public IptvChannel Draft()
    {
        var value=provider is not null?provider with{EpgUrl=epg.Text.Trim(),EpgId=epgId.Text.Trim()}:new IptvChannel(url.Text.Trim(),playlist,id,name,epg.Text.Trim(),epgId.Text.Trim()){UserAgent=userAgent,Referrer=referrer,GuideFromPlaylist=guideFromPlaylist};value.Validate();
        if(!IptvTransportWarning.Confirm(Window.GetWindow(this),value.Url,value.PlaylistUrl,value.EpgUrl))throw new InvalidOperationException("Channel not saved. Choose HTTPS or accept the HTTP warning to continue.");
        return new IptvChannel("",EpgId:value.EpgId){SourceId=new IptvCredentialStore().SaveSource(value)};
    }
}
public sealed class IptvPlaylistWindow : MetadataEditorWindow
{
    public IptvEntry? Selected {get;private set;}public string? SourceUrl {get;private set;}
    readonly CancellationTokenSource cancel=new();readonly TextBox source=new(){MinWidth=200},search=new();
    readonly DataGrid table=new(){MinHeight=150,IsReadOnly=true,AutoGenerateColumns=false,EnableRowVirtualization=true,EnableColumnVirtualization=true,SelectionMode=DataGridSelectionMode.Single};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue};IptvEntry[] entries=[];long generation;
    public IptvPlaylistWindow():base("Choose IPTV station","Load a playlist, search, then double-click one station.",960,680)
    {
        var panel=new DockPanel();var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
        top.Children.Add(new TextBlock{Text="Playlist URL"});top.Children.Add(source);
        var actions=new WrapPanel();top.Children.Add(actions);
        var load=Button("Load URL",()=>{});actions.Children.Add(load);load.Click+=async(_,_)=>await Load(false);
        var file=Button("Open M3U file…",()=>{});actions.Children.Add(file);file.Click+=async(_,_)=>await Load(true);
        top.Children.Add(new TextBlock{Text="Search stations",Margin=new(0,8,0,4)});top.Children.Add(search);top.Children.Add(status);
        foreach(var (title,path,width) in new[]{("STATION","Name",330d),("GROUP","Group",220d),("GUIDE ID","Id",250d)})table.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path),Width=new DataGridLength(width,DataGridLengthUnitType.Star),MinWidth=100});
        table.MouseDoubleClick+=(_,_)=>Choose();search.TextChanged+=(_,_)=>Filter();panel.Children.Add(table);Body.Children.Add(panel);Footer.Children.Add(Button("Use selected station",Choose));
        Closed+=(_,_)=>{cancel.Cancel();cancel.Dispose();};
    }
    async Task Load(bool local)
    {
        var request=++generation;string? path=null;string? address=null;
        if(local){var picker=new OpenFileDialog{Filter="M3U playlists|*.m3u;*.m3u8|All files|*.*"};if(picker.ShowDialog()!=true)return;path=picker.FileName;}else address=source.Text.Trim();
        if(!local&&!IptvTransportWarning.Confirm(this,address))return;
        status.Text="Loading stations…";
        try{
            string text;if(path is not null){if(new FileInfo(path).Length>32*1024*1024)throw new IOException("Choose a playlist smaller than 32 MB.");text=await File.ReadAllTextAsync(path,cancel.Token);}else text=await InternetSource.Read(address!,cancel.Token);
            var parsed=await Task.Run(()=>InternetSource.Playlist(text,address is null?null:InternetSource.Url(address)),cancel.Token);if(request!=generation||cancel.IsCancellationRequested)return;
            entries=parsed;SourceUrl=address;Filter();
        }catch(OperationCanceledException){}catch(Exception){if(request==generation&&!cancel.IsCancellationRequested)status.Text="Could not load this playlist. Check its location and connection, then try again.";}
    }
    void Filter(){var value=search.Text.Trim();var shown=entries.Where(e=>value.Length==0||(e.Name+" "+e.Group+" "+e.Id).Contains(value,StringComparison.OrdinalIgnoreCase)).ToArray();table.ItemsSource=shown;status.Text=$"{shown.Length:N0} of {entries.Length:N0} stations";}
    void Choose(){if(table.SelectedItem is IptvEntry entry){Selected=entry;DialogResult=true;}}
}
