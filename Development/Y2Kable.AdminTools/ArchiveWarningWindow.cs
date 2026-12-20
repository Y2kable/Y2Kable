using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public partial class MainWindow
{
    private void ReviewArchiveWarnings_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        new ArchiveWarningWindow(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!) { Owner=this }.ShowDialog();
    }
}

internal sealed class ArchiveWarningWindow : Window
{
    readonly ArchiveWarningHistory history;
    readonly ArchiveWarningRemoval removal;
    readonly DataGrid entries = CommercialUi.Table(("CONTENT","Title",-1),("TYPE","Kind",110),("CHANNEL","Channel",130),("LAST EVENT","Latest",155),("COUNT","Count",64));
    readonly DataGrid events = CommercialUi.Table(("RECORDED","Started",155),("PC","PC",110),("CHANNEL","Channel",110),("OUTCOME","Outcome",135),("ENDED","Ended",155));
    readonly TextBlock status = new(){Foreground=Brushes.LightSteelBlue,TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,5)};
    readonly Button open, remove, clearFile, clearAll;
    readonly HashSet<string> removed = new();
    readonly ProgressBar progress = new() { Height=5, Visibility=Visibility.Collapsed };
    readonly WrapPanel actions = new();
    bool busy;
    sealed record Row(RecordedArchiveWarning[] Records)
    {
        public ArchiveWarning Warning => Records[0].Warning;
        public string Title => Warning.Title;
        public string Path => Warning.Url;
        public string Kind => Records.Any(r=>r.Warning.Manual)?(Records.Length>1?"Marked + alert":"Marked"):Warning.Kind=="program"?"Program":Warning.Kind=="commercial"?"Filler":"Bumper";
        public string Channel => string.Join(", ",Records.Select(r=>r.Warning.Channel).Distinct());
        public string Latest => Time(Warning.Started);
        public int Count => Records.Length;
    }
    static string Time(DateTimeOffset t) => t.LocalDateTime.ToString("G");
    Row? Selected => entries.SelectedItem as Row;

    public ArchiveWarningWindow(string root)
    {
        history=new(root);
        removal=new(new(Path.Combine(root,"Channel Branding")),new(Path.Combine(root,"Commercials")));
        Title="Playback review · Y2Kable"; Width=950;Height=610;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=CommercialUi.Dark;
        var panel=new DockPanel{Margin=new(14)};
        var heading=new TextBlock{Text="Review playback",FontSize=23,Foreground=Brushes.White,Margin=new(0,0,0,10)};
        var header = new DockPanel();
        var logo = new Image { Width=78,Height=38,Margin=new(0,0,12,6),Stretch=Stretch.Uniform };
        Loaded+=(_,_)=>logo.Source=Owner?.TryFindResource("ProductLogo") as ImageSource;
        header.Children.Add(logo);header.Children.Add(heading);
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);panel.Children.Add(bottom);
        bottom.Children.Add(status);
        bottom.Children.Add(progress);
        bottom.Children.Add(actions);
        Closing += (_, e) => { if (busy) e.Cancel = true; };
        open=CommercialUi.Button("Open video link",()=>Run(()=>Process.Start(new ProcessStartInfo(ArchiveMedia.From(Selected!.Warning.Url).Url){UseShellExecute=true})));
        open.SetResourceReference(StyleProperty,"AdminBlueButton");
        remove=CommercialUi.Button("Remove from Y2Kable",Remove);
        clearFile=CommercialUi.Button("Clear this file’s history",()=>Clear(false));
        clearAll=CommercialUi.Button("Clear all review history",()=>Clear(true));
        foreach(var button in new[]{open,remove,clearFile,clearAll,CommercialUi.Button("Refresh",Reload)})actions.Children.Add(button);
        var tables=new Grid();
        tables.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        tables.RowDefinitions.Add(new(){Height=GridLength.Auto});
        tables.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        entries.MinHeight=events.MinHeight=42; entries.SelectionMode=DataGridSelectionMode.Single;
        tables.Children.Add(entries);
        var label=new TextBlock{Text="Warning history",Foreground=Brushes.White,FontWeight=FontWeights.SemiBold,Margin=new(0,8,0,4)};
        Grid.SetRow(label,1);tables.Children.Add(label);Grid.SetRow(events,2);tables.Children.Add(events);
        entries.SelectionChanged+=(_,_)=>Details();
        panel.Children.Add(tables);Content=panel;
        Y2Kable.Layout.LowResolutionWindows.Attach(this,0,0);
        Loaded+=(_,_)=>Reload();
    }

    void Run(Action action)
    {
        try { action(); } catch(Exception ex){status.Text=ex.Message;}
    }
    void Reload() => Run(()=>
    {
        var key=Selected?.Warning.EntryKey;
        var rows=history.List().GroupBy(r=>r.Warning.EntryKey).Select(g=>new Row(g.ToArray())).ToArray();
        entries.ItemsSource=rows;
        entries.SelectedItem=rows.FirstOrDefault(r=>r.Warning.EntryKey==key) ?? rows.FirstOrDefault();
        Details();
        clearAll.IsEnabled=rows.Length>0;
        status.Text=rows.Length==0?"No files to review.":"";
    });
    void Details()
    {
        events.ItemsSource=Selected?.Records.Select(r=>new {Started=Time(r.Warning.Started),r.PC,r.Warning.Channel,
            r.Warning.Outcome,Ended=r.Warning.Ended is {} time?Time(time):"",Path=r.Warning.Url}).ToArray();
        clearFile.IsEnabled=Selected!=null;
        open.IsEnabled=Selected?.Warning.Local==false;
        remove.IsEnabled=Selected is {} selected && !removed.Contains(selected.Warning.EntryKey);
        remove.Content=Selected?.Warning.Local==true?"Find local file":"Remove from Y2Kable";
        if(Selected?.Warning.Local==true)status.Text="Local file. Use Program Manager or Filler Manager to remove its registration.";
    }
    bool Confirm(string text)=>MessageBox.Show(this,text,Title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    void Clear(bool all) => Run(()=>
    {
        var row=Selected;
        if(!all && row==null)return;
        if(!Confirm(all?"Clear all playback warnings and manual marks?":"Clear warnings and marks for “"+row!.Title+"”?"))return;
        history.Clear(all?null:row!.Warning.EntryKey);Reload();
    });
    async void Remove() => await RemoveAsync(Confirm);

    void Working(bool active, string message)
    {
        busy = active;
        entries.IsEnabled = events.IsEnabled = actions.IsEnabled = !active;
        progress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        progress.IsIndeterminate = active;
        status.Text = message;
    }

    internal async Task RemoveAsync(Func<string,bool> confirm)
    {
        if(busy || Selected is not {} row || removed.Contains(row.Warning.EntryKey))return;
        if(row.Warning.Local){status.Text=row.Warning.Url+"   •   Manage in Program Manager or Filler Manager.";return;}
        var owner = Owner as MainWindow;
        if(row.Warning.Kind=="commercial" && owner != null &&
           (owner.CommercialsPage.IsBusy || owner.CommercialsPage.HasUnsavedChanges))
        {
            status.Text = "Finish or save your Filler / Ads changes first.";
            return;
        }
        Working(true, "Checking this entry…");
        try
        {
            var names=new Dictionary<string,string>();
            if(row.Warning.Kind=="commercial")
            {
                using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(5)};
                var channels=await http.GetFromJsonAsync<JsonArray>(Y2KableRuntimeConfig.Load().TunarrBaseUrl+"/api/channels");
                foreach(var c in channels ?? [])names[c!["id"]!.ToString()]=c["name"]!.ToString();
            }
            var plan=await Task.Run(()=>removal.Prepare(row.Warning,names));
            if(!confirm(plan.Confirmation+"\n\nThe source video stays on Internet Archive.")){status.Text="";return;}
            status.Text="Removing from Y2Kable…";
            await Task.Run(plan.Apply);
            removed.Add(row.Warning.EntryKey);
            remove.IsEnabled=false;
            status.Text="Refreshing programs and channels…";
            var filler = row.Warning.Kind=="commercial";
            var error = owner == null ? null : await owner.ReloadProgramViewsAsync(filler);
            // Removal does not clear the review history. Keep it available for audit.
            status.Text = error != null ? "Entry removed. " + error :
                filler ? "Filler removed. Apply affected channel schedules in Filler / Ads." : "Entry removed from Y2Kable.";
        }
        catch(Exception ex){status.Text=ex.Message;}
        finally{Working(false, status.Text);}
    }
}
