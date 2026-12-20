using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

// Shared by the Commercials tab and the selected channel's placement dialog.
public sealed class ArchiveBreaksView : UserControl
{
    readonly ChannelBrandingStore branding = new();
    readonly ArchiveBreakStore store;
    readonly LocalBreakQueue local = new();
    readonly string? channel;
    readonly DataGrid table = CommercialUi.Table(("PROGRAM", "Show", 160), ("SCANNED", "Ready", 75), ("EPISODES", "Total", 80), ("STATUS", "Status", -1));
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSteelBlue, Margin = new(0, 8, 0, 0) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    bool refreshing;
    public ArchiveBreaksView(string? channel = null)
    {
        this.channel=channel;store=new(branding.Root);
        var panel=new DockPanel{Margin=new(8)};Content=panel;
        var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        header.Children.Add(new TextBlock{Text="Natural commercial breaks",FontSize=22,Foreground=Brushes.White});
        header.Children.Add(new TextBlock{Text="Local files and Internet Archive episodes scan in the Host service. You can close Admin Tools and keep watching. Saved results are used on the next schedule rebuild when natural-break ads are enabled. Scanning does not rebuild channels.",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,Margin=new(0,6,0,6)});
        var buttons=new WrapPanel();header.Children.Add(buttons);
        buttons.Children.Add(CommercialUi.Button("Refresh",async()=>await Refresh()));
        buttons.Children.Add(CommercialUi.Button("Scan in background / Retry",QueueSelected));
        var rescan=CommercialUi.Button("Rescan Archive program",RescanArchive);rescan.IsEnabled=false;buttons.Children.Add(rescan);
        table.SelectionChanged+=(_,_)=>rescan.IsEnabled=table.SelectedItem is Row {Videos.Length: > 0};
        DockPanel.SetDock(status,Dock.Bottom);panel.Children.Add(status);panel.Children.Add(table);
        table.SelectionChanged+=(_,_)=>ShowSelected();
        Loaded+=async(_,_)=>{timer.Start();await Refresh();};Unloaded+=(_,_)=>timer.Stop();
        timer.Tick+=async(_,_)=>{if(IsVisible)await Refresh();};
    }
    ArchiveVideo[] Videos()=> channel is null ? ArchiveBreakStore.ActiveVideos(branding) :
        (branding.Load(channel)?.Archive?.Videos??[]).Where(v=>v.Enabled&&!v.IsLibrary&&v.Kind=="Episode").ToArray();
    Row[] ReadRows() {
        var rows=new List<Row>();
        foreach(var program in ProgramInventory.Load().Where(p=>p.Enabled&&p.Edit.MediaKind=="shows"&&(channel is null||p.Edit.EffectiveChannels.Any(c=>c.ChannelId==channel)))) {
            var manifest=ProgramImportService.ReadManifest(Path.Combine(program.Edit.LibraryFolder,".y2kable-program.json"));
            var files=manifest is null ? program.Edit.OriginalPaths.Where(File.Exists).ToArray() : manifest.Items.Where(i=>i.Enabled&&i.Kind==ProgramItemKind.Episode)
                .Select(i=>ProgramLibraryIndex.SafeCombine(program.Edit.LibraryFolder,i.RelativePath)).OfType<string>().Where(File.Exists).ToArray();
            if(files.Length==0)continue;
            var cached=files.Select(NaturalBreakMetadata.Load).ToArray();var ready=cached.Count(c=>c is not null);
            var jobs=files.Select(local.Load).ToArray();var active=Array.FindIndex(jobs,j=>j?.State=="Scanning");
            var none=cached.Count(c=>c is not null&&c.Suitable().Length==0);
            var message=active>=0?$"Scanning episode {active+1} of {files.Length}: {Path.GetFileName(files[active])}. {jobs[active]!.Progress}":
                ready==files.Length?(none==ready?"Scan complete. No suitable natural breaks found.":$"Ready for next schedule rebuild. {none} episode(s) have no suitable breaks."):
                jobs.Any(j=>j?.State=="Retrying")?"Some scans could not finish. Host will retry, or select Retry.":
                jobs.Any(j=>j?.State is "Queued" or "Scanning")?"Queued for the Host service. You can keep watching.":"Not scanned. Select Scan in background.";
            rows.Add(new("local:"+program.Edit.ProgramId,program.Name+" (local)",ready,files.Length,message,files,[]));
        }
        foreach(var group in Videos().GroupBy(v=>v.Show.Length>0?v.Show:v.Item)) {
            var videos=group.ToArray();var entries=videos.Select(store.Load).ToArray();var ready=entries.Count(e=>e?.State=="Ready");
            var active=Array.FindIndex(entries,e=>e?.State=="Scanning");var none=entries.Count(e=>e?.State=="Ready"&&e.Suitable().Length==0);
            var message=active>=0?$"Scanning episode {active+1} of {entries.Length}: {entries[active]!.Title}. {entries[active]!.Progress}":
                ready==entries.Length?(none==ready?"Scan complete. No suitable natural breaks found.":$"Ready for next schedule rebuild. {none} episode(s) have no suitable breaks."):
                entries.Any(e=>e?.State=="Retrying")?"Some scans could not finish. Host will retry, or select Retry.":"Queued for the Host service. You can keep watching.";
            rows.Add(new("archive:"+group.Key,group.Key+" (Internet Archive)",ready,entries.Length,message,[],videos));
        }
        return rows.OrderBy(r=>r.Show).ToArray();
    }
    async Task Refresh() {
        if(refreshing)return;refreshing=true;
        try {var selected=(table.SelectedItem as Row)?.Id;var rows=await Task.Run(ReadRows);table.ItemsSource=rows;table.SelectedItem=rows.FirstOrDefault(r=>r.Id==selected);ShowSelected();}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException){status.Text="Scan status is temporarily unavailable. "+ex.Message;}
        finally{refreshing=false;}
    }
    void ShowSelected()=>status.Text=table.SelectedItem is Row row?$"{row.Show}: {row.Ready} of {row.Total} episodes scanned. {row.Status}":"Select a program to see its full status or queue a scan. Keep the Host service running; Internet Archive scans also need internet.";
    async void QueueSelected() {
        if(table.SelectedItem is not Row selected){status.Text="Select a program first.";return;}
        try {
            await Task.Run(()=>{
                foreach(var path in selected.Files)if(NaturalBreakMetadata.Load(path) is null)local.Enqueue(path,selected.Show,Path.GetFileName(path),retry:true);
                foreach(var video in selected.Videos)if(store.Load(video)?.State is not ("Ready" or "Scanning"))store.Ensure(video,rescan:true);
            });await Refresh();
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="The queue is busy. Try again shortly.";}
    }
    async void RescanArchive() {
        if(table.SelectedItem is not Row selected || selected.Videos.Length==0)return;
        if(MessageBox.Show(Window.GetWindow(this),"Scan "+selected.Show+" again? Saved gap results will be replaced. Current schedules stay unchanged.","Rescan commercial gaps",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        try {foreach(var video in selected.Videos)store.Ensure(video,rescan:true);await Refresh();}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){status.Text="The queue is busy. Try again shortly.";}
    }
    public sealed record Row(string Id,string Show,int Ready,int Total,string Status,string[] Files,ArchiveVideo[] Videos);
}
public sealed class NaturalBreakStatusWindow:MetadataEditorWindow
{
    public NaturalBreakStatusWindow(string channel):base("Natural breaks","Program scan status for this channel",920,650,scrollWholeWindow:false) {
        Body.Children.Add(new ScrollViewer{Content=new ArchiveBreaksView(channel){Height=480},VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Footer.Children.Clear();
        Footer.Children.Add(CommercialUi.Button("Close",Close));
    }
}
