using System.IO;
using System.Windows;
using System.Windows.Controls;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private ArchiveProgramContext? _archiveContext;
    private readonly Func<ArchiveProgramContext>? _openArchive;
    internal bool OpenFailed { get; private set; }
    private readonly List<ArchiveVideo> _archiveVideos=[];
    internal Func<string,CancellationToken,Task<ArchiveVideo[]>> ArchiveLoader=ArchiveCatalog.Load;
    internal Func<string,CancellationToken,Task<double>> ArchiveProbe=ArchiveScheduling.ProbeDuration;
    internal Func<Task<IReadOnlyList<ChannelChoice>>>? ArchiveChannelChoices;
    internal Func<ProgramImportRequest,IReadOnlyList<ArchiveVideo>,CancellationToken,Task>? ArchiveCommit;
    private readonly ArchiveVideo[]? librarySelection;
    public ProgramAdderWindow(ArchiveProgramContext context,ArchiveVideo[]? selected=null):this((ProgramEditContext?)null,context.Channel)
    {
        librarySelection=selected;
        ConfigureArchiveForm(context.Show);
        ApplyArchiveContext(context);
    }
    // Defer loading channel snapshots until the editor opens.
    internal ProgramAdderWindow(ChannelAssignment channel,ChannelBrandingStore store,string? show=null)
        :this((ProgramEditContext?)null,channel)
    {
        _openArchive=()=>new ArchiveProgramContext(channel,store,show);
        ConfigureArchiveForm(show);
    }
    private void ConfigureArchiveForm(string? show)
    {
        BulkHeader.Visibility=BulkAddButton.Visibility=Visibility.Collapsed;
        SelectFolderButton.Content="ARCHIVE ITEM";SelectFileButton.Content="VIDEO LINK";
        FolderTextBox.ToolTip="Paste an archive.org item link or an individual video link, then Scan.";
        MediaLocationHint.Text="Paste an Internet Archive item or video link. Review its videos below; your changes are saved in Y2Kable.";
        MetadataHint.Text="Edit titles, numbering, descriptions and tags before saving. Videos stream from Internet Archive; your edits stay in Y2Kable.";
        RegistrationHint.Text="Archive metadata fills the preview. Your edits take precedence.";
        AddAnywayPanel.Visibility=Visibility.Collapsed;
        SaveDraftButton.Visibility=ResumeDraftButton.Visibility=Visibility.Collapsed;
        // Local track inspection and file sizes do not apply to remote links.
        foreach(var column in CandidateGrid.Columns.Where(c=>c.Header?.ToString() is "SIZE" or "AUDIO / SUBTITLES"))column.Visibility=Visibility.Collapsed;
        if(LanguageSummaryText.Parent is FrameworkElement languagePanel)languagePanel.Visibility=Visibility.Collapsed;
        if(show is not null)
        {
            Title="Edit Program · Y2Kable Admin Tools";
            EditorHeading.Text="EDIT PROGRAM";
            EditorSteps.Text="SELECT · INSPECT · SAVE";
            ImportButton.Content="SAVE CHANGES";
            ShowTitleTextBox.Text=show;
            ChannelSummary.Text="";
            InspectionSummaryText.Text="";
        }
        else
        {
            StatusText.Text="Paste an Archive link to begin.";
            InspectionSummaryText.Text="Choose an Archive item or video to begin.";
        }
    }
    private void ApplyArchiveContext(ArchiveProgramContext context)
    {
        _archiveContext=context;
        var first=(librarySelection??context.Videos).FirstOrDefault();
        OnDemandCheckBox.IsChecked=first?.IncludeOnDemand??true;
        if(context.Show!=null && context.Videos.Any(v=>!v.IsLibrary)){
            ReplaceSourceButton.Visibility=Visibility.Visible;
            if(!context.IsRetained){
                PreferredSource.Visibility=Visibility.Visible;
                PreferredSource.IsChecked=context.WasPreferred;
            }
        }
        if(first?.IsLibrary==true){
            SelectFolderButton.Visibility=SelectFileButton.Visibility=Visibility.Collapsed;FolderTextBox.IsReadOnly=true;
            MediaLocationHint.Text="Registered Media Library files. Choose the episodes or movies to include below.";
            MetadataHint.Text="Review titles, seasons, descriptions and scheduling for this channel.";RegistrationHint.Text="Your media files stay in their original locations.";
        }
    }
    private async Task LoadArchiveWindowAsync()
    {
        if(_openArchive is not null)
        {
            var context=await Task.Run(_openArchive);
            if(!IsLoaded)return;
            ApplyArchiveContext(context);
        }
        var archive = _archiveContext!;
        var choices = new List<ChannelChoice>{new(null,null,"Select a channel…")};
        if (ArchiveChannelChoices is not null) choices.AddRange(await ArchiveChannelChoices());
        else
        {
            using var channelService = new ChannelManagerService();
            foreach (var (id, snapshot) in archive.Snapshots)
            {
                if (snapshot.Archive is null) continue;
                var channel = await channelService.GetAsync(id);
                if (!IsLoaded) return;
                if (channel is not null) choices.Add(new(id,channel["number"]?.GetValue<int>(),channel["name"]?.ToString()??"Channel"));
            }
        }
        if (!IsLoaded) return;
        ChannelCombo.ItemsSource=choices;ChannelCombo.SelectedIndex=0;RefreshChannelIdentities(choices);
        var existing=librarySelection??archive.Videos;
        if (existing.Length == 0) { AddInitialChannel(); return; }
        var first=existing[0];ShowTitleTextBox.Text=first.Show;YearTextBox.Text=first.Year?.ToString()??"";
        MediaKindCombo.SelectedIndex=first.Category=="Movie"?1:first.Kind=="Special"?2:0;
        ScheduleCombo.SelectedItem=_schedules.First(s=>s.Id==first.Mode);
        if (!archive.IsRetained) RestoreChannels([ArchiveProgramService.Assignment(archive.Channel.ChannelId,first) with{Number=archive.Channel.Number,Name=archive.Channel.Name}]);
        else ChannelSummary.Text="Library only — no channels selected.";
        FolderTextBox.Text=first.IsLibrary?Path.GetDirectoryName(first.LibraryFile):"https://archive.org/details/"+Uri.EscapeDataString(first.Item);
        LoadArchiveRows(existing);FetchMetadataCheckBox.IsChecked=false;
        if(librarySelection==null && archive.Show!=null)archive.CaptureEditor(BuildImportRequest(first.Year));
    }
    private void awaitArchiveAddress(bool single)
    {
        var dialog=new ArchiveAddressWindow(single,FolderTextBox.Text){Owner=this};
        if(dialog.ShowDialog()!=true)return;
        FolderTextBox.Text=dialog.Address.Trim();InspectSelection();
    }
    internal void LoadArchiveRows(IEnumerable<ArchiveVideo> incoming)
    {
        var previous=_rows.ToDictionary(r=>r.ItemId);
        var knownIds = _archiveVideos.Select(v => v.Id).ToHashSet();
        foreach(var v in incoming)if(knownIds.Add(v.Id))_archiveVideos.Add(v);
        if(_rows.Count==0){_showTags=_archiveVideos.FirstOrDefault()?.ProgramTags??[];ShowTagsSummary.Text=TagRules.Preview(_showTags,SelectedMediaKind()=="movies");}
        foreach(var row in _rows)row.PropertyChanged-=CandidateRow_Changed;
        _rows=_archiveVideos.Select(v=>previous.TryGetValue(v.Id,out var saved)?saved:new ProgramCandidateRow(ArchiveProgramService.Candidate(v))).ToList();
        foreach(var row in _rows){row.SetInheritedTags(_showTags);row.PropertyChanged+=CandidateRow_Changed;}
        _analysis=new(FolderTextBox.Text.Trim(),"",false,ShowTitleTextBox.Text,null,_rows.Select(r=>r.ToCandidate()).ToArray()){ShowTags=_showTags};
        _libraryAnchors=_archiveContext!.Anchors();CandidateGrid.ItemsSource=_rows;
        _previewNeedsRescan=false;RefreshAiringScopes();RefreshAiringDefault();UpdateReviewSummary();
        InspectionSummaryText.Text=$"{_rows.Count(r=>r.IsIncluded)} included · {_rows.Count(r=>!r.IsIncluded)} excluded · {ArchiveProgramService.Sources(_archiveVideos)}";
    }
    internal async Task InspectArchiveAsync()
    {
        if(_operationRunning||_archiveVideos.FirstOrDefault()?.IsLibrary==true)return;_operationCancellation=new();SetBusy(true);
        try
        {
            SetStatus("Reading Archive metadata…",NormalBrush);
            var videos=await ArchiveLoader(FolderTextBox.Text.Trim(),_operationCancellation.Token);
            if(_archiveVideos.Select(v=>v.Id).Union(videos.Select(v=>v.Id)).Count()>5000)throw new IOException("Use no more than 5,000 videos in one channel.");
            if(string.IsNullOrWhiteSpace(ShowTitleTextBox.Text))ShowTitleTextBox.Text=videos[0].Show;
            LoadArchiveRows(videos);
        }
        catch(OperationCanceledException){SetStatus("Reading stopped. Your reviewed videos are kept.",NormalBrush);}
        catch(Exception ex){SetStatus("Could not read this Archive link. "+ex.Message,ErrorBrush);}
        finally{SetBusy(false);_operationCancellation.Dispose();_operationCancellation=null;}
    }
    private async void ReplaceSource_Click(object sender,RoutedEventArgs e){
        if(_operationRunning)return;
        CommitPreview();
        var index=CandidateGrid.SelectedItems.Count==1 && CandidateGrid.SelectedItem is ProgramCandidateRow row
            ? _archiveVideos.FindIndex(v=>!v.IsLibrary && v.Id==row.ItemId) : -1;
        if(index<0){SetStatus("Select one Internet Archive recording.",ErrorBrush);return;}
        var old=_archiveVideos[index];
        var dialog=new ArchiveAddressWindow(true,old.Url){Owner=this};
        if(dialog.ShowDialog()!=true)return;
        _operationCancellation=new();SetBusy(true);
        try{
            var source=ArchiveMedia.From(dialog.Address.Trim());
            if(source.Url==old.Url)return;
            if(_archiveVideos.Any(v=>v.Url==source.Url))throw new IOException("This recording is already in the Program.");
            SetStatus("Checking the new video…",NormalBrush);
            var duration=await ArchiveScheduling.ProbeVideo(source.Url,_operationCancellation.Token);
            _operationCancellation.Token.ThrowIfCancellationRequested();
            _archiveVideos[index]=old.ReplaceSource(source,duration);
            FolderTextBox.Text=source.Url;
            SetStatus("Link checked. Save the Program to apply the change.",NormalBrush);
        }catch(OperationCanceledException){SetStatus("Original link kept.",NormalBrush);}
        catch(Exception ex){SetStatus(ex.Message,ErrorBrush);}
        finally{SetBusy(false);_operationCancellation.Dispose();_operationCancellation=null;}
    }
    private bool CanSaveArchive()=>!_loadingChannels&&_analysis is not null&&!string.IsNullOrWhiteSpace(ShowTitleTextBox.Text)&&(_archiveContext?.Show is not null||_channelRows.Count>0)&&
        (_archiveContext?.Show is not null||_rows.Count>0)&&_rows.Where(r=>r.IsIncluded).All(r=>r.IsReady)&&
        ProgramImportService.ValidatePlacements(_rows.Select(r=>r.ToCandidate()).ToArray(),_libraryAnchors) is null&&ScheduleCombo.SelectedItem is ScheduleChoice;
    internal async Task SaveArchiveAsync()
    {
        if(_operationRunning||!CanSaveArchive())return;CommitPreview();
        if(!CanSaveArchive())return;
        int? year=null;if(!string.IsNullOrWhiteSpace(YearTextBox.Text)){if(!int.TryParse(YearTextBox.Text,out var y)||y<1880||y>2200){SetStatus("Enter a four-digit year or leave it blank.",ErrorBrush);return;}year=y;}
        var prompt="Save this program's selected videos, titles, descriptions, tags and scheduling settings? Affected channel schedules will be updated. Archive files are not changed.";
        prompt += "\n\n" + BreakScanExplanation.Text;
        if(!(ImportConfirmationOverride?.Invoke(prompt)??(MessageBox.Show(this,prompt,"Save program",MessageBoxButton.OKCancel,MessageBoxImage.Information)==MessageBoxResult.OK)))return;
        var context=_archiveContext!;
        if(PreferredSource.Visibility==Visibility.Visible){
            var want=PreferredSource.IsChecked==true;
            var title=ShowTitleTextBox.Text.Trim();
            if(want && (_rows.Count==0||!_channelRows.Any(r=>r.ChannelId==context.Channel.ChannelId)||OnDemandCheckBox.IsChecked!=true)){
                if(!context.WasPreferred){SetStatus("Select the original channel and include this Program in On Demand first.",ErrorBrush);return;}
                want=false;
            }
            if(want && context.Conflict(title) is {} old){
                var label=(ChannelCombo.ItemsSource as IEnumerable<ChannelChoice>)?.FirstOrDefault(c=>c.Id==old.Channel)?.Name??old.Label;
                if(MessageBox.Show(this,$"{old.Name} on {label} is currently the preferred On Demand source.\n\nWould you like to replace it with {title} on {context.Channel.Name}?","Replace Preferred On Demand Source?",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK){
                    PreferredSource.IsChecked=context.WasPreferred;return;
                }
            }
            context.Prefer=want;
        }
        _operationCancellation=new();SetBusy(true);var success=false;
        try
        {
            await PrepareProgramBumpersAsync(_operationCancellation.Token);
            var request=BuildImportRequest(year);
            foreach(var row in _rows)
            {
                var index=_archiveVideos.FindIndex(v=>v.Id==row.ItemId);
                if(_archiveVideos[index].DurationMs<=0){SetStatus("Checking duration: "+row.Title,NormalBrush);_archiveVideos[index]=_archiveVideos[index] with{DurationMs=await ArchiveProbe(_archiveVideos[index].Url,_operationCancellation.Token)};}
            }
            SetStatus("Saving program and updating its channel schedule…",NormalBrush);
            await Task.Run(()=>ArchiveCommit is not null?ArchiveCommit(request,_archiveVideos,_operationCancellation.Token):ArchiveProgramService.SaveAsync(_archiveContext!,request,_archiveVideos,token:_operationCancellation.Token));
            ImportCompleted=true;success=true;
        }
        catch(OperationCanceledException){SetStatus("Stopped. Your reviewed videos are kept.",NormalBrush);}
        catch(Exception ex){SetStatus(ex.Message,ErrorBrush);}
        finally{SetBusy(false);_operationCancellation.Dispose();_operationCancellation=null;}
        if(success)DialogResult=true;
    }
}
internal sealed class ArchiveAddressWindow : MetadataEditorWindow
{
    private readonly TextBox input=Input();
    public string Address => input.Text.Trim();
    public ArchiveAddressWindow(bool single, string address)
        : base(single ? "Video link" : "Archive item", "Paste the Internet Archive address.", 680, 280, false)
    {
        SetViewportMinimum(460, 260);
        Body.Margin = new Thickness(20, 14, 20, 4);
        Footer.Margin = new Thickness(16, 8, 16, 12);
        input.Text = address;
        input.VerticalAlignment = VerticalAlignment.Top;
        Body.Children.Add(input);
        var use = Button("Use Link", () => DialogResult = true);
        use.SetResourceReference(StyleProperty, "AdminBlueButton");
        use.IsDefault = true;
        use.IsEnabled = Address.Length > 0;
        input.TextChanged += (_, _) => use.IsEnabled = Address.Length > 0;
        Footer.Children.Add(use);
        Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
    }
}
