using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal sealed class FillerListWindow : MetadataEditorWindow
{
    readonly ComboBox destination = new() { MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
    readonly DataGrid table = CommercialUi.Table(("FILLER","Title",260), ("STATUS","Status",-1));
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,8,0,6) };
    readonly CancellationTokenSource cancel = new();
    readonly Button import;
    List<ArchiveFillerList.ReviewRow> rows = [];
    internal CommercialLibrary Result { get; private set; }

    internal FillerListWindow(CommercialLibrary library, ArchiveFillerList.Entry[] entries,
        IReadOnlyDictionary<string,string> channels, string? channel,
        Func<string,CancellationToken,Task<ArchiveVideo[]>>? load = null)
        : base("Import Filler List", "Review the Internet Archive videos and choose where to use them.", 740, 540, false)
    {
        Result = library;
        var choices = new Dictionary<string,string> { [CommercialSelections.GeneralId] = "General Filler" };
        foreach (var pair in channels) choices[pair.Key] = pair.Value;
        destination.ItemsSource = choices;
        destination.DisplayMemberPath = "Value";
        destination.SelectedValuePath = "Key";
        destination.SelectedValue = channel;
        destination.IsEnabled = channel == null;
        var label = new Label { Content = "Add to", Target = destination, Foreground = Brushes.White };
        var panel = new DockPanel();
        var top = new StackPanel();
        top.Children.Add(label); top.Children.Add(destination); top.Children.Add(status);
        DockPanel.SetDock(top,Dock.Top); panel.Children.Add(top); panel.Children.Add(table); Body.Children.Add(panel);
        import = Button("Import", () =>
        {
            if (destination.SelectedValue is not string target) return;
            Result = ArchiveFillerList.Assign(library,rows,target);
            DialogResult = true;
        });
        import.IsEnabled = false; Footer.Children.Add(import);
        destination.SelectionChanged += (_,_) => EnableImport();
        Closed += (_,_) => cancel.Cancel();
        Loaded += async (_,_) =>
        {
            var token = cancel.Token;
            try
            {
                var progress = new Progress<string>(message => { if (!token.IsCancellationRequested) status.Text = message; });
                rows = await Task.Run(() => ArchiveFillerList.Review(entries,library,load ?? ArchiveCatalog.LoadAllFiles,progress,token),token);
                if (token.IsCancellationRequested) return;
                table.ItemsSource = rows;
                var ready = rows.Count(r=>r.Item != null);
                status.Text = $"{ready} available · {rows.Count-ready} skipped. Existing assignments keep their hours.";
                EnableImport();
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { }
            catch(Exception ex) { if (!token.IsCancellationRequested) status.Text = ex.Message; }
        };
    }
    void EnableImport() => import.IsEnabled = destination.SelectedValue is string && rows.Any(r=>r.Item != null);

    internal static CommercialLibrary? Pick(Window owner, CommercialLibrary library, IReadOnlyDictionary<string,string> channels, string? channel)
    {
        var picker = new OpenFileDialog { Title="Import Filler List", Filter="Y2Kable filler lists (*.json)|*.json" };
        if (picker.ShowDialog(owner) != true) return null;
        try
        {
            var dialog = new FillerListWindow(library,ArchiveFillerList.Read(picker.FileName),channels,channel) { Owner=owner };
            return dialog.ShowDialog()==true ? dialog.Result : null;
        }
        catch(Exception ex) { MessageBox.Show(owner,ex.Message,"Import Filler List"); return null; }
    }

    internal static void Export(Window owner, CommercialLibrary library, string[] ids, Action<string> report)
    {
        var selected = ids.ToHashSet();
        var items = library.Items.Where(i=>selected.Contains(i.Id)).ToArray();
        if (!items.Any(i=>i.ArchiveSource!=null)) { report("Select one or more Internet Archive filler rows first."); return; }
        var save = new SaveFileDialog { Title="Export Filler List", FileName="Y2Kable Filler List.json", Filter="Y2Kable filler lists (*.json)|*.json", DefaultExt=".json" };
        if(save.ShowDialog(owner)!=true) return;
        try
        {
            var count = ArchiveFillerList.Write(save.FileName,items);
            report($"Exported {count} Internet Archive videos. Skipped {items.Length-count} local or repeated entries.");
        }
        catch(Exception ex) { report(ex.Message); }
    }
}
