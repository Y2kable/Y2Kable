using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly List<Button> _onDemandCategoryButtons = [];
    private IReadOnlyList<OnDemandCatalogItem> _onDemandCatalog = [];
    private IReadOnlyList<OnDemandCatalogItem> _onDemandVisibleItems = [];
    private string? _browseChannel;
    private int _channelMenuIndex;
    private IReadOnlyList<OnDemandCatalogItem> _browseCache=[];
    private IReadOnlyList<OnDemandCatalogItem>? _browseSource;
    private IReadOnlyList<OnDemandCatalogItem> ChannelListings()
    {
        if(_browseChannel is null){
            if(ReferenceEquals(_browseSource,_onDemandCatalog))return _browseCache;
            var available=FlattenOnDemand(_onDemandCatalog).SelectMany(x=>x.ChannelIds).ToHashSet();
            _browseCache=Channels.Where(c=>available.Contains(c.Id)).Select(c=>new OnDemandCatalogItem(
                c.Name,"CHANNEL","","Browse shows and movies on "+c.Name,c.Id)).ToArray();
            _browseSource=_onDemandCatalog;return _browseCache;
        }
        var items=new List<OnDemandCatalogItem>();
        foreach(var item in _onDemandCatalog){
            if(!item.IsSeries){if(item.ChannelIds.Contains(_browseChannel))items.Add(item);continue;}
            var episodes=item.Children!.Where(v=>v.ChannelIds.Contains(_browseChannel)).ToArray();
            if(episodes.Length>0)items.Add(item with{Children=episodes,Path=episodes[0].Path,DurationText=episodes.Length+" EPISODE"+(episodes.Length==1?"":"S")});
        }
        return items;
    }
    private int _onDemandEntryChannelIndex;
    private int _onDemandSelectionIndex;
    private OnDemandView _onDemandView = OnDemandView.Categories;
    private OnDemandCategory _onDemandCategory = OnDemandCategory.All;
    private int _onDemandParentSelectionIndex;
    private readonly OnDemandProgressStore _onDemandProgress = new();
    private OnDemandCatalogItem? _currentOnDemandItem;
    private bool _onDemandPlaying;
    private bool _backKeyDown;
    private bool _backKeyHoldTriggered;

    private bool IsOnDemandVisible => OnDemandOverlay.Visibility == Visibility.Visible;

    private void OnDemandLaunch_Click(object sender, MouseButtonEventArgs e)
    {
        if (_mouseRemoteEnabled) return;
        ShowOnDemand();
        e.Handled = true;
    }

    private int _onDemandOpenGeneration;
    private int? _onDemandReturnGeneration;
    private void ShowOnDemand() => OpenOnDemand(false);
    private void ReturnToOnDemandPlayback() => OpenOnDemand(true);
    private void OpenOnDemand(bool returnToPlayback)
    {
        if(!returnToPlayback && _savedStreamWaiting){CancelSavedStream();PlayChannel(_channelIndex,showBanner:false);}
        if (_residentHidden || _channelDirectoryClosed || _fakePowerOff || _bedtimeBlocked) return;
        var request = ++_onDemandOpenGeneration;
        var entry = GuideOverlay.Visibility == Visibility.Visible ? _guideEntryChannelIndex : _channelIndex;
        _onDemandEntryChannelIndex = entry;
        _onDemandView = OnDemandView.Categories;
        _onDemandSelectionIndex = 0;
        BuildOnDemandCategories();
        HideOnDemandTransport();
        _onDemandReturnGeneration=returnToPlayback?request:null;
        if(returnToPlayback)_onDemandReturnGeneration=RestoreOnDemandPlaybackSelection()?null:request;
        PlayerView.Visibility = Visibility.Hidden;
        try
        {
            OnDemandOverlay.Visibility = Visibility.Visible;
            if (GuideOverlay.Visibility == Visibility.Visible) HideGuide();
            _channelBannerTimer.Stop();
            ChannelBanner.Visibility = VolumeOverlay.Visibility = GuideVolumeOverlay.Visibility = OnDemandVolumeOverlay.Visibility = Visibility.Collapsed;
            OnDemandClockText.Text = DateTime.Now.ToString("h:mm tt");
            RootLayout.UpdateLayout();
            PositionPlayerInOnDemandPreview();
        }
        finally { if (!_fakePowerOff && !_residentHidden) PlayerView.Visibility = Visibility.Visible; }
        ResetOnDemandInactivityTimer();
        _ = LoadOnDemandLibraryAsync(request);
        _ = RefreshSavedStreamsAsync(request);
        StartStreamsPolling();
    }

    private void ExitOnDemand()
    {
        ++_onDemandOpenGeneration;
        _onDemandReturnGeneration=null;
        _onDemandInactivityTimer.Stop();
        _backKeyHoldTimer.Stop();
        _backKeyDown = false;
        _backKeyHoldTriggered = false;
        if (!IsOnDemandVisible) return;

        EndOnDemandSearchEditing();
        OnDemandOverlay.Visibility = Visibility.Collapsed;
        OnDemandVolumeOverlay.Visibility = Visibility.Collapsed;
        PlayerView.Width = double.NaN;
        PlayerView.Height = double.NaN;
        PlayerView.HorizontalAlignment = HorizontalAlignment.Stretch;
        PlayerView.VerticalAlignment = VerticalAlignment.Stretch;
        UpdateVideoOverscan();
        if (_channelIndex != _onDemandEntryChannelIndex || (_playbackReady && !_onDemandPlaying && _player.Media is null))
            PlayChannel(_onDemandEntryChannelIndex, showBanner: false);
    }

    private void PositionPlayerInOnDemandPreview()
    {
        if (!IsOnDemandVisible) return;
        ApplyFullscreenUiScale();
        PositionPlayerInPreview(OnDemandPreviewHost);
    }

    private void BuildOnDemandCategories()
    {
        ResetOnDemandSearch();
        _onDemandView = OnDemandView.Categories;
        ResetRandomActions();
        OnDemandCategoryPanel.Visibility = Visibility.Visible;
        OnDemandListView.Visibility = Visibility.Collapsed;
        OnDemandSectionTitle.Text = "ON DEMAND";
        UpdateOnDemandFooterInstructions();
        OnDemandCategoryPanel.Children.Clear();
        _browseChannel=null; _browseSource=null;
        _onDemandCategoryButtons.Clear();

        var categories = new[]
        {
            (OnDemandCategory.All, "ALL"),
            (OnDemandCategory.TvSeries, "TV SERIES"),
            (OnDemandCategory.Movies, "MOVIES"),
            (OnDemandCategory.Favorites, "FAVORITES"),
            (OnDemandCategory.ResumeSeries, "RESUME SERIES"),
            (OnDemandCategory.Streams, "EXTERNAL VIDEO"),
            (OnDemandCategory.Channels, "CHANNELS")
        };

        foreach (var (category, label) in categories)
        {
            var button = new Button
            {
                Content = label,
                Tag = category,
                Style = (Style)FindResource("OnDemandMenuButton")
            };
            button.Click += (_, _) =>
            {
                _onDemandSelectionIndex = Array.FindIndex(categories, value => value.Item1 == category);
                UpdateOnDemandCategorySelection();
                ActivateOnDemandSelection();
            };
            button.MouseEnter += (_, _) =>
            {
                if (_mouseRemoteEnabled) return;
                _onDemandSelectionIndex = Array.FindIndex(categories, value => value.Item1 == category);
                UpdateOnDemandCategorySelection();
                ResetOnDemandInactivityTimer();
            };
            _onDemandCategoryButtons.Add(button);
            OnDemandCategoryPanel.Children.Add(button);
        }

        UpdateOnDemandCategorySelection();
    }

    private void UpdateOnDemandCategorySelection()
    {
        if (_onDemandCategoryButtons.Count == 0) return;
        _onDemandSelectionIndex = Wrap(_onDemandSelectionIndex, _onDemandCategoryButtons.Count);
        for (var index = 0; index < _onDemandCategoryButtons.Count; index++)
        {
            var selected = index == _onDemandSelectionIndex;
            _onDemandCategoryButtons[index].Background = (Brush)FindResource(
                selected ? "GuideSelectionBrush" : "RemoteSilverFaceBrush");
            _onDemandCategoryButtons[index].Foreground = (Brush)FindResource("GunmetalBrush");
        }

        var selectedCategory = (OnDemandCategory)_onDemandCategoryButtons[_onDemandSelectionIndex].Tag;
        var count = FilterOnDemandItems(selectedCategory).Count;
        OnDemandContextTitle.Foreground = (Brush)FindResource("GuideTelevisionBrush");
        OnDemandContextTitle.Text = selectedCategory switch
        {
            OnDemandCategory.All => "All On Demand",
            OnDemandCategory.TvSeries => "TV Series",
            OnDemandCategory.Movies => "Movies",
            OnDemandCategory.ResumeSeries => "Resume Series",
            OnDemandCategory.Streams => "External Video",
            OnDemandCategory.Channels => "Channels",
            _ => "Favorites"
        };
        OnDemandContextType.Text = $"{count} TITLE{(count == 1 ? string.Empty : "S")}";
        OnDemandContextDuration.Text = string.Empty;
        OnDemandContextDescription.Text = selectedCategory == OnDemandCategory.Favorites
            ? "Titles saved as favorites will appear here."
            : "Browse the available Y2Kable library.";
        RefreshViewerTheme();
    }

    private void OpenOnDemandCategory(OnDemandCategory category)
    {
        _onDemandReturnGeneration=null;
        _onDemandCategory = category;
        _onDemandView = OnDemandView.Items;
        ResetRandomActions();
        _onDemandSearchSource = FilterOnDemandItems(category);
        _onDemandVisibleItems = OnDemandSearch.Filter(_onDemandSearchSource, OnDemandSearchBox.Text);
        _onDemandSelectionIndex = 0;
        OnDemandCategoryPanel.Visibility = Visibility.Collapsed;
        OnDemandListView.Visibility = Visibility.Visible;
        OnDemandSectionTitle.Text = "ON DEMAND";
        UpdateOnDemandFooterInstructions();
        BuildOnDemandList();
        UpdateOnDemandItemContext();
        ResetOnDemandInactivityTimer();
    }

    private IReadOnlyList<OnDemandCatalogItem> FilterOnDemandItems(OnDemandCategory category) => category switch
    {
        OnDemandCategory.Streams => _savedStreamItems,
        OnDemandCategory.Channels => ChannelListings(),
        OnDemandCategory.TvSeries => _onDemandCatalog.Where(item => item.Kind == "TV SERIES").ToList(),
        OnDemandCategory.Movies => _onDemandCatalog.Where(item => item.Kind == "MOVIE").ToList(),
        OnDemandCategory.Favorites => FavoriteOnDemandItems(),
        OnDemandCategory.ResumeSeries => RecentOnDemandSeries(),
        _ => _onDemandCatalog
    };

    private Point? _onDemandLastPointerPosition;

    private void BuildOnDemandList()
    {
        // Rehit-testing after keyboard scrolling must not steal selection.
        _onDemandLastPointerPosition = Mouse.GetPosition(OnDemandOverlay);
        OnDemandListPanel.Children.Clear();
        if (_onDemandVisibleItems.Count == 0)
        {
            var searching = !string.IsNullOrWhiteSpace(OnDemandSearchBox.Text);
            var favorites = _onDemandCategory == OnDemandCategory.Favorites;
            OnDemandListPanel.Children.Add(CreateOnDemandRow(searching ? "NO MATCHES" : favorites ? "NO FAVORITES YET" : "NO TITLES AVAILABLE", string.Empty, false, 0));
            OnDemandContextTitle.Text = searching ? "No matches" : CategoryLabel(_onDemandCategory);
            OnDemandContextTitle.Foreground = (Brush)FindResource("GuideTelevisionBrush");
            OnDemandContextType.Text = searching ? "TRY ANOTHER SEARCH" : "NO TITLES";
            OnDemandContextDuration.Text = string.Empty;
            OnDemandContextDescription.Text = searching ? "Change or clear the search to see more titles." : favorites ? "Favorites you save later will appear in this list." : "No available titles in this category.";
            return;
        }

        _onDemandSelectionIndex = Wrap(_onDemandSelectionIndex, _onDemandVisibleItems.Count);
        const int maximumRows = 6;
        var first = Math.Clamp(_onDemandSelectionIndex - maximumRows / 2, 0,
            Math.Max(0, _onDemandVisibleItems.Count - maximumRows));
        var last = Math.Min(_onDemandVisibleItems.Count, first + maximumRows);
        bool showSection=_onDemandView==OnDemandView.Episodes && _onDemandVisibleItems[last-1].OutOfRotation;
        if(showSection){
            first=Math.Clamp(_onDemandSelectionIndex-2,0,Math.Max(0,_onDemandVisibleItems.Count-(maximumRows-1)));
            last=Math.Min(_onDemandVisibleItems.Count,first+maximumRows-1);
        }
        for (var index = first; index < last; index++)
        {
            var item = _onDemandVisibleItems[index];
            if(showSection && item.OutOfRotation && (index==first || !_onDemandVisibleItems[index-1].OutOfRotation))
                OnDemandListPanel.Children.Add(new TextBlock{Text="Out of Rotation",FontWeight=FontWeights.SemiBold,Padding=new Thickness(20,3,0,3),Foreground=OnDemandSectionTitle.Foreground,Background=OnDemandSectionTitle.Background});
            OnDemandListPanel.Children.Add(CreateOnDemandRow(_onDemandCategory == OnDemandCategory.ResumeSeries ? item.SeriesTitle + " · " + item.Title : item.Title, item.Kind,
                index == _onDemandSelectionIndex, index));
        }
    }

    private Border CreateOnDemandRow(string title, string rightText, bool selected, int itemIndex)
    {
        var foreground = selected ? Brushes.Black : Brushes.White;
        var row = new Border
        {
            Height = 48,
            Background = selected
                ? (Brush)FindResource("GuideSelectionBrush")
                : (Brush)FindResource("GuideTelevisionBrush"),
            BorderBrush = new SolidColorBrush(Color.FromRgb(95, 103, 109)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(28, 0, 28, 0),
            Child = new Grid
            {
                Children =
                {
                    new OverflowTextBlock
                    {
                        Text = title,
                        Foreground = foreground,
                        FontSize = 19,
                        FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 0, 150, 0)
                    },
                    new OverflowTextBlock
                    {
                        Text = rightText,
                        Foreground = foreground,
                        FontSize = 15,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        if(itemIndex>=0&&itemIndex<_onDemandVisibleItems.Count&&_onDemandVisibleItems[itemIndex].SourceLabel is {Length:>0} label && row.Child is Grid grid && grid.Children[0] is TextBlock titleText)
            {
                AppendSourceLabel(titleText,label);
                if (_onDemandVisibleItems[itemIndex].ImportOrigin is {} origin) AppendSourceLabel(titleText,origin.Name);
            }
        row.Tag = itemIndex;
        row.MouseMove += (_, e) => SelectOnDemandPointerRow(itemIndex, e.GetPosition(OnDemandOverlay));
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (_mouseRemoteEnabled || _onDemandVisibleItems.Count == 0) return;
            _onDemandSelectionIndex = itemIndex;
            UpdateOnDemandRowSelection();
            UpdateOnDemandItemContext();
            ResetOnDemandInactivityTimer();
            ActivateOnDemandSelection();
            e.Handled = true;
        };
        return row;
    }

    private void SelectOnDemandPointerRow(int itemIndex, Point position)
    {
        if (_mouseRemoteEnabled || itemIndex < 0 || itemIndex >= _onDemandVisibleItems.Count ||
            _onDemandLastPointerPosition == position) return;
        _onDemandLastPointerPosition = position;
        if(_randomActionsFocused){_randomActionsFocused=false;UpdateRandomActions();}
        if (_onDemandSelectionIndex == itemIndex) return;
        _onDemandSelectionIndex = itemIndex;
        UpdateOnDemandRowSelection();
        UpdateOnDemandItemContext();
        ResetOnDemandInactivityTimer();
    }

    private void UpdateOnDemandRowSelection()
    {
        // Update rows in place so the episode under the pointer stays put.
        foreach (var row in OnDemandListPanel.Children.OfType<Border>())
        {
            if (row.Tag is not int index || row.Child is not Grid content) continue;
            var selected = index == _onDemandSelectionIndex;
            row.Background = (Brush)FindResource(selected ? "GuideSelectionBrush" : "GuideTelevisionBrush");
            foreach (var text in content.Children.OfType<TextBlock>())
                text.Foreground = selected ? Brushes.Black : Brushes.White;
            if (content.Children[0] is TextBlock title)
                title.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        RefreshViewerTheme();
    }

    private void UpdateOnDemandItemContext()
    {
        if (_onDemandVisibleItems.Count == 0) return;
        var item = _onDemandVisibleItems[Wrap(_onDemandSelectionIndex, _onDemandVisibleItems.Count)];
        OnDemandContextTitle.Text = item.Title;
        AppendSourceLabel(OnDemandContextTitle,item.SourceLabel);
        if (item.ImportOrigin is {} origin) AppendSourceLabel(OnDemandContextTitle,origin.Name);
        OnDemandContextTitle.Foreground = (Brush)FindResource("ShowTitleBrush");
        OnDemandContextType.Text = item.Kind;
        OnDemandContextDuration.Text = item.DurationText;
        OnDemandContextDescription.Text = item.Description;
    }

    private void MoveOnDemandSelection(int delta)
    {
        _onDemandReturnGeneration=null;
        if(_randomActionsFocused){_randomActionIndex=Wrap(_randomActionIndex+delta,2);UpdateRandomActions();ResetOnDemandInactivityTimer();return;}
        var count = _onDemandView == OnDemandView.Categories
            ? _onDemandCategoryButtons.Count
            : _onDemandVisibleItems.Count;
        if (count == 0) return;
        _onDemandSelectionIndex = Wrap(_onDemandSelectionIndex + delta, count);
        if (_onDemandView == OnDemandView.Categories)
            UpdateOnDemandCategorySelection();
        else
        {
            BuildOnDemandList();
            UpdateOnDemandItemContext();
        }
        ResetOnDemandInactivityTimer();
    }

    private void ActivateOnDemandSelection()
    {
        if(_randomActionsFocused&&_onDemandView==OnDemandView.Episodes){StartRandomOnDemand(_randomActionIndex==0?OnDemandPlayMode.RandomStart:OnDemandPlayMode.RandomEpisodes);return;}
        if (_onDemandView == OnDemandView.Categories && _onDemandCategoryButtons.Count > 0)
        {
            var category = (OnDemandCategory)_onDemandCategoryButtons[
                Wrap(_onDemandSelectionIndex, _onDemandCategoryButtons.Count)].Tag;
            OpenOnDemandCategory(category);
            return;
        }

        if (_onDemandVisibleItems.Count == 0) return;
        var item = _onDemandVisibleItems[Wrap(_onDemandSelectionIndex, _onDemandVisibleItems.Count)];
        if(item.Kind=="CHANNEL"){
            _channelMenuIndex=_onDemandSelectionIndex; _browseChannel=item.Path;
            ResetOnDemandSearch();OpenOnDemandCategory(OnDemandCategory.Channels);return;
        }
        if (item.IsSeries)
        {
            _onDemandParentSelectionIndex = _onDemandSelectionIndex;
            OpenOnDemandSeries(item);
            return;
        }
        StartOnDemandPlayback(item, _onDemandProgress.ForPath(item.Path)?.PositionMs ?? 0);
    }

    private void MoveOnDemandWithArrow(System.Windows.Input.Key key)
    {
        if(_randomActionsFocused){if(key==Key.Down){_randomActionsFocused=false;UpdateRandomActions();}else {_randomActionIndex=1-_randomActionIndex;UpdateRandomActions();}ResetOnDemandInactivityTimer();return;}
        if (_onDemandView == OnDemandView.Categories)
        {
            var target = RemoteKeyboard.Move(_onDemandSelectionIndex, key,
                [new Point(0, 0), new Point(1, 0), new Point(0, 1), new Point(1, 1), new Point(0, 2), new Point(1, 2),new Point(0,3)]);
            MoveOnDemandSelection(target - _onDemandSelectionIndex);
        }
        else if (key is System.Windows.Input.Key.Up or System.Windows.Input.Key.Down)
            MoveOnDemandSelection(key == System.Windows.Input.Key.Up ? -1 : 1);
    }

    private void GoBackOnDemand()
    {
        _onDemandReturnGeneration=null;
        if (!IsOnDemandVisible) return;
        if(_randomActionsFocused){_randomActionsFocused=false;UpdateRandomActions();return;}
        if (_onDemandView == OnDemandView.Episodes)
        {
            OpenOnDemandCategory(_onDemandCategory);
            _onDemandSelectionIndex = Math.Clamp(_onDemandParentSelectionIndex, 0, Math.Max(0, _onDemandVisibleItems.Count - 1));
            BuildOnDemandList();
            UpdateOnDemandItemContext();
        }
        else if (_onDemandView == OnDemandView.Items)
        {
            if(_onDemandCategory==OnDemandCategory.Channels&&_browseChannel!=null){
                _browseChannel=null;ResetOnDemandSearch();OpenOnDemandCategory(_onDemandCategory);
                _onDemandSelectionIndex=Math.Min(_channelMenuIndex,Math.Max(0,_onDemandVisibleItems.Count-1));BuildOnDemandList();UpdateOnDemandItemContext();return;
            }
            _onDemandSelectionIndex = (int)_onDemandCategory;
            BuildOnDemandCategories();
        }
        else
        {
            _ = ReturnFromOnDemandToGuideAsync();
            return;
        }
        ResetOnDemandInactivityTimer();
    }

    private async Task ReturnFromOnDemandToGuideAsync()
    {
        await ShowGuideAsync();
        ExitOnDemand();
        PositionPlayerInPreview(GuidePreviewHost);
        if (GuideOverlay.Visibility != Visibility.Visible) return;
        _guideOptionsFocused = true;
        _guideOptionIndex = 0;
        GuideQuickActionsPanel.Visibility = Visibility.Visible;
        UpdateGuideOptionSelection();
        UpdateGuideFooterInstructions();
        ResetGuideInactivityTimer();
    }

    private void UpdateOnDemandFooterInstructions()
    {
        if(_onDemandView!=OnDemandView.Episodes)ResetRandomActions();
        ResumeSeriesControls.Visibility = _onDemandCategory == OnDemandCategory.ResumeSeries && _onDemandView == OnDemandView.Items ? Visibility.Visible : Visibility.Collapsed;
        OnDemandFooterText.Text = _mouseRemoteEnabled
            ? "ON DEMAND   •   WHEEL: MOVE   •   LEFT CLICK: SELECT   •   RIGHT CLICK: BACK   •   HOLD BOTH: EXIT"
            : "ON DEMAND   •   ARROWS: MOVE   •   ENTER: SELECT   •   BACKSPACE: BACK   •   HOLD BACKSPACE: EXIT   •   G: GUIDE";
        if(_onDemandView==OnDemandView.Episodes)OnDemandFooterText.Text+="   •   Q / SHIFT: RANDOM";
    }

    private void OpenOnDemandSeries(OnDemandCatalogItem series)
    {
        _onDemandReturnGeneration=null;
        _onDemandView = OnDemandView.Episodes;
        _onDemandSeries=series;_randomActionsFocused=false;_randomActionIndex=0;
        RandomActions.Visibility=Visibility.Visible;UpdateRandomActions();
        _onDemandSearchSource = series.Children ?? [];
        _onDemandVisibleItems = OnDemandSearch.Filter(_onDemandSearchSource, OnDemandSearchBox.Text);
        _onDemandSelectionIndex = 0;
        OnDemandCategoryPanel.Visibility = Visibility.Collapsed;
        OnDemandListView.Visibility = Visibility.Visible;
        OnDemandSectionTitle.Text = "ON DEMAND";
        BuildOnDemandList();
        UpdateOnDemandItemContext();
        UpdateOnDemandFooterInstructions();
        ResetOnDemandInactivityTimer();
    }

    private bool _onDemandPlaybackReady;

    private void StartOnDemandPlayback(OnDemandCatalogItem item, long resumeAtMs) => StartOnDemandPlaybackCore(item,resumeAtMs,OnDemandPlayMode.Normal);

    private async void StartOnDemandPlaybackCore(OnDemandCatalogItem item, long resumeAtMs, OnDemandPlayMode mode)
    {
        if (!_playbackReady) {
            OnDemandContextDescription.Text="Preparing playback…";
            if (_playbackInitialization is {} initialization) await initialization;
            if (!_playbackReady || !IsOnDemandVisible || _residentHidden) return;
        }
        if (_bedtimeBlocked || string.IsNullOrWhiteSpace(item.Path) || (item.StreamId is null && !item.IsArchive && !System.IO.File.Exists(item.Path)))
        {
            OnDemandContextType.Text = "NOT AVAILABLE";
            OnDemandContextDescription.Text = "That file is no longer available. Rescan the library in Admin Tools.";
            ResetOnDemandInactivityTimer();
            return;
        }

        SaveCurrentOnDemandProgress();
        _onDemandPlayMode=mode;
        HideOnDemandTransport();
        // Retire live metadata requests before selecting the local playback item.
        CancelSavedStream();
        var openingGeneration=++_tuneGeneration;
        _bannerRequest.Cancel();
        _currentProgramMetadata = null;
        _onDemandPlaybackReady = false;
        ResetTemporaryCrop();
        _currentOnDemandItem = item;
        StopMusic();StopWeather();StopIptv();
        _onDemandPlaying = true;
        ApplyOnDemandInfo();
        ClearTimeshiftMarker();
        SilencePlaybackAudio();
        CancelChannelTune();
        _delayedFeed.CancelTune();
        CancelDirectPlay(); await _directDeparture;
        if(openingGeneration!=_tuneGeneration||!_onDemandPlaying||_currentOnDemandItem!=item)return;
        var location=item.Path;
        _externalPlayback=null;
        if(item.StreamId is not null){await RunSavedStreamAsync(item,openingGeneration);return;}
        if(item.IsArchive)
        {
            try
            {
                using var http=new System.Net.Http.HttpClient{Timeout=TimeSpan.FromSeconds(25)};
                var route=WebContentRoute;
                var selected=await Y2Kable.Core.ExternalStreaming.Open(http,RuntimeConfig.HouseholdServerUrl,item.ArchiveChannelId!,item.ArchiveMediaId!,route,onDemand:true);
                if(openingGeneration!=_tuneGeneration||_residentHidden||!_onDemandPlaying||_currentOnDemandItem!=item||_channelDirectoryClosed)return;
                _externalPlayback=selected;location=selected.Url;
            }
            catch
            {
                if(openingGeneration!=_tuneGeneration||!_onDemandPlaying||_currentOnDemandItem!=item)return;
                _onDemandPlaying=false;await StopPlaybackAsync();
                OnDemandContextType.Text="NOT AVAILABLE";
                OnDemandContextDescription.Text="This Archive video could not be opened through the selected streaming route. Try again or choose another video.";
                ShowPlaybackNotice("Archive video unavailable. Choose another video or press LIVE.");
                return;
            }
        }
        var switched = await SwitchPlaybackAsync(location, item.IsArchive || item.StreamId is not null ? FromType.FromLocation : FromType.FromPath);
        if (openingGeneration!=_tuneGeneration || _residentHidden || !switched || !_onDemandPlaying || _currentOnDemandItem != item || _channelDirectoryClosed) return;
        _onDemandPlaybackReady = true;
        RememberOpenedSeries(item);
        _onDemandProgressTimer.Stop();
        _onDemandProgressTimer.Start();

        if (resumeAtMs > 0)
        {
            var attempts = 0;
            var seek = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            seek.Tick += (_, _) =>
            {
                if (++attempts > 30 || !_onDemandPlaying || _currentOnDemandItem?.Path != item.Path)
                {
                    seek.Stop();
                    return;
                }
                if (!_player.IsSeekable || _player.Length <= 0) return;
                _player.Time = Math.Min(resumeAtMs, Math.Max(0, _player.Length - 1_000));
                seek.Stop();
            };
            seek.Start();
        }

        ApplyOnDemandInfo();
        ChannelBanner.Visibility = Visibility.Visible;
        _channelBannerTimer.Stop();
        _channelBannerTimer.Interval = TimeSpan.FromSeconds(5);
        _channelBannerTimer.Start();
        ExitOnDemand();
    }

    private void ApplyOnDemandInfo()
    {
        if (!_onDemandPlaying || _currentOnDemandItem is not { } item) return;
        ChannelNumber.Text = string.Empty;
        ChannelName.Text = "ON DEMAND";
        ShowNameText.Text = string.IsNullOrWhiteSpace(item.SeriesTitle) ? item.Title : item.SeriesTitle;
        ScheduleTimeText.Text = "ON DEMAND";
        EpisodeLineText.Text = item.Title;
        EpisodeCodeText.Text = item.Kind is "MOVIE" or "EPISODE" ? string.Empty : item.Kind;
        DescriptionText.Text = item.Description;
        DescriptionText.Visibility = string.IsNullOrWhiteSpace(item.Description) ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Visibility = Visibility.Collapsed;
        UpdateCurrentFavoriteStar();
    }

    private void ResumeLastOnDemand()
    {
        var saved = _onDemandProgress.LastResumable();
        if (saved is null)
        {
            ShowOnDemand();
            OnDemandContextTitle.Text = "Resume On Demand";
            OnDemandContextType.Text = "NO SAVED POSITION";
            OnDemandContextDuration.Text = string.Empty;
            OnDemandContextDescription.Text = "Start an On Demand title and Y2Kable will save your place automatically.";
            return;
        }
        _onDemandCatalog = OnDemandCatalogLoader.Load(_kidModeEnabled, RuntimeConfig.LegacyLibraryPath,
            RuntimeConfig.ProgramCatalogRoot, RuntimeConfig.MediaRoot);
        var item = FlattenOnDemand(_onDemandCatalog).FirstOrDefault(candidate =>
            candidate.Path.Equals(saved.Path, StringComparison.OrdinalIgnoreCase));
        if(item is null){ShowOnDemand();return;}
        StartOnDemandPlayback(item, saved.PositionMs);
    }

    private static IEnumerable<OnDemandCatalogItem> FlattenOnDemand(IEnumerable<OnDemandCatalogItem> items)
    {
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Path) && !item.IsSeries) yield return item;
            if (item.Children is null) continue;
            foreach (var child in FlattenOnDemand(item.Children)) yield return child;
        }
    }

    private void SaveCurrentOnDemandProgress()
    {
        if (_onDemandPlayMode!=OnDemandPlayMode.Normal || !_onDemandPlaying || !_onDemandPlaybackReady || _currentOnDemandItem is null || _currentOnDemandItem.StreamId is not null) return;
        var position = _player.Time;
        var duration = _player.Length;
        if (position > 0) _onDemandProgress.Record(_currentOnDemandItem, position, duration);
    }

    private void OnDemandPlaybackEnded()
    {
        if (!_onDemandPlaying || _currentOnDemandItem is null) return;
        HideOnDemandTransport();
        var finished = _currentOnDemandItem;
        if(finished.StreamId is not null)return; // The bounded stream monitor owns waiting/retry.
        if(_onDemandPlayMode==OnDemandPlayMode.Normal)_onDemandProgress.Complete(finished.Path);
        _onDemandProgressTimer.Stop();
        // Do not save the completed episode again while starting its successor.
        _onDemandPlaybackReady = false;
        var next = _onDemandPlayMode==OnDemandPlayMode.Normal ? NextOnDemandEpisode(_onDemandCatalog, finished) : OnDemandRandom.Next(_randomEpisodePool,finished,_onDemandPlayMode);
        if (next is not null && (next.IsArchive || System.IO.File.Exists(next.Path)))
        {
            StartOnDemandPlaybackCore(next, 0, _onDemandPlayMode);
            return;
        }
        _onDemandPlaying = false;
        _currentOnDemandItem = null;
        PlayChannel(_channelIndex, showBanner: true);
    }

    private static OnDemandCatalogItem? NextOnDemandEpisode(
        IEnumerable<OnDemandCatalogItem> catalog, OnDemandCatalogItem finished)
    {
        if (finished.Kind == "MOVIE") return null;
        foreach (var series in catalog.Where(item => item.IsSeries))
        {
            var episodes = series.Children!;
            for (var index = 0; index < episodes.Count; index++)
            {
                if (!string.Equals(episodes[index].Path, finished.Path, StringComparison.OrdinalIgnoreCase)) continue;
                return episodes.Skip(index+1).FirstOrDefault(e=>!e.OutOfRotation);
            }
        }
        return null;
    }

    private void ResetOnDemandInactivityTimer()
    {
        if (_fakePowerOff || !IsOnDemandVisible) return;
        _onDemandInactivityTimer.Stop();
        if (!IsOnDemandSearchEditing) _onDemandInactivityTimer.Start();
    }

    private static int Wrap(int value, int count) => (value % count + count) % count;

    private static string CategoryLabel(OnDemandCategory category) => category switch
    {
        OnDemandCategory.TvSeries => "TV SERIES",
        OnDemandCategory.Movies => "MOVIES",
        OnDemandCategory.Favorites => "FAVORITES",
        OnDemandCategory.ResumeSeries => "RESUME SERIES",
        OnDemandCategory.Streams => "EXTERNAL VIDEO",
        OnDemandCategory.Channels => "CHANNELS",
        _ => "ALL"
    };

    private enum OnDemandView { Categories, Items, Episodes }
    private enum OnDemandCategory { All, TvSeries, Movies, Favorites, ResumeSeries, Streams, Channels }
}
