using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal sealed class ArchiveMusicWindow : MetadataEditorWindow
{
    readonly TextBox address=Input();
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,Margin=new(0,6,0,6)};
    readonly DataGrid grid=new(){AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,CanUserSortColumns=false};
    readonly CancellationTokenSource lifetime=new();
    readonly Button add;
    readonly Func<string,CancellationToken,Task<ArchiveMusic.Selection>> lookup;
    bool busy;
    public MusicTrack[] Selected {get;private set;}=[];
    public sealed class Choice(MusicTrack track)
    {
        public bool Include {get;set;}=true;
        public MusicTrack Track {get;}=track;
    }
    public ArchiveMusicWindow(Func<string,CancellationToken,Task<ArchiveMusic.Selection>>? source=null):
        base("Add Internet Archive link","Paste a song, album or M3U playlist and choose the songs to add.",740,520,false)
    {
        lookup=source??((link,ct)=>ArchiveMusic.Load(link,ArchiveScheduling.ProbeDuration,ct));
        var top=new DockPanel();var load=Button("Preview",async()=>await Preview());DockPanel.SetDock(load,Dock.Right);top.Children.Add(load);top.Children.Add(address);
        var body=new DockPanel();DockPanel.SetDock(top,Dock.Top);body.Children.Add(top);DockPanel.SetDock(status,Dock.Top);body.Children.Add(status);
        grid.Columns.Add(new DataGridCheckBoxColumn{Header="Add",Binding=new Binding("Include"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged}});
        foreach(var field in new[]{"Title","Artist","Album"})grid.Columns.Add(new DataGridTextColumn{Header=field,Binding=new Binding("Track."+field),IsReadOnly=true,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        body.Children.Add(grid);Body.Children.Add(body);
        add=Button("Add selected",()=>{grid.CommitEdit();Selected=grid.Items.OfType<Choice>().Where(c=>c.Include).Select(c=>c.Track).ToArray();if(Selected.Length>0)DialogResult=true;else status.Text="Select a song to add.";});
        add.IsEnabled=false;Footer.Children.Add(add);
        address.TextChanged+=(_,_)=>{grid.ItemsSource=null;add.IsEnabled=false;};
        Closed+=(_,_)=>lifetime.Cancel();
    }
    async Task Preview()
    {
        if(busy)return;busy=true;address.IsEnabled=false;add.IsEnabled=false;grid.ItemsSource=null;status.Text="Reading Internet Archive track information…";
        try{
            var result=await lookup(address.Text.Trim(),lifetime.Token);
            if(lifetime.IsCancellationRequested)return;
            grid.ItemsSource=result.Tracks.Select(t=>new Choice(t)).ToArray();add.IsEnabled=result.Tracks.Length>0;
            status.Text=$"{result.Tracks.Length} songs"+(result.Skipped>0?$" · {result.Skipped} unavailable":"");
        }catch(Exception ex){if(!lifetime.IsCancellationRequested)status.Text=ex.Message;}
        finally{busy=false;address.IsEnabled=true;}
    }
}
