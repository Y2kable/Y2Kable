using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow : Window
{
    private static readonly Brush GoodBrush = new SolidColorBrush(Color.FromRgb(49, 192, 107));
    private static readonly Brush WarningBrush = new SolidColorBrush(Color.FromRgb(240, 200, 91));
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(217, 74, 80));
    private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(197, 203, 207));

    private readonly ProgramImportService _service = new();
    // A disconnected media drive should not delay opening the editor.
    private static string BrowseDefault => new Y2Kable.Core.ParentMediaFolderStore().BrowseStart();
    private readonly List<ScheduleChoice> _schedules =
    [
        new("random-single", "Random single episodes", "Shuffle individual episodes. Best for sitcoms, cartoons, and shows that can air in any order."),
        new("random-pairs", "Randomized two-episode blocks", "Keep adjacent episode pairs intact, then shuffle the pairs. Best for the anime-style 2-2-2 rotation."),
        new("sequential", "Sequential", "Keep seasons and episodes in story order.")
    ];

    private ProgramAnalysis? _analysis;
    private ExistingProgramSetup? _existingSetup;
    private readonly HashSet<string> _deletedPaths=new(StringComparer.OrdinalIgnoreCase);
    private List<ProgramCandidateRow> _rows = [];
    private CancellationTokenSource? _operationCancellation;
    private bool _operationRunning;
    private bool _loadingChannels;
    private readonly bool _inspectOnOpen;
    private string? _workMessage;
    private bool _channelAssignmentsUnverified;
    private const string ChannelVerificationWarning = "Channel assignments are unavailable. Reopen this program after Tunarr reconnects to enable saving.";
    private bool _previewNeedsRescan;

    private readonly ProgramEditContext? _editContext;
    private readonly ChannelAssignment? _initialChannel;
    public ProgramAdderWindow() : this((ProgramEditContext?)null) { }
    public ProgramAdderWindow(ProgramEditContext? editContext, ChannelAssignment? initialChannel = null, string? initialSelection = null)
    {
        _editContext = editContext;
        _initialChannel = initialChannel;
        InitializeComponent();
        BulkHeader.Visibility = BulkAddButton.Visibility = editContext is null ? Visibility.Visible : Visibility.Collapsed;
        AddShowButton.IsEnabled = BulkAddButton.IsEnabled = false;
        CompactWindowLayout.Attach(this);
        MediaLocationHint.Text = "Choose a show folder or an episode/movie file wherever you keep it. Y2Kable uses the files there; nothing is copied or moved. Keep that location available for playback.";
        ChannelAssignmentsGrid.ItemsSource = _channelRows;
        // Keep useful column widths on smaller windows; scroll rather than clipping labels to two letters.
        foreach (var column in CandidateGrid.Columns.Where(c => c.Width.UnitType == DataGridLengthUnitType.Pixel))
            column.MinWidth = column.Width.Value;
        ScrollViewer.SetHorizontalScrollBarVisibility(CandidateGrid, ScrollBarVisibility.Auto);
        CandidateGrid.FrozenColumnCount = 1;
        MediaKindCombo.SelectedIndex = 0;
        ScheduleCombo.ItemsSource = _schedules;
        ScheduleCombo.SelectedIndex = 0;
        _inspectOnOpen = editContext is not null || initialSelection is not null;
        Loaded += Window_Loaded;
        if (editContext is null && initialSelection is not null)
        {
            FolderTextBox.Text = initialSelection;
        }
        if (editContext is not null)
        {
            AddAnywayPanel.Visibility = Visibility.Collapsed;
            Title = "Edit Program · Y2Kable Admin Tools";
            EditorHeading.Text = "EDIT PROGRAM";
            ImportButton.Content = "SAVE CHANGES";
            EditorSteps.Text = "SELECT · INSPECT · SAVE";
            FolderTextBox.Text = editContext.SelectionPath;
            ShowTitleTextBox.Text = editContext.Title;
            YearTextBox.Text = editContext.Year?.ToString() ?? "";
            MediaKindCombo.SelectedIndex = editContext.MediaKind == "movies" ? 1 : editContext.MediaKind == "other_videos" ? 2 : 0;
            ScheduleCombo.SelectedItem = _schedules.FirstOrDefault(s => s.Id == editContext.ScheduleMode) ?? _schedules[0];
            OnDemandCheckBox.IsChecked = editContext.IncludeOnDemand;
            FetchMetadataCheckBox.IsChecked = false;
        }
    }

    public bool ImportCompleted { get; private set; }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        var archive = _archiveContext is not null || _openArchive is not null;
        _loadingChannels = true; ChannelCombo.IsEnabled = false; ChannelSection.IsEnabled = false;
        ProgramFields.IsEnabled = false;
        UpdateEditorActivity();
        UpdateImportAvailability();
        try
        {
            // Let the window paint before opening the library. File inspection and
            // channel loading run concurrently and can finish in either order.
            if (_archiveContext is null) await Dispatcher.Yield(DispatcherPriority.Background);
            if (!IsLoaded) return;
            if (archive)
            {
                await LoadArchiveWindowAsync();
                return;
            }
            ProgramFields.IsEnabled = true;
            if (_inspectOnOpen) InspectSelection();
            var currentChannels = await Task.Run(async () =>
            {
                var brandingStore = new Y2Kable.Core.ChannelBrandingStore();
                return (await _service.GetChannelsAsync()).Where(c => c.IsLibraryOnly ||
                    brandingStore.Load(c.Id!) is not { Iptv: not null } and not { Weather: not null }).ToArray();
            });
            if (!IsLoaded) return;
            ChannelCombo.ItemsSource = currentChannels;
            RefreshChannelIdentities(currentChannels);
            ChannelCombo.SelectedIndex = 0;
            if (_editContext is { Channels: null, Revision: null })
            {
                var assignments = await Task.Run(() => _service.GetProgramChannelsAsync(_editContext.OriginalPaths));
                if (!IsLoaded) return;
                RestoreChannels(assignments);
            }
            AddInitialChannel();
        }
        catch (Exception ex)
        {
            if (!IsLoaded) return;
            if (archive)
            {
                // A removed or unreadable program must never become an empty local editor.
                OpenFailed = true;
                MessageBox.Show(this, ex.Message, "Could not open program", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
                return;
            }
            StatusText.Text = $"Tunarr channels are unavailable: {ex.Message}";
            _channelAssignmentsUnverified = _editContext is { Revision: null };
            if (_channelAssignmentsUnverified)
            {
                ChannelSummary.Text = ChannelVerificationWarning;
                StatusText.Text = ChannelVerificationWarning;
                StatusText.ToolTip = ex.Message;
            }
            StatusText.Foreground = WarningBrush;
            ChannelCombo.ItemsSource = new[] { new ChannelChoice(null, null, "Library only") };
            ChannelCombo.SelectedIndex = 0;
        }
        finally
        {
            _loadingChannels = false;
            ProgramFields.IsEnabled = true;
            AddShowButton.IsEnabled = BulkAddButton.IsEnabled = !_operationRunning;
            ChannelSection.IsEnabled = ChannelCombo.IsEnabled = !_operationRunning;
            UpdateImportAvailability();
            UpdateEditorActivity();
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        if(_archiveContext is not null){awaitArchiveAddress(false);return;}
        if (PickProgramFolder() is { } folder) BrowseMedia(folder);
    }

    private string? PickProgramFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select one show or movie collection",
            InitialDirectory = Directory.Exists(FolderTextBox.Text) ? FolderTextBox.Text : BrowseDefault,
            Multiselect = false
        };
        return dialog.ShowDialog(DialogHost) == true ? dialog.FolderName : null;
    }

    private void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        if(_archiveContext is not null){awaitArchiveAddress(true);return;}
        var dialog = new OpenFileDialog
        {
            Title = "Select one episode or movie",
            InitialDirectory = Directory.Exists(FolderTextBox.Text)
                ? FolderTextBox.Text
                : File.Exists(FolderTextBox.Text)
                    ? Path.GetDirectoryName(FolderTextBox.Text)
                    : BrowseDefault,
            Filter = "Video files|*.mkv;*.mp4;*.avi;*.mov;*.m4v;*.wmv;*.ts;*.m2ts;*.mpg;*.mpeg;*.webm|All files|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        BrowseMedia(dialog.FileName);
    }

    private void ScanSelection_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmReplacement(FolderTextBox.Text.Trim())) InspectSelection();
        else if (_analysis is not null) FolderTextBox.Text = _analysis.SelectionPath;
    }

    private bool ConfirmReplacement(string path) => _editContext is null || _analysis is null ||
        string.Equals(path, _analysis.SelectionPath, StringComparison.OrdinalIgnoreCase) ||
        MessageBox.Show(this, "Selecting a different file or folder replaces this editing preview and discards its unsaved row edits. Saving will replace this program's included-file selection and settings, not create a second program. Your videos are never overwritten. Cancel leaves the saved program unchanged.",
            "Replace editing selection?", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

    private void BrowseMedia(string path)
    {
        var root=_editContext?.LibraryFolder ?? _analysis?.ContentRoot;
        if(root is not null && (Path.GetFullPath(path).Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase) ||
            ProgramLibraryIndex.SafeCombine(root,Path.GetRelativePath(root,path)) is not null))
        {
            FolderTextBox.Text=root;
            InspectSelection(path);
        }
        else if(ConfirmReplacement(path)){FolderTextBox.Text=path;InspectSelection(path);}
    }

    private void DeleteSelected_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning)return;
        CommitPreview();
        var selected=CandidateGrid.SelectedItems.OfType<ProgramCandidateRow>().ToHashSet();
        if(selected.Count==0)return;
        EndPlacement();
        foreach(var row in selected){
            row.PropertyChanged-=CandidateRow_Changed;
            if(_archiveContext is null)_deletedPaths.Add(row.FullPath);
            else _archiveVideos.RemoveAll(v=>v.Id==row.ItemId);
        }
        _rows=_rows.Where(r=>!selected.Contains(r)).ToList();
        var removedIds=selected.Select(row=>row.ItemId).ToHashSet();
        foreach(var row in _rows.Where(r=>r.Placement is {} p && removedIds.Contains(p.AnchorId)))row.SetPlacement(null);
        CandidateGrid.ItemsSource=_rows;
        if(_analysis is not null)_analysis=_analysis with{Files=_rows.Select(r=>r.ToCandidate()).ToArray()};
        RefreshAiringScopes();UpdateReviewSummary();UpdateImportAvailability();
    }

    private async void InspectSelection(string? picked=null) => await InspectSelectionAsync(picked);

    private async Task InspectSelectionAsync(string? picked=null, CancellationToken cancellation=default, string? firstFolder=null)
    {
        if(_archiveContext is not null){await InspectArchiveAsync();return;}
        if (_operationRunning) return;
        AppendNotice.Visibility = Visibility.Collapsed;
        _previewNeedsRescan = true;
        _existingSetup = null;
        ExistingSetupNotice.Visibility = Visibility.Collapsed;
        try
        {
            var selection = firstFolder ?? FolderTextBox.Text.Trim();
            if (_analysis is not null && !string.Equals(selection, _analysis.SelectionPath, StringComparison.OrdinalIgnoreCase)) SaveImportDraft();
            _operationCancellation=CancellationTokenSource.CreateLinkedTokenSource(cancellation);SetBusy(true);
            SetStatus("Reading files and episode metadata…",NormalBrush);
            var kind=SelectedMediaKind();
            var (fresh, manifest) = await Task.Run(() =>
            {
                if (!Directory.Exists(selection) && !File.Exists(selection))
                    throw new FileNotFoundException("Choose a folder or video file that exists.");
                var analysis = _service.AnalyzeSelection(selection, kind);
                return (analysis, ProgramImportService.ReadManifest(Path.Combine(analysis.ContentRoot, ".y2kable-program.json")));
            }, _operationCancellation.Token);
            if (FolderTextBox.Text.Trim() == selection) FolderTextBox.Text = fresh.SelectionPath;
            var hidden=(manifest?.DeletedRelativePaths??[]).Select(p=>ProgramLibraryIndex.SafeCombine(fresh.ContentRoot,p)).OfType<string>().Concat(_deletedPaths).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool Picked(string file)=>picked!=null && (file.Equals(picked,StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(picked) && ProgramLibraryIndex.SafeCombine(picked,Path.GetRelativePath(picked,file))!=null);
            var extendingSelection = picked is not null && _analysis is not null &&
                string.Equals(_analysis.ContentRoot, fresh.ContentRoot, StringComparison.OrdinalIgnoreCase);
            var visiblePaths = _rows.Select(row => row.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _deletedPaths.RemoveWhere(Picked);
            fresh = fresh with
            {
                Files = fresh.Files.Where(file => Picked(file.FullPath) ||
                    !hidden.Contains(file.FullPath) && (!extendingSelection || visiblePaths.Contains(file.FullPath))).ToArray()
            };
            var scan = _operationCancellation;
            fresh = await _service.ReadEmbeddedTitlesAsync(fresh, scan.Token, new Progress<string>(message =>
            {
                if (_operationCancellation == scan && !scan.IsCancellationRequested) SetStatus(message, NormalBrush);
            }));
            var existing = _editContext is null
                ? await Task.Run(() => _service.InspectExistingSetup(selection), _operationCancellation.Token)
                : null;
            _operationCancellation.Token.ThrowIfCancellationRequested();
            if (firstFolder != null)
            {
                // Do not replace a typed path with an empty or already registered first pick.
                if (FolderIssue(fresh, existing) is { } issue)
                {
                    ShowAppendNotice(issue);
                    SetStatus(issue, WarningBrush);
                    return;
                }
                FolderTextBox.Text = fresh.SelectionPath;
            }
            _existingSetup = existing;
            ExistingSetupNotice.Visibility = _existingSetup is null ? Visibility.Collapsed : Visibility.Visible;
            ExistingSetupText.Text = _existingSetup?.Message ?? "";
            RestoreSetupButton.Visibility = _existingSetup?.Registered == true ? Visibility.Visible : Visibility.Collapsed;
            EditExistingButton.Visibility = _existingSetup?.Registered == true ? Visibility.Visible : Visibility.Collapsed;
            EndPlacement();
            // Rescanning the same selection retains corrections and include/exclude choices.
            var previous = extendingSelection || _analysis?.SelectionPath.Equals(fresh.SelectionPath, StringComparison.OrdinalIgnoreCase) == true
                ? _rows.ToDictionary(row => row.FullPath, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ProgramCandidateRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _rows) row.PropertyChanged -= CandidateRow_Changed;
            if (previous.Count == 0) { _showTags = fresh.ShowTags; _showTagsEdited = false; }
            // Only a new import changing selections gets a new identity. Keep the
            // editor's title/year for a rescan, an extension or a saved Program.
            var replacing = _editContext is null && _analysis is not null && !extendingSelection &&
                !_analysis.SelectionPath.Equals(fresh.SelectionPath, StringComparison.OrdinalIgnoreCase);
            _analysis = fresh;
            if (replacing || string.IsNullOrWhiteSpace(ShowTitleTextBox.Text)) ShowTitleTextBox.Text = fresh.SuggestedTitle;
            if (replacing || string.IsNullOrWhiteSpace(YearTextBox.Text)) YearTextBox.Text = fresh.SuggestedYear?.ToString() ?? "";
            if (previous.Count == 0) LoadSavedChannels(manifest);
            _rows = fresh.Files.Select(file => previous.TryGetValue(file.FullPath, out var saved)
                ? saved.Rebase(file) : new ProgramCandidateRow(file)).ToList();
            if (_editContext is not null && previous.Count == 0 &&
                fresh.SelectionPath.Equals(_editContext.SelectionPath, StringComparison.OrdinalIgnoreCase))
            {
                var known = _editContext.OriginalPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var row in _rows.Where(r => !known.Contains(r.FullPath) && !Picked(r.FullPath))) row.IsIncluded = false;
            }
            foreach (var row in _rows) row.SetInheritedTags(_showTags);
            if (_rows.Any(r => r.Placement is not null)) _libraryAnchors = ProgramLibraryIndex.Load();
            ShowTagsSummary.Text = TagRules.Preview(_showTags, SelectedMediaKind() == "movies");
            foreach (var row in _rows) row.PropertyChanged += CandidateRow_Changed;
            CandidateGrid.ItemsSource = _rows;
            await InspectLanguagesAsync(_operationCancellation.Token);
            RefreshAiringScopes();
            RefreshAiringDefault();
            foreach(var row in _rows)row.UpdateShowTitleFallback(ShowTitleTextBox.Text.Trim());
            _operationCancellation.Token.ThrowIfCancellationRequested();
            _previewNeedsRescan = false;
            UpdateReviewSummary();
        }
        catch(OperationCanceledException) when (_operationCancellation?.IsCancellationRequested == true)
        { SetStatus("Scan stopped by you. Your reviewed rows are kept.",NormalBrush); }
        catch (Exception ex)
        {
            ReportImportError("Inspecting files", ex);
            UpdateImportAvailability();
        }
        finally{SetBusy(false);_operationCancellation?.Dispose();_operationCancellation=null;}
    }

    private void MediaKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_operationRunning || _restoringDraft) return;
        if(_archiveContext is not null){foreach(var row in _rows)row.Kind=SelectedMediaKind()=="movies"?ProgramItemKind.Movie:SelectedMediaKind()=="other_videos"?ProgramItemKind.Special:ProgramItemKind.Episode;UpdateReviewSummary();return;}
        // Analyze the new type, but retain reviewed choices by file path when rebasing.
        if ((IsLoaded || _bulkGroup is not null) && !_restoringDraft && (Directory.Exists(FolderTextBox.Text) || File.Exists(FolderTextBox.Text))) InspectSelection();
        UpdateImportAvailability();
    }

    private void Channel_Changed(object sender, SelectionChangedEventArgs e)
    {
        AddSelectedChannel();
        UpdateImportAvailability();
    }

    private void FormValue_Changed(object sender, EventArgs e)
    {
        if(sender==ShowTitleTextBox && !string.IsNullOrWhiteSpace(ShowTitleTextBox.Text))
            foreach(var row in _rows)row.UpdateShowTitleFallback(ShowTitleTextBox.Text.Trim());
        if (ScheduleCombo?.SelectedItem is ScheduleChoice schedule)
            ScheduleDescriptionText.Text = schedule.Description;
        UpdateImportAvailability();
    }

    private async void AddProgram_Click(object sender, RoutedEventArgs e)
    {
        if (_bulkGroup is { } group) await group.RegisterAsync();
        else await AddProgramAsync(false);
    }
    private async void AddAnyway_Click(object sender, RoutedEventArgs e) => await AddProgramAsync(true);

    private string AddAnywayWarning()
    {
        var specials = _rows.Where(r => r.IsIncluded && r.Kind != ProgramItemKind.Movie).ToArray();
        var numbered = specials.Count(r => r.Season.HasValue || r.Episode.HasValue);
        return (specials.Length == 1 ? "1 file will be registered as a Special." :
                    $"{specials.Length:N0} files will be registered as Specials.") +
            (numbered == 0 ? "" : numbered == 1 ? "\n1 file will lose its episode numbering." :
                $"\n{numbered:N0} files will lose their episode numbering.") +
            "\n\nThis applies even to correctly numbered episodes. Movies stay movies. " +
            "Before/After placements and automatic lookup are skipped. Episode order and marathons may change. " +
            "Missing titles use filenames. Existing descriptions are kept. An invalid year is ignored.\n\n";
    }

    internal Func<string, bool>? ImportConfirmationOverride;

    private const string YearError = "Enter a four-digit year or leave the year blank.";
    private bool TryImportYear(bool basicImport, out int? year)
    {
        year = null;
        var text = YearTextBox.Text.Trim();
        if (text.Length == 0) return true;
        if (!int.TryParse(text, out var parsed) || parsed is < 1880 or > 2200) return basicImport;
        year = parsed;
        return true;
    }

    // Both entry points use the same request, draft and failed-file handling.
    private async Task<ProgramImportResult> RegisterReviewedAsync(int? year, bool basicImport,
        IProgress<string> progress, CancellationToken token)
    {
        await PrepareProgramBumpersAsync(token);
        var request = BuildImportRequest(year) with { BasicImport = basicImport };
        SaveImportDraft();
        var result = _bulkGroup is null
            ? await _service.ImportAsync(request, progress, token)
            : await Task.Run(() => _service.ImportAsync(request, progress, token), token);
        if (result.Success)
        {
            ImportCompleted = true;
            CompleteImportDraft();
            SetStatus(result.Message, GoodBrush);
        }
        else
        {
            var unaccepted = result.UnacceptedRelativePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (unaccepted.Count > 0)
                foreach (var row in _rows)
                    row.SetImportStatus(!row.IsIncluded ? "Excluded" : unaccepted.Contains(row.RelativePath) ? "Not accepted — review file" : "Indexed — ready to retry");
            ImportSessionStore.Log("Registering files", result.Message);
            SaveImportDraft();
            UpdateReviewSummary();
            SetStatus(result.Message.Split('\n')[0], ErrorBrush);
            StatusText.ToolTip = result.Message;
        }
        return result;
    }

    private async Task AddProgramAsync(bool basicImport)
    {
        if(_archiveContext is not null){await SaveArchiveAsync();return;}
        if (_operationRunning) return;
        if (!CandidateGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !CandidateGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        if (_analysis is null || !CanImport(basicImport) || _existingSetup?.Registered == true) return;
        if (ScheduleCombo.SelectedItem is not ScheduleChoice schedule) return;
        if (!basicImport && !ReviewFileTypesBeforeImport()) return;
        var missing = _rows.Where(r => r.IsIncluded && !File.Exists(r.FullPath)).ToArray();
        if (missing.Length > 0)
        {
            SetStatus($"{missing.Length} included file(s) are missing. Reconnect them or uncheck them before importing.", ErrorBrush);
            StatusText.ToolTip = string.Join("\n", missing.Select(r => r.FullPath));
            return;
        }

        if (!TryImportYear(basicImport, out var year))
        {
            SetStatus(YearError, ErrorBrush);
            return;
        }

        var destinations = _channelRows.Select(r => r.ToAssignment()).ToArray();
        var channelAction = destinations.Length == 0 ? "keep this program in the library without channel assignments" :
            "update this program's channel rotation on " + string.Join(", ", destinations.Select(c => $"{c.Number} · {c.Name} ({c.Frequency}% priority)"));
        var included = _rows.Count(row => row.IsIncluded);
        var excluded = _rows.Count - included;
        var copyAction = "use the included files in their current location (no copying or moving)";
        var confirmation = (_editContext is null ? "" : "SAVE CHANGES updates this existing program. Unchecked episodes move to Out of Rotation. Delete Selected removes highlighted entries when you save. Source files stay in place.\n\n") +
            $"Y2Kable will {copyAction}, register {included} file(s), keep {excluded} unchecked file(s) out of rotation, save its own labeled NFO metadata, and {channelAction}." +
            "\n\nOriginal NFO files stay untouched. Corrections and tags are saved only in Y2Kable’s labeled copies." +
            (_rows.Any(r => r.IsIncluded && (r.Kind != ProgramItemKind.Episode || !r.Season.HasValue || !r.Episode.HasValue)) ? "\n\nMovies and unnumbered content use separate typed Tunarr sources. Tunarr scans their containing folders, so it may also index neighboring files; only your included files are added to the channel." : "") +
            (_editContext?.Enabled == false ? "\n\nThis program is hidden. It will stay hidden after saving; new channel additions wait until you show it again." : "") +
            (_originalChannels.Any(c => destinations.All(d => d.ChannelId != c.ChannelId)) ? "\n\nRemoved channel rows will remove this program from those channels." : "") +
            (destinations.Length > 0 ? "\n\nThe affected manual channel rotations will be rebuilt using relative priorities, playback order and placements. Other programs stay on their channels. A percentage is not an airtime guarantee. Previous lineups are backed up." : "") +
            "\n\nMedia will not be deleted, renamed or overwritten.";
        var prompt = basicImport ? AddAnywayWarning() +
            $"Y2Kable will {copyAction}, add {included} checked file(s), keep {excluded} unchecked file(s) out of rotation, and {channelAction}. Affected channel schedules may be rebuilt.\n\n" +
            "Original NFO files stay untouched. Y2Kable saves its own metadata. Videos are never deleted, renamed or overwritten."
            : confirmation;
        prompt += "\n\n" + BreakScanExplanation.Text;
        var confirmed = ImportConfirmationOverride?.Invoke(prompt) ?? (MessageBox.Show(this, prompt,
            basicImport ? "Add Anyway — continue with basic information?" : _editContext is null ? "Add this program?" : "Save program changes?",
            MessageBoxButton.OKCancel, basicImport ? MessageBoxImage.Warning : MessageBoxImage.Information, MessageBoxResult.Cancel) == MessageBoxResult.OK);
        if (!confirmed) return;

        _operationCancellation = new CancellationTokenSource();
        SetBusy(true);
        var registration = _operationCancellation;
        var progress = new Progress<string>(message =>
        {
            if (_operationCancellation == registration && !registration.IsCancellationRequested) SetStatus(message, NormalBrush);
        });
        var closeAfterSuccess = false;
        try
        {
            var result = await RegisterReviewedAsync(year, basicImport, progress, _operationCancellation.Token);
            if (!result.Success)
            {
                MessageBox.Show(this, result.Message, "Program import needs attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MessageBox.Show(this,
                $"{result.Message}\n\nLibrary folder:\n{result.LibraryFolder}",
                _editContext is null ? "Program added" : "Program updated",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            closeAfterSuccess = true;
        }
        catch (OperationCanceledException) when (_operationCancellation?.IsCancellationRequested == true)
        {
            SetStatus(_editContext is null ? "Stopped by you. Resume saved import to continue with your reviewed choices."
                : "Stopped by you. Your reviewed choices are still open; retry Save Changes to continue.", WarningBrush);
        }
        catch (Exception ex)
        {
            ReportImportError("Importing program", ex);
            MessageBox.Show(this, StatusText.Text, "Program import needs attention", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
            _operationCancellation?.Dispose();
            _operationCancellation = null;
        }
        if (closeAfterSuccess) DialogResult = true;
    }

    private async void RestoreSetup_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || _existingSetup is null) return;
        if (MessageBox.Show(this, "Restore the saved program setup and reconnect returned files? Saved settings will be used. Any unsaved edits in this Add preview will not be applied. Existing channel rotations will not be rebuilt.",
            "Restore existing program", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        _operationCancellation = new CancellationTokenSource(); SetBusy(true);
        var closeAfterSuccess = false;
        SetStatus("Restoring saved registration and checking returned files…", NormalBrush);
        try
        {
            var result = await _service.RestoreSavedSetupAsync(_existingSetup.LibraryFolder, _operationCancellation.Token);
            ImportCompleted = true;
            MessageBox.Show(this, result.Message, "Saved setup restored", MessageBoxButton.OK, MessageBoxImage.Information);
            closeAfterSuccess = true;
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && _operationCancellation?.IsCancellationRequested == true)
                SetStatus("Restore stopped by you. Saved program settings were kept.", WarningBrush);
            else ReportImportError("Restoring saved setup", ex);
            MessageBox.Show(this, StatusText.Text, "Restore needs attention", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { SetBusy(false); _operationCancellation?.Dispose(); _operationCancellation = null; }
        if (closeAfterSuccess) DialogResult = true;
    }
    private void EditExisting_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || _existingSetup?.Registered != true) return;
        if (_rows.Any(r => r.HasEdits) && MessageBox.Show(this, "Open the saved program for editing? Unsaved changes in this Add preview will be discarded.",
            "Open existing program", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        try
        {
            var row = ProgramInventory.Load().Single(r => r.Edit.LibraryFolder.Equals(_existingSetup.LibraryFolder, StringComparison.OrdinalIgnoreCase));
            var editor = new ProgramAdderWindow(row.Edit) { Owner = Owner };
            if (editor.ShowDialog() == true) { ImportCompleted = true; DialogResult = true; }
        }
        catch (Exception ex) { SetStatus(ex.Message, ErrorBrush); }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning)
        {
            _operationCancellation?.Cancel();
            SetStatus("Stopping after the current file…", WarningBrush);
            return;
        }
        DialogHost.Close();
    }

    internal ProgramImportRequest BuildImportRequest(int? year) => new(
        (_analysis ?? throw new InvalidOperationException("Scan a selection before importing.")).SelectionPath,
        ShowTitleTextBox.Text.Trim(), year, SelectedMediaKind(),
        _channelRows.FirstOrDefault()?.ToAssignment().Choice ?? new(null, null, "Library only"), (ScheduleChoice)ScheduleCombo.SelectedItem,
        OnDemandCheckBox.IsChecked == true, false,
        _rows.Select(row => row.ToCandidate()).ToArray(), _showTags, _showTagsEdited) {
            DeletedRelativePaths = _deletedPaths.Select(path => Path.GetRelativePath(_analysis!.ContentRoot, path))
                .Where(path => ProgramLibraryIndex.SafeCombine(_analysis!.ContentRoot, path) is not null).ToArray(),
            EditContext = _editContext is null ? null : _editContext with { Channels = _originalChannels },
            Channels = _channelRows.Select(r => r.ToAssignment()).ToArray(), ExpectedProgramRevision = _programRevision };

    private string SelectedMediaKind() =>
        (MediaKindCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "shows";

    // The operation owns its specific caption. When only the channel list
    // is pending, show a neutral caption without erasing the scan result.
    private void UpdateEditorActivity()
    {
        bool active = _operationRunning || _loadingChannels;
        ActivityText.Text = _workMessage ?? "Loading…";
        ImportProgress.IsIndeterminate = active;
        EditorActivity.Visibility = ImportProgress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetBusy(bool busy)
    {
        _operationRunning = busy;
        _workMessage = null;
        UpdateEditorActivity();
        AddShowButton.IsEnabled = BulkAddButton.IsEnabled = !busy && !_loadingChannels;
        SelectFolderButton.IsEnabled = SelectFileButton.IsEnabled = ScanButton.IsEnabled = !busy;
        ImportButton.IsEnabled = !busy && _existingSetup?.Registered != true && CanImport();
        AddAnywayButton.IsEnabled = !busy && _existingSetup?.Registered != true && CanImport(true);
        RestoreSetupButton.IsEnabled = EditExistingButton.IsEnabled = !busy && ExistingSelectionCurrent();
        CancelButton.Content = busy ? "STOP" : "CANCEL";
        FolderTextBox.IsEnabled = !busy;
        MediaKindCombo.IsEnabled = ShowTitleTextBox.IsEnabled = YearTextBox.IsEnabled = !busy;
        FindEpisodeInfoButton.IsEnabled = !busy && SelectedMediaKind()=="shows";
        PreferredSource.IsEnabled = ReplaceSourceButton.IsEnabled = !busy;
        ScheduleCombo.IsEnabled = FetchMetadataCheckBox.IsEnabled = OnDemandCheckBox.IsEnabled = !busy;
        SaveDraftButton.IsEnabled = !busy && _analysis is not null && _editContext is null;
        ResumeDraftButton.IsEnabled = !busy && _editContext is null;
        IncludeAllCheckBox.IsEnabled = !busy && _rows.Count > 0;
        CandidateGrid.IsEnabled = !busy;
        AiringScopeCombo.IsEnabled = AiringDefaultCombo.IsEnabled = !busy;
        ChannelSection.IsEnabled = ChannelCombo.IsEnabled = !busy && !_loadingChannels;
        _bulkGroup?.Refresh(this);
    }

    private void UpdateImportAvailability()
    {
        if (ImportButton is null || (_openArchive is not null && _archiveContext is null)) return;
        if (_bulkGroup is not null) { _bulkGroup.Refresh(this); return; }
        ImportButton.Content = _existingSetup?.Registered == true ? "ALREADY REGISTERED" : _editContext is null && _archiveContext?.Show is null ? "ADD PROGRAM" : "SAVE CHANGES";
        ImportButton.IsEnabled = !_operationRunning && _existingSetup?.Registered != true && CanImport();
        if (AddAnywayButton is not null) AddAnywayButton.IsEnabled = !_operationRunning && _existingSetup?.Registered != true && CanImport(true);
        if (RestoreSetupButton is not null)
            RestoreSetupButton.IsEnabled = EditExistingButton.IsEnabled = !_operationRunning && ExistingSelectionCurrent();
    }

    private bool ExistingSelectionCurrent() => _existingSetup is not null && ExistingSelectionCurrentPath();

    private bool ExistingSelectionCurrentPath() => _analysis is not null &&
        string.Equals(FolderTextBox.Text.Trim().TrimEnd(Path.DirectorySeparatorChar),
            _analysis.SelectionPath.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private bool CanImport(bool basicImport = false) => _archiveContext is not null ? CanSaveArchive() :
        (!basicImport || _editContext is null) &&
        !_loadingChannels && !_channelAssignmentsUnverified && !_previewNeedsRescan && _analysis is not null && (_editContext is not null || _rows.Any(row => row.IsIncluded || row.ToCandidate().IsRecognized)) &&
        string.Equals(FolderTextBox.Text.Trim().TrimEnd(Path.DirectorySeparatorChar),
            _analysis.SelectionPath.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) &&
        _rows.Where(row => row.IsIncluded).All(row => basicImport ? TagRules.Validate(row.EffectiveTags) is null : row.IsReady) &&
        (basicImport || ProgramImportService.ValidatePlacements(_rows.Select(row => row.ToCandidate()).ToArray(), _libraryAnchors) is null) &&
        (basicImport || !string.IsNullOrWhiteSpace(ShowTitleTextBox?.Text)) &&
        ChannelCombo?.SelectedItem is ChannelChoice &&
        ScheduleCombo?.SelectedItem is ScheduleChoice;

    private void CandidateRow_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (_bulkAiringUpdating || _bulkDetailsUpdating || _bulkIncludeUpdating || _bulkKindUpdating) return;
        if (!_airingUpdating) RefreshAiringScopes();
        if (e.PropertyName is null or nameof(ProgramCandidateRow.SeasonText) or nameof(ProgramCandidateRow.EpisodeText)
            or nameof(ProgramCandidateRow.Title) or nameof(ProgramCandidateRow.IsIncluded))
            UpdateReviewSummary();
    }

    private void UpdateReviewSummary()
    {
        RefreshNumberReview();
        MixedFolderHint.Visibility = _analysis?.MultipleShowNames == true && _bulkGroup is null &&
            _editContext is null && _archiveContext is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateIncludeAllState();
        ImportCheckColumn.Visibility = _rows.Any(r => r.ImportStatus.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
        var included = _rows.Where(row => row.IsIncluded).ToList();
        var review = included.Count(row => !row.IsReady);
        var placementError = ProgramImportService.ValidatePlacements(_rows.Select(row => row.ToCandidate()).ToArray(), _libraryAnchors);
        FileCountText.Text = $"{included.Count:N0} INCLUDED";
        SeasonCountText.Text = $"{included.Where(row => row.IsReady && row.IsNumbered).Select(row => row.Season).Distinct().Count():N0} SEASONS";
        var warnings = included.Count(row => row.WarningMessage.Length > 0);
        var typeWarnings = included.Count(row => row.TypeReviewReason.Length > 0);
        TypeReviewBar.Visibility = typeWarnings > 0 ? Visibility.Visible : Visibility.Collapsed;
        TypeReviewText.Text = $"{typeWarnings} file(s) may be specials or movies. Episode numbers alone do not confirm their type.";
        ReviewCountText.Text = review > 0 ? $"{review:N0} CHECK DETAILS" : typeWarnings > 0 ? $"{typeWarnings:N0} REVIEW TYPE" : $"{warnings:N0} UNNUMBERED";
        ReviewCountText.Foreground = review == 0 && warnings == 0 && typeWarnings == 0 ? GoodBrush : WarningBrush;
        InspectionSummaryText.Text = _archiveContext is not null ? $"{included.Count:N0} included · {_rows.Count - included.Count:N0} excluded · Internet Archive" : $"{included.Count(row => row.IsReady):N0} ready · {_rows.Count - included.Count:N0} excluded · {included.Count(row => row.HasNfo):N0} have NFOs";
        if (_channelAssignmentsUnverified) SetStatus(ChannelVerificationWarning, WarningBrush);
        else SetStatus(placementError ?? (review > 0 ? $"Check the title or entered numbers on {review} included row(s)."
            : _rows.Count == 0 ? "The episode table is empty."
            : included.Count == 0 ? "All entries are out of TV rotation."
            : typeWarnings > 0 ? $"Review {typeWarnings} possible specials or movies before importing. Click Review file types above the table."
            : warnings > 0 ? $"Ready. {warnings} unnumbered file(s) will stay with this series. Include only controls which files are used."
            : _editContext is null && _archiveContext?.Show is null ? "Ready. Your edits and exclusions will be used when you add the program."
            : "Ready. Save Changes updates this program; Cancel leaves it unchanged."),
            placementError != null || review > 0 || typeWarnings > 0 || included.Count == 0 ? WarningBrush : GoodBrush);
        UpdateImportAvailability();
    }

    private void SetStatus(string message, Brush brush)
    {
        _bulkGroup?.ReportScan(this, message);
        if (_operationRunning)
        {
            _workMessage = string.IsNullOrWhiteSpace(message) ? null : message;
            ActivityText.Text = _workMessage ?? "Loading…";
        }
        StatusText.Text = message;
        StatusText.Foreground = brush;
        StatusText.ToolTip = null;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_bulkSession is not null)
        {
            if (!_bulkSession.TryClose()) { e.Cancel = true; return; }
            _service.Dispose();
            return;
        }
        if (_operationRunning)
        {
            e.Cancel = true;
            _operationCancellation?.Cancel();
            return;
        }
        if (!ImportCompleted && _archiveContext is null)
        {
            try { SaveImportDraft(); }
            catch (Exception ex)
            {
                e.Cancel = true;
                ReportImportError("Saving unfinished import", ex);
                return;
            }
        }
        _service.Dispose();
    }
}
