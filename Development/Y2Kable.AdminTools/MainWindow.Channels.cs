using System.Windows;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Controls;

namespace Y2Kable.AdminTools;

public partial class MainWindow
{
    private bool _channelShuffleRunning;
    internal Func<string, Task<int>> ChannelShuffle { get; set; } = async id =>
    {
        using var service = new ProgramImportService();
        var plans = await Task.Run(() => service.RebuildSavedSchedulesAsync(apply: true, channelId: id));
        return plans.Count;
    };
    private async void ShuffleChannel_Click(object sender, RoutedEventArgs e) => await ShuffleSelectedChannelAsync();
    internal async Task ShuffleSelectedChannelAsync()
    {
        if (_operationRunning) return;
        if (ChannelManagerGrid.SelectedItem is not ChannelHealthRow row)
        { OperationStatusText.Text = "Select a channel to shuffle."; return; }
        if (SchedulerPage.HasUnsavedChanges)
        { OperationStatusText.Text = "Save or reload your unsaved Scheduler changes before shuffling a channel."; return; }
        _channelShuffleRunning = true;
        ChannelsPage.IsEnabled = false;
        try
        {
            await RunOperationAsync($"Shuffling {row.Name}…", async _ =>
            {
                var count = await ChannelShuffle(row.Id);
                return (count == 1, count == 1
                    ? $"{row.Name}: upcoming schedule shuffled. The current program finishes; saved rules and dated events are preserved."
                    : "No replacement schedule was produced for the selected channel.");
            });
        }
        finally { ChannelsPage.IsEnabled = true; _channelShuffleRunning = false; }
    }
    private async void ChannelResolution_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox box || !box.IsLoaded || !box.IsKeyboardFocusWithin ||
            box.DataContext is not ChannelHealthRow row || box.SelectedItem is not ChannelResolution selected ||
            row.Resolution is null || selected == row.Resolution) return;
        // Restore the displayed saved value until Tunarr confirms the write.
        box.SetCurrentValue(ComboBox.SelectedItemProperty, row.Resolution);
        if (_operationRunning) return;
        box.IsDropDownOpen = false;
        ChannelManagerGrid.IsEnabled = false;
        try
        {
            await RunOperationAsync("Saving channel resolution...", async _ =>
            {
                using var service = new ChannelResolutionService();
                await service.SetAsync(row.Id, row.TranscodeProfileId, row.Resolution.Key, selected);
                return (true, $"{row.Name}: {selected.Description} saved. Applies to the next new Tunarr stream.");
            });
        }
        finally
        {
            ChannelManagerGrid.IsEnabled = true;
            // Also reload after a rejected or uncertain save; do not show a guessed value.
            await RefreshSnapshotAsync(true);
        }
    }
    private void EditChannelCommercials_Click(object sender, RoutedEventArgs e)
    {
        if(_operationRunning)return;
        if(ChannelManagerGrid.SelectedItem is not ChannelHealthRow row){OperationStatusText.Text="Select a channel first.";return;}
        SelectPage("Commercials");
        CommercialsPage.OpenChannel(row.Id,$"{row.Number} · {row.Name}");
    }
    private async void ImportIptv_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning)return;
        var picker=new XtreamProviderWindow(true){Owner=this};if(picker.ShowDialog()!=true)return;
        SetOperationState(true,"Importing selected stations…");int saved=0;
        try
        {
            using var service=new ChannelManagerService();
            foreach(var station in picker.Selected)
            {
                var original=await service.NewAsync();
                var source=new Y2Kable.Core.IptvChannel("",EpgId:station.EpgId){ProviderId=picker.ProviderId,ProviderStreamId=station.Id,ProviderFormat=station.Format};
                var branding=new Y2Kable.Core.ChannelBranding("",TimeZoneInfo.Local.Id,null,[]){Iptv=source};
                await service.SaveAsync(original,new(station.Name[..Math.Min(120,station.Name.Length)],original["number"]!.GetValue<int>(),"",false,false,branding),true,false);
                saved++;OperationStatusText.Text=$"Imported {saved} of {picker.Selected.Length} stations…";
            }
            OperationStatusText.Text=$"Imported {saved} stations. Select a channel and use Edit Channel to change its number, name or appearance.";
        }
        catch{OperationStatusText.Text=$"Imported {saved} of {picker.Selected.Length} stations. The remaining stations could not be saved. Check the host connection and available channel numbers before retrying.";}
        finally{SetOperationState(false,OperationStatusText.Text);await RefreshSnapshotAsync(true);}
    }
    private async void ExportChannel_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning)return;
        if(ChannelManagerGrid.SelectedItem is not ChannelHealthRow row){OperationStatusText.Text="Select a channel to export.";return;}
        using var manager=new ChannelManagerService();
        try
        {
            var review=new ChannelExportWindow(row.Name,()=>manager.ExportCounts(row.Id),
                owner=>CommercialsPage.OpenChannel(row.Id,row.Name,owner)){Owner=this};
            if(review.ShowDialog()!=true)return;
        }
        catch(Exception ex){OperationStatusText.Text=ex.Message;return;}
        await RunOperationAsync("Exporting "+row.Name+"…",async _=>{using var service=new ChannelManagerService();var folder=await Task.Run(()=>service.ExportChannelAsync(row.Id));return(true,"Exported to "+folder);});
    }
    private async void AddChannel_Click(object sender, RoutedEventArgs e) => await OpenChannelEditor(null);
    private async void EditChannel_Click(object sender, RoutedEventArgs e)
    {
        if (ChannelManagerGrid.SelectedItem is ChannelHealthRow row) await OpenChannelEditor(row);
        else OperationStatusText.Text = "Select a channel to edit.";
    }
    private async Task OpenChannelEditor(ChannelHealthRow? row,bool import=false)
    {
        if (_operationRunning) return;
        SetOperationState(true, "Loading channel settings…");
        try
        {
            using var service = new ChannelManagerService();
            var original = row is null ? await service.NewAsync() : await service.GetAsync(row.Id) ?? throw new InvalidOperationException("Channel not found.");
            var kids = row is not null && service.HideDuringKidMode(row.Id);
            var window = new ChannelEditorWindow(service, original, row is null, kids,import) { Owner = this };
            _editingChannel = true;
            UpdateActivity();
            if (window.ShowDialog() == true) OperationStatusText.Text = window.ChannelDeleted
                ? "Channel deleted. Media files and imported programs were kept."
                : "Channel saved. Connected local players pick up changes automatically.";
            else OperationStatusText.Text = "Channel editing canceled.";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Channel settings"); }
        finally { _editingChannel = false; SetOperationState(false, OperationStatusText.Text); await RefreshSnapshotAsync(true); }
    }
    private async void ChannelVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.DataContext is not ChannelHealthRow row) return;
        var kidsOnly = Equals(box.Tag, "Kids");
        var value = box.IsChecked == true;
        box.IsChecked = kidsOnly ? row.HideDuringKidMode : row.Hidden;
        if (_operationRunning) return;
        await RunOperationAsync("Saving channel visibility…", async _ =>
        {
            using var service = new ChannelManagerService();
            var current = await service.GetAsync(row.Id) ?? throw new InvalidOperationException("Channel not found.");
            var kids = service.HideDuringKidMode(row.Id);
            if ((current["stealth"]?.GetValue<bool>() ?? false) != row.Hidden || kids != row.HideDuringKidMode)
                throw new InvalidOperationException("Channel visibility changed elsewhere. Refresh and try again.");
            await service.SaveAsync(current, new(current["name"]!.GetValue<string>(), current["number"]!.GetValue<int>(), current["icon"]?["path"]?.GetValue<string>() ?? "", kidsOnly ? row.Hidden : value, kidsOnly ? value : kids), false, kids);
            return (true, kidsOnly ? "Kid Mode channel rule saved and enforced by Y2Kable on this PC." : "Channel visibility saved; no content or schedules deleted.");
        });
    }
    private async void EditChannelPrograms_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        if (ChannelManagerGrid.SelectedItem is not ChannelHealthRow row) { OperationStatusText.Text = "Select a channel first."; return; }
        using var service = new ChannelManagerService();
        if(service.Branding.Load(row.Id)?.Archive is not null)
        {
            var channel=new ChannelAssignment(row.Id,int.Parse(row.Number),row.Name);
            var programs=new ChannelProgramsWindow($"{row.Number} · {row.Name}",
                ()=>Task.FromResult(ArchiveProgramService.Programs(service.Branding,row.Id)),
                ()=>{},
                program=>{
                    if(program.LinkedProgram is not {} key){
                        new ProgramAdderWindow(channel,service.Branding,program.Name){Owner=this}.ShowDialog();
                        return;
                    }
                    var saved=service.Branding.Load(row.Id);
                    if(saved?.Archive?.AtlasRarity is not {} weights)return;
                    var picker=new ComboBox{ItemsSource=FrequencyChoice.All,SelectedItem=FrequencyChoice.All.Single(f=>f.Value==weights.GetValueOrDefault(key,50)),Margin=new Thickness(0,12,0,12)};
                    var panel=new StackPanel{Margin=new Thickness(18)};
                    panel.Children.Add(new TextBlock{Text=program.Name+" · Frequency on this channel only",TextWrapping=TextWrapping.Wrap});
                    panel.Children.Add(picker);
                    var dialog=new Window{Title="Linked Program",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=390,SizeToContent=SizeToContent.Height,Content=panel};
                    var save=new Button{Content="Save frequency",Padding=new Thickness(12,6,12,6),IsDefault=true};
                    panel.Children.Add(save);
                    save.Click+=async (_,_)=>{
                        if(picker.SelectedItem is not FrequencyChoice choice)return;
                        save.IsEnabled=false;picker.IsEnabled=false;
                        try{
                            await Task.Run(()=>ArchiveProgramService.SaveLinkedFrequency(service.Branding,row.Id,key,choice.Value,saved.Revision));
                            if(dialog.IsVisible)dialog.DialogResult=true;
                        }catch(Exception ex){MessageBox.Show(ex.Message,"Linked Program");save.IsEnabled=picker.IsEnabled=true;}
                    };
                    dialog.ShowDialog();
                },()=>OpenHybridSource(channel,service.Branding)){Owner=this};
            programs.ShowDialog();await RefreshSnapshotAsync(true);return;
        }
        if(service.Branding.Load(row.Id) is {} special && (special.Music is not null||special.Iptv is not null||special.Weather is not null||special.Archive is not null)){await OpenChannelEditor(row);return;}
        var window = new ChannelProgramsWindow($"{row.Number} · {row.Name}", () => service.ProgramsAsync(row.Id), () =>
        {
            var editor = new ProgramAdderWindow((ProgramEditContext?)null, new ChannelAssignment(row.Id, int.Parse(row.Number), row.Name)) { Owner = this };
            editor.ShowDialog();
        }) { Owner = this };
        window.ShowDialog();
        _ = RefreshSnapshotAsync(true);
    }
}
