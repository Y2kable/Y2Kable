using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public partial class LibraryReviewWindow : Window
{
    private CancellationTokenSource? cancellation;
    private bool restoring;
    private readonly string configPath;
    public LibraryReviewWindow() : this(Y2KableRuntimeConfig.ResolveFilePath(), true) { }
    internal LibraryReviewWindow(string configPath, bool autoCheck)
    {
        this.configPath = configPath;
        InitializeComponent(); CompactWindowLayout.Attach(this);
        if (autoCheck) Loaded += async (_, _) => await CheckAsync();
        Closing += (_, e) => { if (restoring) { e.Cancel = true; return; } cancellation?.Cancel(); };
    }
    private async void Check_Click(object sender, RoutedEventArgs e) => await CheckAsync();
    internal async Task CheckAsync()
    {
        if (cancellation is not null || restoring) return;
        cancellation = new(); var token = cancellation.Token;
        SetBusy(true); ResultsGrid.ItemsSource = null; ParentPath.Tag = null;
        try
        {
            var config = Y2KableRuntimeConfig.Load(configPath);
            var parent = new ParentMediaFolderStore(configPath).Read();
            ParentPath.Text = parent.Length == 0 ? "No parent folder selected" : parent;
            ParentPath.Tag = parent;
            ParentStatus.Text = "Checking availability…";
            var lastReport = Environment.TickCount64;
            var progress = new Progress<string>(message => { if (cancellation?.Token == token && !token.IsCancellationRequested) StatusText.Text = message; });
            // Limit UI messages when a large tree is scanned rapidly.
            var reporting = new ThrottledProgress(message => { var now = Environment.TickCount64; if (now - lastReport >= 150) { lastReport = now; ((IProgress<string>)progress).Report(message); } });
            var result = await Task.Run(() => new LibraryReviewService(config, parent, new CommercialLibraryStore().Load().Items.Select(i => i.Path)).Check(token, reporting), token);
            token.ThrowIfCancellationRequested(); ApplyResult(result);
        }
        catch (OperationCanceledException) { StatusText.Text = "Check stopped. No library changes were made. Check again for a complete report."; ParentStatus.Text = "Check not completed"; }
        catch (Exception ex) { StatusText.Text = "Library check could not finish: " + ex.Message; ParentStatus.Text = "Check not completed"; }
        finally { cancellation.Dispose(); cancellation = null; SetBusy(false); }
    }
    internal void ApplyResult(LibraryReviewResult result)
    {
        ParentPath.Text = result.ParentFolder.Length == 0 ? "No parent folder selected" : result.ParentFolder;
        ParentPath.Tag = result.ParentFolder;
        ParentStatus.Text = result.ParentStatus;
        ResultsGrid.ItemsSource = result.Items;
        StatusText.Text = $"Check complete · {result.Items.Count} result(s) · No library changes made.";
    }
    private void SetBusy(bool busy)
    {
        CheckButton.IsEnabled = ChangeFolderButton.IsEnabled = !busy;
        StopButton.IsEnabled = busy && !restoring;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ResultsGrid.IsEnabled = !busy;
        OpenParentButton.IsEnabled = !busy && ParentPath.Tag is string { Length: > 0 };
        UpdateSelection();
    }
    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void UpdateSelection()
    {
        if (DetailText is null) return;
        var row = ResultsGrid.SelectedItem as LibraryReviewItem;
        DetailText.Text = row?.Details ?? "Select a result to see its details.";
        FileList.ItemsSource = row?.Files;
        var idle = cancellation is null && !restoring;
        ReviewButton.IsEnabled = idle && row?.CanReview == true;
        RestoreButton.IsEnabled = idle && row?.CanRestore == true;
        OpenResultButton.IsEnabled = idle && row is not null;
    }
    private void Stop_Click(object sender, RoutedEventArgs e) => cancellation?.Cancel();
    private async void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        new MediaLibraryFolderWindow(configPath) { Owner = this }.ShowDialog();
        await CheckAsync();
    }
    private void OpenParent_Click(object sender, RoutedEventArgs e) => OpenFolder(ParentPath.Tag as string);
    private void OpenResult_Click(object sender, RoutedEventArgs e) => OpenFolder((ResultsGrid.SelectedItem as LibraryReviewItem)?.Folder);
    private void OpenFolder(string? folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) throw new IOException("This folder is unavailable. Reconnect its drive or check its location.");
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Open Folder", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void Results_DoubleClick(object sender, MouseButtonEventArgs e)
    { if (ReviewButton.IsEnabled && e.OriginalSource is DependencyObject d && FindRow(d)) Review_Click(sender, e); }
    private static bool FindRow(DependencyObject d)
    { while (d is not null) { if (d is DataGridRow) return true; d = System.Windows.Media.VisualTreeHelper.GetParent(d); } return false; }
    private async void Review_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not LibraryReviewItem row || !row.CanReview || cancellation is not null || restoring) return;
        try
        {
            if (!Directory.Exists(row.Folder)) throw new IOException("This folder is no longer available. Check the library again.");
            // Existing editor retains its normal Save/Cancel boundary and known exclusions.
            new ProgramAdderWindow(row.Edit, initialSelection: row.CanAdd ? row.Folder : null) { Owner = this }.ShowDialog();
            await CheckAsync();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Review Program", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not LibraryReviewItem { CanRestore: true } row || cancellation is not null || restoring) return;
        if (MessageBox.Show(this, $"Restore the saved setup for {row.Name}?\n\n{row.Folder}\n\nThis reconnects saved registration and asks Tunarr to rescan its saved files. Returned files may be restored to existing schedules where safe. It does not add unselected files or create a new rotation.",
            "Restore Saved Setup", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        restoring = true; SetBusy(true); StatusText.Text = "Restoring saved setup…";
        try
        {
            // Recheck identity/location conflicts immediately before the existing recovery operation.
            var config = Y2KableRuntimeConfig.Load(configPath);
            var result = await Task.Run(() => new LibraryReviewService(config, new ParentMediaFolderStore(configPath).Read()).Check(CancellationToken.None));
            if (!result.Items.Any(r => r.CanRestore && string.Equals(r.Folder, row.Folder, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("The saved setup changed or no longer needs restoration. Check the library again.");
            using var service = new ProgramImportService();
            var restored = await service.RestoreSavedSetupAsync(row.Folder);
            MessageBox.Show(this, restored.Message, "Restore Saved Setup", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, "Restoration did not complete. " + ex.Message, "Restore Saved Setup", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { restoring = false; SetBusy(false); }
        await CheckAsync();
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private sealed class ThrottledProgress(Action<string> report) : IProgress<string> { public void Report(string value) => report(value); }
}
