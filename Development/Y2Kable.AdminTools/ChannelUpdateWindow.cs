using System.Windows;
using System.Windows.Controls;

namespace Y2Kable.AdminTools;

public sealed class ChannelUpdateWindow : MetadataEditorWindow
{
    public string? Action {get;private set;}
    public InstalledChannelEdition? Target {get;private set;}
    void Choose(string action){Action=action;DialogResult=true;}
    public ChannelUpdateWindow() : base("Import / Update Channel","Channel Manager",550,285,false)
    {
        var options=new StackPanel{HorizontalAlignment=HorizontalAlignment.Left};
        Body.Children.Add(options);
        options.Children.Add(Button("Import New Channel",()=>Choose("import")));
        options.Children.Add(Button("Update Existing Channel",()=>Choose("update")));
    }
    public ChannelUpdateWindow(CustomChannelPackage package,InstalledChannelEdition[] installs)
        : base("Update Existing Channel",package.Name+"  ·  Version "+package.ChannelVersion,620,355,false)
    {
        var targets=new ComboBox{ItemsSource=installs.Select(c=>$"{c.Number} · {c.Name} (programming v{c.Programming}, full v{c.Full})").ToArray(),SelectedIndex=0};
        var full=Button("Full Update",()=>Choose("full"));
        var programming=Button("Update Programming Only",()=>Choose("programming"));
        var warning=new TextBlock{Text=ChannelManagerService.ProgrammingWarning,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)};
        var details=new StackPanel();Body.Children.Add(details);details.Children.Add(targets);details.Children.Add(warning);
        void Selected(){
            Target=installs[targets.SelectedIndex];
            full.IsEnabled=package.ChannelVersion!=Target.Full || package.ChannelVersion!=Target.Programming;
            programming.IsEnabled=package.ChannelVersion!=Target.Programming;
            warning.Text=(package.ChannelVersion<Math.Max(Target.Full,Target.Programming)
                ? "You selected an earlier version. Full Update restores this package’s lineup and settings. Update Programming Only restores its programming.\n\n":"")+ChannelManagerService.ProgrammingWarning;
        }
        targets.SelectionChanged+=(_,_)=>Selected();Selected();
        ((Button)Footer.Children[0]).Content="Leave Unchanged";Footer.Children.Add(full);Footer.Children.Add(programming);
    }
}

public partial class MainWindow
{
    private void ExtractChannel_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Channel Extractor.exe");
        try
        {
            using var extractor = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, "Could not open Channel Extractor. Run Host Setup to restore Admin Tools.\n\n" + ex.Message,
                "Extract a Channel", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ManageSharedChannel_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning)return;
        var menu=new ChannelUpdateWindow{Owner=this};
        if(menu.ShowDialog()!=true)return;
        if(menu.Action=="import"){await OpenChannelEditor(null,true);return;}
        using var service=new ChannelManagerService();
        try{
            service.EnsureSharingFolders();
            var picker=new Microsoft.Win32.OpenFolderDialog{Title="Choose a channel package version",InitialDirectory=System.IO.Path.Combine(service.SharingRoot,"Custom Channels")};
            if(picker.ShowDialog(this)!=true)return;
            var folder=picker.FolderName;
            var package=ChannelManagerService.ReadPackage(folder);
            var matches=await service.InstalledChannelsAsync(package);
            if(matches.Length==0){OperationStatusText.Text="No installed channel matches this package VIN. Use Import New Channel.";return;}
            var review=new ChannelUpdateWindow(package,matches){Owner=this};
            if(review.ShowDialog()!=true)return;
            await RunOperationAsync("Updating "+package.Name+"…",async _=>{
                await Task.Run(()=>service.ApplyChannelEditionAsync(folder,review.Action!,review.Target!.Id,allowEarlier:true));
                return(true,package.Name+" updated to version "+package.ChannelVersion+".");});
            await RefreshSnapshotAsync(true);
        }catch(Exception ex){OperationStatusText.Text=ex.Message;}
    }
}
