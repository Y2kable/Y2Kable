using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public partial class MainWindow : Window
{
    private static readonly Brush OnlineBrush = new SolidColorBrush(Color.FromRgb(49, 192, 107));
    private static readonly Brush OfflineBrush = new SolidColorBrush(Color.FromRgb(217, 74, 80));
    private static readonly Brush ActiveNavBrush = new SolidColorBrush(Color.FromRgb(79, 134, 190));
    private static readonly Brush IdleNavBrush = new SolidColorBrush(Color.FromRgb(23, 59, 104));

    private TunarrAdminService _service = new();
    private readonly DispatcherTimer _clockTimer;
    private readonly Func<Task<AdminRefreshResult>> _refreshLoader;
    private readonly Func<Task<AdminRefreshResult>> _displayLoader;
    private bool _operationRunning;
    private bool _refreshRunning;
    private bool _closed;
    private int _operationRevision;

    public MainWindow() : this(null, true) { }

    // Injectable read-only loader allows delayed/offline startup tests without live services.
    internal MainWindow(Func<Task<AdminRefreshResult>>? refreshLoader, bool startTimers)
    {
        InitializeComponent();
        Activated+=(_,_)=>{if(MaintenancePage.IsVisible && !_operationRunning)RefreshOfflineMode();};
        CompactWindowLayout.Attach(this);
        CompactWindowLayout.PinActivity(this,ActivityFooter);
        _refreshLoader = refreshLoader ?? LoadRefreshInBackgroundAsync;
        _displayLoader = refreshLoader ?? (() => LoadRefreshInBackgroundAsync(diagnostics: false));
        SelectPage("Dashboard");
        ClockText.Text = DateTime.Now.ToString("h:mm tt");
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => ClockText.Text = DateTime.Now.ToString("h:mm tt");

        if (startTimers)
        {
            _clockTimer.Start();
            ContentRendered += FirstRendered;
        }
    }

    private async void FirstRendered(object? sender, EventArgs e)
    {
        ContentRendered -= FirstRendered;
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        if (_closed) return;
        using var activity = TrackActivity();
        try
        {
            var revision = _operationRevision;
            var result = await _displayLoader();
            if (!_closed && !_operationRunning && revision == _operationRevision) ApplyRefresh(result);
        }
        catch (Exception ex) { if (!_closed) OperationStatusText.Text = "Dashboard unavailable. Use Refresh when ready. " + ex.Message; }
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page }) SelectPage(page);
    }

    private int _activityCount;
    internal IDisposable TrackActivity()
    {
        _activityCount++;
        UpdateActivity();
        return new ActivityScope(() => { _activityCount--; UpdateActivity(); });
    }
    private sealed class ActivityScope(Action end) : IDisposable
    {
        public void Dispose() => end();
    }
    private bool _editingChannel;
    private void UpdateActivity()
    {
        bool busy = (_operationRunning && !_editingChannel) || _activityCount > 0;
        ActivityBar.IsIndeterminate = busy;
        ActivityFooter.Visibility = ActivityBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ProgramActivityText.Visibility = busy ? ProgramsPage.Visibility : Visibility.Collapsed;
        ProgramActivityText.Text = _operationRunning ? OperationStatusText.Text
            : _refreshRunning ? "Checking server and library…" : "Loading…";
    }

    private void SelectPage(string page)
    {
        // WPF realizes the selected page during the next layout/render pass.
        var rendering = TrackActivity();
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(rendering.Dispose));
        DashboardPage.Visibility = page == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        ProgramsPage.Visibility = page == "Programs" ? Visibility.Visible : Visibility.Collapsed;
        ChannelsPage.Visibility = page == "Channels" ? Visibility.Visible : Visibility.Collapsed;
        OnDemandPage.Visibility = page == "OnDemand" ? Visibility.Visible : Visibility.Collapsed;
        SchedulerPage.Visibility = page == "Scheduler" ? Visibility.Visible : Visibility.Collapsed;
        DetailedGuidePage.Visibility = page == "DetailedGuide" ? Visibility.Visible : Visibility.Collapsed;
        CommercialsPage.Visibility = page == "Commercials" ? Visibility.Visible : Visibility.Collapsed;
        FamilyPage.Visibility = page == "Family" ? Visibility.Visible : Visibility.Collapsed;
        if(page=="Maintenance")RefreshOfflineMode();
        MaintenancePage.Visibility = page == "Maintenance" ? Visibility.Visible : Visibility.Collapsed;
        UpdateActivity();


        foreach (var button in NavigationPanel.Children.OfType<Button>())
            button.Background = Equals(button.Tag, page) ? ActiveNavBrush : IdleNavBrush;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshSnapshotAsync(silent: false);

    private Task<AdminRefreshResult> LoadRefreshInBackgroundAsync() => LoadRefreshInBackgroundAsync(diagnostics: true);
    private Task<AdminRefreshResult> LoadRefreshInBackgroundAsync(bool diagnostics) => Task.Run(async () =>
    {
        string? availabilityError = null;
        try { if (diagnostics) { using var maintenance = new Y2Kable.Library.LibraryMaintenance(); await maintenance.ReconcileAsync(); } }
        catch (Exception ex) { availabilityError = "Availability check: " + ex.Message; }
        var snapshotTask = _service.GetSnapshotAsync(includeLibraryDiagnostics: diagnostics);
        IReadOnlyList<ProgramInventoryRow>? inventory = null;
        string? inventoryError = null;
        try { inventory = ProgramInventory.Load(includeArchive:true); }
        catch (Exception ex) { inventoryError = "Library inventory unavailable: " + ex.Message; }
        var mediaOnline = inventory?.Any(r => r.Available > 0) == true;
        var snapshot = await snapshotTask;
        if (inventory is not null)
        {
            var channelsById = snapshot.Channels.ToLookup(c => c.Id);
            inventory = inventory.Select(row => row.Edit.IsArchive ? row with { Edit = row.Edit with {
                Channels = row.Edit.EffectiveChannels.Select(c => channelsById[c.ChannelId].FirstOrDefault() is {} ch
                    ? c with { Name=ch.Name, Number=int.Parse(ch.Number) } : c).ToArray()
            }} : row).ToArray();
        }
        if (!diagnostics && inventory is not null) snapshot = snapshot with { AvailablePrograms = inventory.Sum(r => r.Available) };
        return new AdminRefreshResult(snapshot, inventory, mediaOnline, inventoryError ?? availabilityError);
    });

    private void CleanupLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        new LibraryCleanupWindow { Owner = this }.ShowDialog();
        _ = RefreshSnapshotAsync(false);
    }

    internal async Task RefreshSnapshotAsync(bool silent)
    {
        if (_closed || _operationRunning || _refreshRunning) return;
        _refreshRunning = true;
        using var activity = TrackActivity();
        var revision = _operationRevision;
        if (!silent) OperationStatusText.Text = "Checking server and library in the background…";
        try
        {
            var result = await _refreshLoader();
            // A read started before an edit must not overwrite its newer result or status.
            if (_closed || _operationRunning || revision != _operationRevision) return;
            ApplyRefresh(result);
            if (result.InventoryError is not null) OperationStatusText.Text = result.InventoryError;
            else if (!silent) OperationStatusText.Text = result.Snapshot.TunarrOnline
                ? "Server health refreshed successfully."
                : "Tunarr is offline. Rearm is available.";
        }
        catch (Exception ex)
        {
            if (!_closed && !_operationRunning && revision == _operationRevision)
                OperationStatusText.Text = "Could not refresh server status: " + ex.Message;
        }
        finally
        {
            _refreshRunning = false;
        }
    }

    private void ApplyRefresh(AdminRefreshResult result)
    {
        ApplySnapshot(result.Snapshot);
        if (result.Inventory is not null)
        {
            SetProgramInventory(result.Inventory);
            ApplyOnDemandCatalog(result.Inventory);
        }
    }

    private void ApplySnapshot(AdminSnapshot snapshot)
    {
        TopStatusDot.Fill = snapshot.TunarrOnline ? OnlineBrush : OfflineBrush;
        SystemStatusDot.Fill = snapshot.TunarrOnline ? OnlineBrush : OfflineBrush;
        TopStatusText.Text = snapshot.TunarrOnline ? "SERVER ONLINE" : "TUNARR OFFLINE";
        SystemStatusText.Text = snapshot.TunarrOnline ? "ONLINE" : "OFFLINE";
        SystemHeadline.Text = snapshot.TunarrOnline ? "Core television service is ready" : "Tunarr needs attention";
        TunarrDetailText.Text = snapshot.TunarrOnline ? (snapshot.TunarrVersion == "Not checked" ? "Connected · Channel list loaded" : $"Connected · Version {snapshot.TunarrVersion}") :
            $"Not responding at {Y2KableRuntimeConfig.Load().TunarrBaseUrl}";
        ChannelCountText.Text = snapshot.ChannelCount.ToString("N0");
        AvailableCountText.Text = snapshot.AvailablePrograms.ToString("N0");
        LastCheckedText.Text = $"Checked {snapshot.CheckedAt.LocalDateTime:h:mm:ss tt}";
        DashboardChannelGrid.ItemsSource = snapshot.Channels;
        SetChannelInventory(snapshot.Channels);
        RearmButton.Content = "FIX Y2KABLE";
    }

    private async void RearmTunarr_Click(object sender, RoutedEventArgs e)
    {
        await FixStartupAsync();
    }

    private async void RescanContent_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync("Starting safe content rescan…", _service.RescanContentAsync);
    }

    private async void AddProgram_Click(object sender, RoutedEventArgs e)
    {
        var source = ChooseProgramSource(this);
        if (source is null) return;
        try
        {
            ProgramAdderWindow window;
            if (source == "Internet Archive")
            {
                using var service = new ChannelManagerService();
                ChannelChoice[] channels;
                using (TrackActivity())
                    channels = await Task.Run(async () => (await service.CloneChoicesAsync())
                        .Where(c => c.Id is not null && c.Number.HasValue && service.Branding.Load(c.Id)?.Archive is not null)
                        .ToArray());
                if (_closed) return;
                if (channels.Length == 0)
                {
                    MessageBox.Show(this, "Create an Internet Archive channel in Channel Manager first.", "Add Program");
                    return;
                }
                var channel = ChooseProgramming(this, "Choose an Internet Archive channel", channels, c => $"{c.Number} · {c.Name}");
                if (channel is null) return;
                var assignment = new ChannelAssignment(channel.Id!, channel.Number!.Value, channel.Name);
                window = new ProgramAdderWindow(assignment, service.Branding);
            }
            else window = new ProgramAdderWindow();
            window.Owner = this;
            window.ShowDialog();
            if (window.ImportCompleted)
                await RefreshSnapshotAsync(silent: false);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Add Program"); }
    }

    private ProgramAdderWindow ProgramEditor(ProgramEditContext edit)
    {
        var window=edit.IsArchive ? new ProgramAdderWindow(edit.EffectiveChannels.FirstOrDefault()??new ChannelAssignment(new Uri(edit.ProgramId).Host,null,"Unassigned",50),new Y2Kable.Core.ChannelBrandingStore(),edit.Title) : new ProgramAdderWindow(edit);
        window.Owner=this;return window;
    }
    private async void EditProgram_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not ProgramInventoryRow row) return;
        if (ShowHealthGrid.Items.Contains(row))
            await EditCurrentProgramAsync(row);
    }

    private async Task EditCurrentProgramAsync(ProgramInventoryRow row)
    {
        try
        {
            var window = ProgramEditor(row.Edit);
            if (window.ShowDialog() == true) await RefreshSnapshotAsync(false);
            else if (window.OpenFailed) await ReloadProgramViewsAsync();
        }
        catch (Exception ex)
        {
            // The source may have changed after this row was displayed.
            await ReloadProgramViewsAsync();
            OperationStatusText.Text = "Could not open this program. " + ex.Message;
        }
    }

    internal async Task<string?> ReloadProgramViewsAsync(bool filler = false)
    {
        // Bypass the periodic refresh guard. A pending, older snapshot must never
        // replace the inventory read after the edit, even when it finishes last.
        SetOperationState(true, "Refreshing programs and channels…");
        string? error = null;
        try
        {
            if (filler) await CommercialsPage.RefreshAfterReviewAsync();
            var result = await _displayLoader();
            if (_closed) return null;
            if (result.Inventory == null) throw new IOException(result.InventoryError ?? "Program inventory unavailable.");
            ApplyRefresh(result);
            if (OnDemandGrid.ItemsSource == null) error = OnDemandStatusText.Text;
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            // Do not leave obsolete Edit buttons behind when the library is offline.
            ShowHealthGrid.ItemsSource = null;
            OnDemandGrid.ItemsSource = null;
            OnDemandSummaryText.Text = "Catalog unavailable";
            error = "Refresh the dashboard to reload the library. " + ex.Message;
            OnDemandStatusText.Text = error;
        }
        finally { SetOperationState(false, error ?? "Programs and channels refreshed."); }
        return error;
    }

    private void ApplyOnDemandCatalog(IReadOnlyList<ProgramInventoryRow> inventory)
    {
        try
        {
            var rows = OnDemandManager.Load(inventory);
            OnDemandGrid.ItemsSource = rows;
            CollectionViewSource.GetDefaultView(rows).Filter = OnDemandRowVisible;
            var available = rows.Count(r => r.Included && r.Program.Enabled && r.Program.Available > 0);
            var excluded = rows.Count(r => !r.Included);
            var waiting = rows.Count(r => r.Included && r.Program.Enabled && r.Program.Available == 0);
            OnDemandSummaryText.Text = $"{available} available  ·  {excluded} excluded  ·  {waiting} waiting for media";
            OnDemandStatusText.Text = rows.Count == 0
                ? "No programs are registered yet. Use Add a Program to build the catalog."
                : "Included programs appear in the Y2Kable client; excluded programs remain in your library and channels.";
        }
        catch (Exception ex)
        {
            OnDemandGrid.ItemsSource = null;
            OnDemandSummaryText.Text = "Catalog unavailable";
            OnDemandStatusText.Text = ex.Message;
        }
    }

    private bool OnDemandRowVisible(object value)
    {
        if (value is not OnDemandManagementRow row) return false;
        var search = OnDemandSearchBox?.Text?.Trim() ?? "";
        if (search.Length > 0 && !new[] { row.Name, row.Type, row.Classification, row.Channels, row.Status }
                .Any(text => text.Contains(search, StringComparison.OrdinalIgnoreCase))) return false;
        var filter = (OnDemandFilterCombo?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All programs";
        return filter switch
        {
            "Included" => row.Included,
            "Excluded" => !row.Included,
            "TV series" => row.Type == "TV SERIES",
            "Movies" => row.Type == "MOVIE",
            "Kids" => row.Classification.StartsWith("KIDS"),
            "Adult restricted" => row.Classification.Contains("ADULT"),
            "Waiting for media" => row.Status == "WAITING FOR MEDIA",
            _ => true
        };
    }

    private void OnDemandFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (OnDemandGrid is not null && OnDemandGrid.ItemsSource is not null) CollectionViewSource.GetDefaultView(OnDemandGrid.ItemsSource).Refresh();
    }

    private async void RefreshOnDemand_Click(object sender, RoutedEventArgs e) => await RefreshSnapshotAsync(false);

    private async void OnDemandInclusion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.DataContext is not OnDemandManagementRow row) return;
        box.IsChecked = row.Included;
        if (_operationRunning) return;
        var next = !row.Included;
        await RunOperationAsync(next ? $"Adding {row.Name} to On Demand…" : $"Removing {row.Name} from On Demand…", async token =>
        {
            using var service = new ProgramImportService();
            await service.SetOnDemandSettingsAsync(row.Program.Edit, next, token: token);
            return (true, next ? $"{row.Name} is included in On Demand." : $"{row.Name} is excluded from On Demand. Its files and channel assignments were not changed.");
        });
    }

    private async void ClassifyOnDemand_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not OnDemandManagementRow row) return;
        var window = new ContentTagsWindow(row.Name, row.Tags, row.Type == "MOVIE") { Owner = this };
        if (window.ShowDialog() != true) return;
        await RunOperationAsync($"Saving {row.Name} classification…", async token =>
        {
            using var service = new ProgramImportService();
            await service.SetOnDemandSettingsAsync(row.Program.Edit, row.Included, window.SelectedTags, token);
            return (true, $"{row.Name} classification saved for the guide and On Demand Kid Mode.");
        });
    }

    private async void EditOnDemandProgram_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not OnDemandManagementRow row) return;
        if (OnDemandGrid.Items.Contains(row)) await EditCurrentProgramAsync(row.Program);
    }

    private async void ProgramVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.DataContext is not ProgramInventoryRow row) return;
        var enabled = !row.Enabled;
        box.IsChecked = row.Enabled;
        if (_operationRunning) return;
        var message = enabled
            ? "Show this program again? Its backed-up channel entries will be restored if the channels have not changed. No videos are copied or deleted."
            : "Hide this program? It stays gray in this list and disappears from On Demand. Its entries in manual channel lineups are removed with backups for restoration. Videos and metadata are not deleted.";
        if(row.Edit.IsArchive)message=enabled?"Show this program in its Archive channel and On Demand again? The channel schedule will be updated.":"Hide this program from its Archive channel and On Demand? Its saved titles and episode details will be kept. The channel schedule will be updated.";
        if (MessageBox.Show(this, message, enabled ? "Show program" : "Hide program", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RunOperationAsync(enabled ? "Showing program…" : "Hiding program…", async token =>
        {
            using var service = new ProgramImportService();
            await service.SetProgramEnabledAsync(row.Edit, enabled, token);
            return (true, enabled ? "Program shown." : "Program hidden. Check Show to restore it.");
        });
    }

    private async void RepairPlayback_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            "This will close Tunarr's active stream sessions so clients can reconnect cleanly. It will not alter media, schedules, metadata, favorites, or viewing history.\n\nContinue?",
            "Repair Playback", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        await RunOperationAsync("Resetting stale playback sessions…", _service.ResetPlaybackSessionsAsync);
    }

    private async void RepairTunarr_Click(object sender, RoutedEventArgs e) => await FixStartupAsync();

    private async Task FixStartupAsync()
    {
        if (_operationRunning) return;
        SetOperationState(true, "Fixing Y2Kable startup…");
        try
        {
            var result = await _service.RepairTunarrAsync();
            if (_closed) return;
            OperationStatusText.Text = result.Message;
            MessageBox.Show(this, result.Message, "Fix Y2Kable", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            var refreshed = await LoadRefreshInBackgroundAsync(diagnostics: false);
            if (!_closed) ApplyRefresh(refreshed);
        }
        catch (Exception ex) { if (!_closed) MessageBox.Show(this, ex.Message, "Fix Y2Kable", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { if (!_closed) SetOperationState(false, OperationStatusText.Text); }
    }

    private void StartupSetup_Click(object sender, RoutedEventArgs e)
    {
        try { StartupHelperClient.OpenSetup(Y2KableRuntimeConfig.Load()); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Startup Setup", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private async void StartHouseholdServer_Click(object sender, RoutedEventArgs e) =>
        await RunOperationAsync("Starting the local household server…", _service.StartHouseholdServerAsync);

    private void OpenY2Kable_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _service.StartY2Kable();
            OperationStatusText.Text = "Y2Kable client launched.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Could not launch Y2Kable", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RunOperationAsync(
        string runningMessage,
        Func<CancellationToken, Task<(bool Success, string Message)>> operation)
    {
        if (_operationRunning) return;
        SetOperationState(true, runningMessage);
        try
        {
            var result = await operation(CancellationToken.None);
            OperationStatusText.Text = result.Message;
            if (!result.Success)
                MessageBox.Show(result.Message, "Y2Kable Admin Tools", MessageBoxButton.OK, MessageBoxImage.Warning);
            await Task.Delay(800);
            var refreshed = await _refreshLoader();
            if (!_closed) ApplyRefresh(refreshed);
        }
        catch (Exception ex)
        {
            OperationStatusText.Text = "Operation failed.";
            MessageBox.Show(ex.Message, "Y2Kable Admin Tools", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetOperationState(false, OperationStatusText.Text);
        }
    }

    private void SetOperationState(bool running, string message)
    {
        if (running) _operationRevision++;
        _operationRunning = running;
        OperationStatusText.Text = message;
        UpdateActivity();
        NavigationPanel.IsEnabled = !running;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_channelShuffleRunning) { e.Cancel = true; OperationStatusText.Text = "Wait for this channel's shuffle to finish before closing."; return; }
        if(SchedulerPage.Busy){e.Cancel=true;OperationStatusText.Text="Wait for the schedule operation before closing.";return;}
        if(SchedulerPage.HasUnsavedChanges)
        {
            var answer=MessageBox.Show(this,"Save scheduler rules before closing?","Unsaved scheduler rules",MessageBoxButton.YesNoCancel);
            if(answer==MessageBoxResult.Cancel || (answer==MessageBoxResult.Yes&&!SchedulerPage.SaveBeforeClosing())){e.Cancel=true;return;}
        }
        if(CommercialsPage.IsBusy){e.Cancel=true;OperationStatusText.Text="Wait for the commercial operation, or cancel it before closing.";return;}
        if(CommercialsPage.HasUnsavedChanges)
        {
            var answer=MessageBox.Show(this,"Save commercial assignments before closing?","Unsaved commercials",MessageBoxButton.YesNoCancel);
            if(answer==MessageBoxResult.Cancel || (answer==MessageBoxResult.Yes&&!CommercialsPage.SaveBeforeClosing())){e.Cancel=true;return;}
        }
        if (FamilyPage.Model.HasUnsavedChanges)
        {
            var answer = MessageBox.Show(this, "Save your PC Controls changes before closing?", "Unsaved PC settings", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (answer == MessageBoxResult.Yes)
            {
                try { FamilyPage.Model.Save(); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Family settings not saved"); e.Cancel = true; return; }
            }
        }
        _closed = true;
        _clockTimer.Stop();
        _service.Dispose();
    }
}
