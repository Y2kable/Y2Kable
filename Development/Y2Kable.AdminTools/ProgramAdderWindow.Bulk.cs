using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    // Only the original window owns the dialog. Each tab owns a complete editor,
    // including its bindings, in-progress corrections and uncommitted bumpers.
    private BulkSession? _bulkSession;
    private BulkSession? _bulkGroup;
    private ProgramAdderWindow DialogHost => _bulkGroup?.Host ?? this;

    private async void BulkAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || _loadingChannels || _bulkSession != null || _bulkGroup != null ||
            _editContext != null || _archiveContext != null) return;

        var picker = new OpenFolderDialog
        {
            Title = "Choose the parent folder containing one folder per program",
            InitialDirectory = Directory.Exists(FolderTextBox.Text) ? FolderTextBox.Text : BrowseDefault
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (_analysis != null)
            {
                if (MessageBox.Show(this, "Save this preview as an unfinished import and start Bulk Add?",
                    "Bulk Add", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                SaveImportDraft();
            }
            await StartBulkAsync(picker.FolderName);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "Bulk Add", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string? FolderIssue(ProgramAnalysis analysis, ExistingProgramSetup? existing) =>
        existing?.Registered == true ? "That program is already registered. Choose another folder." :
        !analysis.Files.Any(file => file.SizeBytes > 0) ? "No usable videos found. Choose another folder." : null;

    private void ShowAppendNotice(string message)
    {
        AppendNotice.Text = message;
        AppendNotice.Visibility = Visibility.Visible;
    }

    // The same button moves from the single editor into the scrollable tab strip.
    private async void AddShow_Click(object sender, RoutedEventArgs e)
    {
        var current = _bulkSession?.Current ?? this;
        if (_editContext != null || _archiveContext != null || _loadingChannels ||
            current._operationRunning || _bulkSession?.Busy == true) return;
        try
        {
            if (current.PickProgramFolder() is not { } folder) return;
            if (_bulkSession != null)
            {
                await _bulkSession.AppendAsync(folder);
                return;
            }
            if (_analysis == null)
            {
                await InspectSelectionAsync(firstFolder: folder);
                return;
            }
            if (_previewNeedsRescan || !ExistingSelectionCurrentPath())
            {
                ShowAppendNotice("Scan the current path before adding another program.");
                return;
            }
            await StartSessionAsync(session => session.AppendAsync(folder));
        }
        catch (Exception error) { current.ShowAppendNotice(error.Message); }
    }

    private Task StartBulkAsync(string parent) => StartSessionAsync(session => session.ScanAsync(parent));

    private async Task StartSessionAsync(Func<BulkSession, Task> start)
    {
        var session = new BulkSession(this);
        _bulkSession = session;
        try { await start(session); }
        finally
        {
            if (session.Current == null)
            {
                session.Detach();
                _bulkSession = null;
                Content = EditorSurface;
            }
        }
    }

    private bool CommitFileEdits() => CandidateGrid.CommitEdit(DataGridEditingUnit.Cell, true) &&
        CandidateGrid.CommitEdit(DataGridEditingUnit.Row, true);

    private sealed class BulkSession
    {
        internal ProgramAdderWindow Host { get; }
        internal ProgramAdderWindow? Current { get; private set; }
        private readonly List<ProgramAdderWindow> pages = [];
        private readonly Dictionary<ProgramAdderWindow, Button> tabs = [];
        private readonly Dictionary<ProgramAdderWindow, string> errors = [];
        private readonly Grid surface = new();
        private readonly Grid viewport = new();
        private readonly StackPanel strip = new() { Orientation = Orientation.Horizontal };
        private readonly ScrollViewer scroll = new()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        private readonly TextBlock activity = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15 };
        private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 10), Foreground = NormalBrush };
        private readonly ProgressBar progress = new() { Height = 6 };
        private readonly Border shade;
        private CancellationTokenSource? operation;
        private ProgramAdderWindow? scanning;
        private readonly string draftFolder;
        private bool registering;
        private bool closed;
        internal bool Busy => operation != null || Current?._operationRunning == true;

        internal BulkSession(ProgramAdderWindow host)
        {
            Host = host;
            draftFolder = Path.Combine(host.DraftStorageRoot ?? ImportSessionStore.Root,
                "Bulk " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff"));
            scroll.Content = strip;
            scroll.PreviewMouseWheel += (_, e) =>
            {
                if (scroll.ScrollableWidth <= 0) return;
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
                e.Handled = true;
            };
            var stop = new Button { Content = "STOP", HorizontalAlignment = HorizontalAlignment.Right,
                Style = (Style)host.FindResource("SilverButton"), Margin = new(0, 14, 0, 0) };
            stop.Click += (_, _) => Stop();
            shade = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(185, 12, 15, 19)),
                Child = new Border
                {
                    Style = (Style)host.FindResource("Section"), MaxWidth = 540, Margin = new(20),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new StackPanel { Children = { activity, detail, progress, stop } }
                }
            };
            host.Content = null;
            viewport.Children.Add(host.EditorSurface);
            surface.Children.Add(viewport);
            surface.Children.Add(shade);
            host.Content = surface;
        }

        internal void Detach() => viewport.Children.Clear();

        private CancellationToken Begin(string label)
        {
            operation = new();
            viewport.IsEnabled = false;
            shade.Visibility = Visibility.Visible;
            activity.Text = label;
            detail.Text = "";
            progress.IsIndeterminate = true;
            return operation.Token;
        }

        private void End()
        {
            shade.Visibility = Visibility.Collapsed;
            viewport.IsEnabled = true;
            scanning = null;
            operation?.Dispose();
            operation = null;
        }

        private void Stop()
        {
            detail.Text = "Stopping after the current operation…";
            operation?.Cancel();
            Current?._operationCancellation?.Cancel();
        }

        internal void ReportScan(ProgramAdderWindow page, string message)
        {
            if (scanning == page && operation?.IsCancellationRequested == false) detail.Text = message;
        }

        internal async Task ScanAsync(string parent)
        {
            var token = Begin("Looking for program folders…");
            try
            {
                var folders = await Task.Run(() => Directory.EnumerateDirectories(parent)
                    .Where(path =>
                    {
                        token.ThrowIfCancellationRequested();
                        return !Path.GetFileName(path).Equals("_conversion-work", StringComparison.OrdinalIgnoreCase);
                    }).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(), token);
                if (folders.Length == 0) throw new IOException("Choose a parent folder with a separate folder for each program.");
                progress.IsIndeterminate = false;
                progress.Maximum = folders.Length;
                progress.Value = 0;
                for (int i = 0; i < folders.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    activity.Text = $"Scanning {i + 1} of {folders.Length}  ·  {Path.GetFileName(folders[i])}";
                    detail.Text = "Reading program files…";
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    var page = CreatePage(folders[i]);
                    AddPage(page);
                    scanning = page;
                    await page.InspectSelectionAsync(cancellation: token);
                    scanning = null;
                    token.ThrowIfCancellationRequested();
                    if (page._existingSetup?.Registered == true || (!page._previewNeedsRescan && page._rows.Count == 0))
                        page.SkipProgram.IsChecked = true;
                    progress.Value = i + 1;
                }
                // Keep automatic exclusions visible, but make the first editable tab the template.
                var first = pages.FirstOrDefault(p => IsPending(p) && !p._previewNeedsRescan && p._rows.Count > 0)
                    ?? pages.FirstOrDefault(IsPending) ?? pages[0];
                if (pages[0] != first)
                {
                    pages.Remove(first);
                    pages.Insert(0, first);
                    strip.Children.Remove(tabs[first]);
                    strip.Children.Insert(0, tabs[first]);
                }
                PrepareStrip();
                foreach (var page in pages) Refresh(page);
                Select(first);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Host.SetStatus("Bulk scan stopped. No programs added.", NormalBrush);
            }
            finally
            {
                End();
                if (Current == null) ReleasePages();
            }
        }

        private ProgramAdderWindow CreatePage(string folder)
        {
            var page = new ProgramAdderWindow((ProgramEditContext?)null, Host._initialChannel)
            {
                _bulkGroup = this,
                DraftStorageRoot = draftFolder
            };
            page.Content = null;
            page.FolderTextBox.Text = folder;
            page.ChannelCombo.ItemsSource = Host.ChannelCombo.ItemsSource;
            page.RefreshChannelIdentities(Host._currentChannelChoices);
            page.ChannelCombo.SelectedIndex = 0;
            page.AddInitialChannel();
            return page;
        }

        private void AddPage(ProgramAdderWindow page)
        {
            page._bulkGroup = this;
            var tab = new Button
            {
                Style = (Style)Host.FindResource("RemoteButton"), Height = 34, Margin = new(2),
                Padding = new(12, 0, 12, 0), ToolTip = page.FolderTextBox.Text
            };
            tab.Click += (_, _) =>
            {
                if (Busy || page == Current || !CommitActive()) return;
                Propagate();
                Select(page);
            };
            strip.Children.Insert(pages.Count, tab);
            pages.Add(page);
            tabs.Add(page, tab);
            page.BulkDetails.Visibility = Visibility.Visible;
            page.EditorSteps.Text = "BULK ADD  ·  INSPECT  ·  REGISTER";
            page.FolderTextBox.IsReadOnly = true;
            page.SelectFolderButton.Visibility = page.SelectFileButton.Visibility =
                page.BulkAddButton.Visibility = page.AddAnywayPanel.Visibility =
                page.ResumeDraftButton.Visibility = Visibility.Collapsed;
            page.MediaLocationHint.Text = "One program per folder, including its season folders. Scan again to refresh this folder.";
            page.SkipProgram.Click += (_, _) => Refresh(page);
        }

        private void PrepareStrip()
        {
            if (Host.AddShowButton.Parent != strip)
            {
                Host.TabSlot.Child = null;
                strip.Children.Add(Host.AddShowButton);
            }
            var first = pages[0];
            tabs[first].Visibility = pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            first.BulkCopyOptions.Visibility = pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static bool SameRoot(string left, string right) =>
            string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right),
                StringComparison.OrdinalIgnoreCase);

        internal async Task AppendAsync(string folder)
        {
            if (Busy || registering || closed) return;
            var previous = Current ?? Host;
            IEnumerable<ProgramAdderWindow> existing = Current == null ? [Host] : pages;
            const string duplicate = "That folder or one of its videos is already in this import.";
            if (existing.Any(p => p._analysis != null && SameRoot(p._analysis.ContentRoot, folder)))
            {
                previous.ShowAppendNotice(duplicate);
                return;
            }

            // Inspect off-screen. Only a successful scan may turn the first editor into
            // a tab or consume a pending one-time copy from the first tab.
            var token = Begin("Scanning " + Path.GetFileName(folder) + "…");
            ProgramAdderWindow? candidate = null;
            try
            {
                scanning = candidate = CreatePage(folder);
                await candidate.InspectSelectionAsync(cancellation: token);
                token.ThrowIfCancellationRequested();
                if (candidate._previewNeedsRescan || candidate._analysis == null)
                {
                    previous.ShowAppendNotice(candidate.StatusText.Text);
                    return;
                }
                if (FolderIssue(candidate._analysis, candidate._existingSetup) is { } issue)
                {
                    previous.ShowAppendNotice(issue);
                    return;
                }
                var paths = candidate._rows.Select(r => r.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (existing.Any(p => (p._analysis != null && SameRoot(p._analysis.ContentRoot, candidate._analysis.ContentRoot))
                    || p._rows.Any(r => paths.Contains(r.FullPath))))
                {
                    previous.ShowAppendNotice(duplicate);
                    return;
                }
                if (!previous.CommitFileEdits()) return;
                previous.AppendNotice.Visibility = Visibility.Collapsed;
                if (Current == null)
                {
                    // Retain the actual editor, including pending bumpers and in-grid edits.
                    AddPage(Host);
                    if (Host._existingSetup?.Registered == true || Host._rows.Count == 0)
                        Host.SkipProgram.IsChecked = true;
                }
                AddPage(candidate);
                PrepareStrip();
                Propagate();
                Refresh(pages[0]);
                Select(candidate);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (candidate != null && !tabs.ContainsKey(candidate)) ReleasePage(candidate);
                End();
            }
        }

        private static bool IsPending(ProgramAdderWindow p) =>
            !p.ImportCompleted && p._existingSetup?.Registered != true && p.SkipProgram.IsChecked != true;

        private bool CommitActive() => Current?.CommitFileEdits() ?? true;

        private void Propagate()
        {
            var first = pages[0];
            if (Current != first || first.ImportCompleted) return;
            bool assignments = first.CopyChannels.IsChecked == true, weights = first.CopyWeights.IsChecked == true;
            if (!assignments && !weights) return;
            foreach (var page in pages.Skip(1).Where(IsPending))
                first.CopyBulkChannelsTo(page, assignments, weights);
            first.CopyChannels.IsChecked = first.CopyWeights.IsChecked = false;
        }

        private void Select(ProgramAdderWindow page)
        {
            if (Current == page)
            {
                page.ProgramFormScroll.ScrollToTop();
                return;
            }
            var previous = Current;
            if (previous != null) previous.TabSlot.Child = null;
            viewport.Children.Clear();
            Current = page;
            page.TabSlot.Child = scroll;
            viewport.Children.Add(page.EditorSurface);
            if (previous != null) Refresh(previous);
            Refresh(page);
            page.ProgramFormScroll.ScrollToTop();
            // Wait for the newly attached strip to measure its full width.
            page.Dispatcher.InvokeAsync(() =>
            {
                if (!closed && Current == page) tabs[page].BringIntoView();
            }, DispatcherPriority.Loaded);
        }

        private static string Label(ProgramAdderWindow page) =>
            string.IsNullOrWhiteSpace(page.ShowTitleTextBox.Text)
                ? Path.GetFileName(page.FolderTextBox.Text) : page.ShowTitleTextBox.Text.Trim();

        private static string? ReviewIssue(ProgramAdderWindow page)
        {
            if (page._previewNeedsRescan || page._analysis == null) return "Scan this folder again. " + page.StatusText.Text;
            if (page._rows.Count == 0) return "No video files found. Rescan or skip this folder.";
            if (!page._rows.Any(r => r.IsIncluded)) return "Include at least one file or skip this program.";
            if (!page.TryImportYear(false, out _)) return YearError;
            if (string.IsNullOrWhiteSpace(page.ShowTitleTextBox.Text)) return "Enter a program title.";
            if (!page.CanImport()) return "Review the included files and placement settings.";
            return null;
        }

        internal void Refresh(ProgramAdderWindow page)
        {
            if (!tabs.TryGetValue(page, out var tab)) return;
            if (page._operationRunning) errors.Remove(page);
            bool existing = page._existingSetup?.Registered == true;
            bool complete = page.ImportCompleted;
            bool skipped = page.SkipProgram.IsChecked == true;
            var issue = page._operationRunning || existing || complete ? null : ReviewIssue(page);
            bool flagged = page._rows.Any(r => r.IsIncluded && r.TypeReviewReason.Length > 0);
            var error = errors.GetValueOrDefault(page);
            string state = complete ? "Added" : existing ? "Registered" : skipped ? "Skipped" :
                page._operationRunning ? "Working…" : error != null ? "Failed" :
                issue != null || flagged ? "Review" : "";
            tab.Content = Label(page) + (state.Length == 0 ? "" : "  ·  " + state);
            tab.Background = (Brush)Host.FindResource(Current == page ? "KidsBlue" : "GuideBlue");
            tab.Foreground = state is "Review" or "Failed" ? Brushes.Gold : Brushes.White;
            tab.IsEnabled = !complete;
            page.SkipProgram.IsEnabled = !existing && !complete && !page._operationRunning;
            page.RestoreSetupButton.Visibility = page.EditExistingButton.Visibility = Visibility.Collapsed;
            page.ImportButton.Content = "ADD ALL PROGRAMS";
            page.ImportButton.IsEnabled = !page._operationRunning && pages.Any(IsPending);
            page.BulkStatus.Text = existing ? "Already registered. Use Edit Program to change this program." :
                skipped && page._rows.Count == 0 ? "No videos found. Scan again and clear Skip this program to include it." :
                skipped ? "This folder will be skipped. Clear Skip this program to include it." :
                error ?? issue ?? (flagged ? "Check the possible specials in Review file types." :
                $"Program {pages.IndexOf(page) + 1} of {pages.Count}  ·  {pages.Count(IsPending)} selected");
        }

        private bool Validate(ProgramAdderWindow[] pending)
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var page in pending)
            {
                errors.Remove(page);
                if (ReviewIssue(page) == null && !roots.Add(page._analysis!.ContentRoot))
                    errors[page] = "Another selected tab uses the same program folder.";
                Refresh(page);
            }
            if (pending.FirstOrDefault(p => errors.ContainsKey(p) || ReviewIssue(p) != null) is { } problem)
            {
                Select(problem);
                return false;
            }
            foreach (var page in pending)
            {
                if (page.FilesNeedingTypeReview().Length == 0) continue;
                Select(page);
                if (!page.ReviewFileTypesBeforeImport()) return false;
            }
            return true;
        }

        private async Task<bool> CheckFilesAsync(ProgramAdderWindow[] pending)
        {
            var token = Begin("Checking included files…");
            try
            {
                foreach (var page in pending)
                {
                    detail.Text = Label(page);
                    var paths = page._rows.Where(r => r.IsIncluded).Select(r => r.FullPath).ToArray();
                    var missing = await Task.Run(() => paths.Where(path =>
                    {
                        token.ThrowIfCancellationRequested();
                        return !File.Exists(path);
                    }).ToArray(), token);
                    if (missing.Length > 0)
                    {
                        errors[page] = $"{missing.Length} missing file(s). Reconnect them or uncheck them before importing.";
                        page.StatusText.ToolTip = string.Join("\n", missing);
                        Refresh(page);
                    }
                }
                token.ThrowIfCancellationRequested();
                if (pending.FirstOrDefault(errors.ContainsKey) is not { } problem) return true;
                Select(problem);
                return false;
            }
            finally { End(); }
        }

        private bool Confirm(ProgramAdderWindow[] pending)
        {
            int count = pending.Sum(p => p._rows.Count(r => r.IsIncluded));
            var destinations = pending.SelectMany(p => p._channelRows).Select(c => c.ChannelId).Distinct().Count();
            var prompt = $"Add {pending.Length} program(s) with {count} checked file(s)? " +
                $"{pages.Count - pending.Length} tab(s) will be left out.\n\n" +
                $"Programs will use their own settings. {destinations} channel(s) may have their rotations rebuilt. " +
                "Programs without a channel assignment will be added to the library only.\n\n" +
                "Videos stay in place. Y2Kable saves its own labeled NFOs and leaves original NFOs untouched. " +
                "Tunarr may also index neighboring files, but only checked files will be added to channels.\n\n" +
                BreakScanExplanation.Text;
            return Host.ImportConfirmationOverride?.Invoke(prompt) ??
                MessageBox.Show(Host, prompt, "Add all programs?", MessageBoxButton.OKCancel,
                    MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        }

        internal async Task RegisterAsync()
        {
            if (Busy || registering || !CommitActive()) return;
            registering = true;
            try
            {
                Propagate();
                var pending = pages.Where(IsPending).ToArray();
                if (pending.Length == 0 || !Validate(pending) || !await CheckFilesAsync(pending) || !Confirm(pending)) return;
                var token = Begin("Adding programs…");
                progress.Maximum = pending.Length;
                progress.IsIndeterminate = false;
                progress.Value = 0;
                try
                {
                    foreach (var page in pending)
                    {
                        if (token.IsCancellationRequested) break;
                        activity.Text = $"Adding {progress.Value + 1} of {pending.Length}  ·  {Label(page)}";
                        detail.Text = "Preparing program…";
                        await Dispatcher.Yield(DispatcherPriority.Background);
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            var position = progress.Value;
                            var reporter = new Progress<string>(message =>
                            {
                                if (operation?.Token == token && progress.Value == position && !token.IsCancellationRequested)
                                    detail.Text = message;
                            });
                            if (!page.TryImportYear(false, out var year)) throw new IOException(YearError);
                            var result = await page.RegisterReviewedAsync(year, false, reporter, token);
                            if (!result.Success) errors[page] = result.Message;
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                        catch (Exception error)
                        {
                            page.ReportImportError("Adding " + Label(page), error);
                            errors[page] = page.StatusText.Text;
                        }
                        progress.Value++;
                        Refresh(page);
                    }
                }
                finally { End(); }
                var remaining = pages.Where(IsPending).ToArray();
                var summary = $"{pages.Count(p => p.ImportCompleted)} added, {remaining.Length} remaining, " +
                    $"{pages.Count(p => !p.ImportCompleted && !IsPending(p))} skipped.";
                if (remaining.Length == 0)
                {
                    MessageBox.Show(Host, summary, "Bulk Add complete", MessageBoxButton.OK, MessageBoxImage.Information);
                    Host.DialogResult = true;
                    return;
                }
                var next = remaining.FirstOrDefault(errors.ContainsKey) ?? remaining[0];
                Select(next);
                Refresh(next);
                var failed = remaining.Where(errors.ContainsKey).ToArray();
                string names = string.Join("\n", failed.Take(8).Select(p => Label(p) + " — " + errors[p].Split('\n')[0]));
                if (failed.Length > 8) names += $"\nAnd {failed.Length - 8} more. See the marked tabs.";
                MessageBox.Show(Host, summary + "\n\n" + names +
                    "\n\nReview the remaining tabs and choose Add All Programs to retry. Completed programs will be skipped.",
                    token.IsCancellationRequested ? "Bulk Add stopped" : "Bulk Add needs attention",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (OperationCanceledException) { Current?.SetStatus("Stopped. Your choices are still open.", WarningBrush); }
            catch (Exception ex) { MessageBox.Show(Host, ex.Message, "Bulk Add", MessageBoxButton.OK, MessageBoxImage.Error); }
            finally { registering = false; }
        }

        private void ReleasePages()
        {
            // WPF tracks even never-shown Window objects until Close is called.
            // The host has already handled draft persistence for pending tabs.
            foreach (var page in pages)
                if (page != Host) ReleasePage(page);
        }

        private static void ReleasePage(ProgramAdderWindow page)
        {
            page.Closing -= page.Window_Closing;
            page._service.Dispose();
            page.Close();
        }

        internal bool TryClose()
        {
            if (closed) return true;
            if (Busy) { Stop(); return false; }
            if (!CommitActive()) return false;
            try
            {
                foreach (var page in pages.Where(IsPending)) page.SaveImportDraft();
            }
            catch (Exception error)
            {
                MessageBox.Show(Host, error.Message, "Could not save unfinished import", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            // The host may also be the first tab. Keep its own retry state until close.
            Host.ImportCompleted = pages.Any(page => page.ImportCompleted);
            closed = true;
            ReleasePages();
            return true;
        }
    }
}
