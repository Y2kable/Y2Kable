using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Y2Kable.Core;

namespace Y2Kable;

public partial class MainWindow : Window
{
    private static readonly Y2KableRuntimeConfig RuntimeConfig = ClientRuntime.Runtime;
    private ChannelInfo[] Channels = [];
    private readonly ClockPanelPublisher _clockPanel = new();

    private LibVLC _libVlc = null!;
    private LibVLCSharp.Shared.MediaPlayer _player = null!;
    private readonly DelayedHlsServer _delayedFeed = new(RuntimeConfig.HouseholdServerUrl, TimeSpan.FromSeconds(30));
    private readonly ProgramMetadataService _metadata = new(TimeSpan.FromSeconds(30));
    private readonly GuideDataService _guideData = new(TimeSpan.FromSeconds(30));
    private readonly DispatcherTimer _volumeOverlayTimer;
    private readonly DispatcherTimer _channelBannerTimer;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _blockBoundaryTimer=new(){Interval=TimeSpan.FromMilliseconds(200)};
    private readonly DispatcherTimer _programRefreshTimer;
    private readonly DispatcherTimer _familyPolicyTimer;
    private readonly DispatcherTimer _middleMouseHoldTimer;
    private readonly DispatcherTimer _bothMouseHoldTimer;
    private readonly DispatcherTimer _leftMouseHoldTimer;
    private readonly DispatcherTimer _rightMouseHoldTimer;
    private readonly DispatcherTimer _guideResizeTimer;
    private readonly DispatcherTimer _guideInactivityTimer;
    private readonly DispatcherTimer _onDemandInactivityTimer;
    private readonly DispatcherTimer _onDemandProgressTimer;
    private readonly DispatcherTimer _backKeyHoldTimer;
    private readonly DispatcherTimer _customCursorHideTimer;
    private IntPtr _windowHandle;
    private int _channelIndex;
    private int _displayVolume = 50;
    private bool _volumeMuted;
    private int _tuneGeneration;
    private CancellationTokenSource _bannerRequest = new();
    private bool _programRefreshInProgress;
    private IReadOnlyList<GuideChannel> _guideChannels = [];
    private readonly List<GuideCellVisual> _guideCells = [];
    private readonly List<GuideChannelCellVisual> _guideChannelCells = [];
    private DateTimeOffset _guideWindowStart;
    private DateTimeOffset _guideWindowStop;
    private int _guideChannelIndex;
    private int _guideProgramIndex;
    private int _guideVisibleChannelStart;
    private const int GuideVisibleRowCount = 4;
    private int _guideTimeColumnCount = 3;
    private int _guideEntryChannelIndex;
    private bool _guideChannelFocused;
    private bool _mouseRemoteEnabled;
    private bool _middleMouseDown;
    private bool _middleMouseHoldTriggered;
    private bool _leftMouseDown;
    private bool _rightMouseDown;
    private bool _mouseChordActive;
    private bool _suppressLeftClick;
    private bool _suppressRightClick;
    private bool _leftMouseHoldTriggered;
    private bool _rightMouseHoldTriggered;
    private int _mouseChordStage;
    private MouseChordOrigin _mouseChordOrigin;
    private int _wheelDeltaAccumulator;
    private int _wheelDirection;
    private bool _wheelGestureArmed;
    private DateTime _lastWheelInputUtc = DateTime.MinValue;
    private NativePoint _savedCursorPosition;
    private bool _cursorCaptured;
    private bool _isFullscreen;
    private WindowStyle _restoreWindowStyle;
    private ResizeMode _restoreResizeMode;
    private WindowState _restoreWindowState;
    private bool _restoreTopmost;
    private Rect _restoreWindowBounds;

    public MainWindow()
    {
        InitializeComponent();
        InitializeScreenFit();
        InitializeViewerMemory();
        InitializeMonitorSupport();
        InitializeReturnToTvShortcut();
        InitializeAux();
        InitializeUpNext();
        InitializeBugTimer();
        InitializeLocalSettings();
        InitializeViewerTheme();
        InitializeOnDemandTransport();
        _volumeOverlayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _volumeOverlayTimer.Tick += (_, _) =>
        {
            _volumeOverlayTimer.Stop();
            VolumeOverlay.Visibility = Visibility.Collapsed;
            GuideVolumeOverlay.Visibility = Visibility.Collapsed;
            OnDemandVolumeOverlay.Visibility = Visibility.Collapsed;
        };
        _channelBannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _channelBannerTimer.Tick += (_, _) =>
        {
            _channelBannerTimer.Stop();
            ChannelBanner.Visibility = Visibility.Collapsed;
        };
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) =>
        {
            var clock = DateTime.Now.ToString("h:mm tt");
            ClockText.Text = clock;
            GuideClockText.Text = clock;
            OnDemandClockText.Text = clock;
            EnforceCachedPolicy();
            UpdatePlaybackCrop();
            UpdateChannelBug();
            RestoreDirectPlayAudio();
        };
        _programRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _programRefreshTimer.Tick += async (_, _) => { await RefreshChannelDirectoryAsync(); await RefreshProgramAtBoundaryAsync(); };
        _familyPolicyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _familyPolicyTimer.Tick += async (_, _) => await RefreshFamilyPolicyAsync();
        _middleMouseHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _middleMouseHoldTimer.Tick += (_, _) =>
        {
            _middleMouseHoldTimer.Stop();
            if (_middleMouseDown)
            {
                _middleMouseHoldTriggered = true;
                SetMouseRemoteEnabled(!_mouseRemoteEnabled);
            }
        };
        _bothMouseHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _bothMouseHoldTimer.Tick += (_, _) => _ = HandleMouseChordTickAsync();
        _leftMouseHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _leftMouseHoldTimer.Tick += (_, _) => HandleSingleMouseHold(isLeft: true);
        _rightMouseHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _rightMouseHoldTimer.Tick += (_, _) => HandleSingleMouseHold(isLeft: false);
        _guideResizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _guideResizeTimer.Tick += async (_, _) =>
        {
            _guideResizeTimer.Stop();
            await RefreshGuideForCurrentSizeAsync();
        };
        _guideInactivityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _guideInactivityTimer.Tick += (_, _) => DismissGuideForInactivity();
        _onDemandInactivityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _onDemandInactivityTimer.Tick += (_, _) => ExitOnDemand();
        _onDemandProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _onDemandProgressTimer.Tick += (_, _) => SaveCurrentOnDemandProgress();
        _backKeyHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _backKeyHoldTimer.Tick += (_, _) =>
        {
            _backKeyHoldTimer.Stop();
            if (!_backKeyDown || !IsOnDemandVisible) return;
            _backKeyHoldTriggered = true;
            ExitOnDemand();
        };
        _customCursorHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _customCursorHideTimer.Tick += (_, _) =>
        {
            _customCursorHideTimer.Stop();
            HideCustomCursor(restoreNativeCursor: false);
        };
        _blockBoundaryTimer.Tick+=(_,_)=>CheckKidBlockBoundary();
        _blockBoundaryTimer.Start();
        _clockTimer.Start();
        _delayedFeed.PlaybackDelayChanged += currentDelay => Dispatcher.BeginInvoke(async () =>
        {
            if (_channelDirectoryClosed) return;
            if (_playbackSettings.DirectPlay || LocalPlayback) return;
            _guideData.CurrentPlaybackDelay = currentDelay;
            if (!_onDemandPlaying && Channels.Length > 0)
                await UpdateProgramBannerAsync(Channels[_channelIndex], ++_tuneGeneration, showBanner: false);
        });
        InitializeResidentWindow();
        ContentRendered += MainWindow_Loaded;
        RootLayout.SizeChanged += (_, _) => QueuePresentationLayout();
    }

    private async void MainWindow_Loaded(object? sender, EventArgs e)
    {
        ContentRendered -= MainWindow_Loaded;
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        _windowHandle = new WindowInteropHelper(this).Handle;
        InitializeRemoteMapperBridge();
        FocusPlaybackSurface();
        if (GetCursorPos(out var cursorPoint) && IsMouseInputForY2Kable(cursorPoint))
            ShowCustomCursor(cursorPoint);
        try
        {
            LoadPlaybackPreferences();
            _playbackInitialization = InitializePlaybackAsync();
            await _playbackInitialization;
            if (_channelDirectoryClosed) return;
            await RefreshFamilyPolicyAsync(applyChannelFilter: false);
            if (!_playbackSettings.DirectPlay && !LocalPlayback) await _delayedFeed.StartAsync();
            await RefreshChannelDirectoryAsync(initial: true);
            if (!_bedtimeBlocked && !_onDemandPlaying && !IsOnDemandVisible) { PlayChannel(RememberedChannelIndex(), showBanner: GuideOverlay.Visibility != Visibility.Visible); _ = WarmGuideCacheAsync(); }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not start: {ex.Message}";
        }
        finally
        {
            if (!_channelDirectoryClosed)
            {
                _programRefreshTimer.Start();
                _familyPolicyTimer.Start();
            }
        }
    }

    private void PlayChannel(int index, bool showBanner = true, bool deferTune = false, bool skipPixelation = false)
    {
        if(_kidModeEnabled && Channels.Length!=0)
        {
            var requested=Channels[(index+Channels.Length)%Channels.Length].Id;
            CheckKidBlockBoundary();
            index=Array.FindIndex(Channels,c=>c.Id==requested);
            if(index<0)return;
        }
        CancelSavedStream();
        ++_onDemandOpenGeneration;
        if (!_playbackReady || _channelDirectoryClosed || _residentHidden) return;
        LeaveAux(resume:false);
        SaveCurrentOnDemandProgress();
        HideOnDemandTransport();
        ResetTemporaryCrop();
        _onDemandPlaying = false;
        _onDemandPlaybackReady = false;
        _currentOnDemandItem = null;
        _onDemandProgressTimer.Stop();
        if (Channels.Length == 0) { ShowNoVisibleChannels(); return; }
        ClearTimeshiftMarker();
        _channelIndex = (index + Channels.Length) % Channels.Length;
        _clockPanel.ChannelSelected(Channels[_channelIndex].Id, Channels[_channelIndex].Number);
        if (!Channels[_channelIndex].Available) { ShowUnavailableChannel(); return; }
        var channel = Channels[_channelIndex];
        _lastChannel.Selected(channel.Id);
        ChannelNumber.Text = channel.Number;
        ChannelName.Text = channel.Name.ToUpperInvariant();
        ClockText.Text = DateTime.Now.ToString("h:mm tt");
        ShowNameText.Text = channel.Name;
        ScheduleTimeText.Text = string.Empty;
        EpisodeLineText.Text = string.Empty;
        EpisodeCodeText.Text = string.Empty;
        DescriptionText.Text = string.Empty;
        DescriptionText.Visibility = Visibility.Collapsed;
        _currentProgramMetadata = null;
        EpisodeFavoriteStar.Visibility = Visibility.Collapsed;
        ++_tuneGeneration;
        _bannerRequest.Cancel();
        StatusText.Text = string.Empty;
        StatusText.Visibility = Visibility.Collapsed;
        ChannelBanner.Visibility = showBanner ? Visibility.Visible : Visibility.Collapsed;
        _channelBannerTimer.Stop();

        SilencePlaybackAudio();
        StopMusic();
        ResetActivePlayback();
        RequestChannelTune(channel, showBanner, deferTune, skipPixelation);
    }

    private async Task UpdateProgramBannerAsync(ChannelInfo channel, int generation, bool showBanner)
    {
        if(_weather is not null){SetWeatherMetadata();return;}
        if(_iptvChannel is not null){await UpdateIptvMetadata();return;}
        if(_music is not null){SetMusicMetadata();return;}
        if(_onDemandPlaying||_channelDirectoryClosed)return;
        _localShowBanner|=showBanner;
        await TickActivePlayback();
        if(generation!=_tuneGeneration||_onDemandPlaying||_channelDirectoryClosed)return;
        ApplyActiveProgram();
    }

    private async Task RefreshProgramAtBoundaryAsync()
    {
        if (_residentHidden || _auxActive || _onDemandPlaying || _channelDirectoryClosed || IsTuning || _programRefreshInProgress || Channels.Length == 0 || !Channels[_channelIndex].Available) return;

        // Match the stream's selected clock, including a cold channel with no prior footage.
        var delayedNow = (_activePlayback is {} active ? DateTimeOffset.FromUnixTimeMilliseconds(active.PresentationTime) : ViewedLiveTime).LocalDateTime;
        if (_currentProgramMetadata is not null && delayedNow < _currentProgramMetadata.Stop) return;

        _programRefreshInProgress = true;
        try
        {
            var channel = Channels[_channelIndex];
            await UpdateProgramBannerAsync(channel, ++_tuneGeneration, showBanner: false);
        }
        finally
        {
            _programRefreshInProgress = false;
        }
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => PlayChannel(_channelIndex - 1, deferTune: true);
    private void Next_Click(object sender, RoutedEventArgs e) => PlayChannel(_channelIndex + 1, deferTune: true);

    private void Channel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var index))
            PlayChannel(index);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) { _shiftTapPending=false; e.Handled=HandleOverlayMonitorShortcut(new PlayerKeyInput(e.Key,e.IsRepeat,Keyboard.Modifiers));return; }
        if (IsOnDemandSearchEditing)
        {
            if (e.Key is Key.Escape or Key.Enter) { EndOnDemandSearchEditing(); e.Handled = true; }
            return;
        }
        var input = new PlayerKeyInput(e.Key, e.IsRepeat, Keyboard.Modifiers) { Handled = e.Handled };
        HandlePlayerKeyDown(input);
        e.Handled = input.Handled;
    }

    private void HandlePlayerKeyDown(PlayerKeyInput e)
    {
        if (e.Handled) return;
        if (IsOnDemandVisible && _onDemandCategory == OnDemandCategory.ResumeSeries && e.Key == ForgetSeriesKey && e.Modifiers == ModifierKeys.None)
        { e.Handled = true; if (!e.IsRepeat) ForgetSelectedSeries(); return; }
        if (HandleOverlayMonitorShortcut(e)) { e.Handled=true; return; }
        if (_connectionLost && e.Key==Key.Enter) {e.Handled=true;if(!e.IsRepeat)OpenLocalSettings();return;}
        if(e.Key==Key.F3 && e.Modifiers==ModifierKeys.None){e.Handled=true;if(!e.IsRepeat)ToggleReview();return;}
        if(e.Key==Key.F9){e.Handled=true;if(!e.IsRepeat)OpenLocalSettings();return;}
        if (e.Key == Key.F8)
        {
            e.Handled = true;
            if (!e.IsRepeat) ShowScreenFit();
            return;
        }
        if (!_playbackReady && e.Key is not (Key.Escape or Key.F11 or Key.Space)) return;
        _textKeyRepeat = e.IsRepeat;
        if (e.Key is not (Key.LeftShift or Key.RightShift)) _shiftTapPending = false;
        if ((e.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
        if (e.Key == Key.B) { e.Handled = true; if (!e.IsRepeat) ToggleBugVisibility(); return; }
        if (e.Key == Key.P)
        {
            if (!e.IsRepeat) ToggleFakePower();
            e.Handled = true;
            return;
        }
        if (_fakePowerOff || _bedtimeBlocked) { e.Handled = true; return; }
        if(e.Key==Key.A) {if(!e.IsRepeat){if(e.Modifiers.HasFlag(ModifierKeys.Shift))ChooseStation();else CycleInput();}e.Handled=true;return;}
        if(_auxActive && _auxInput==2 && e.Key==Key.C){if(!e.IsRepeat)ToggleAuxCrop();e.Handled=true;return;}
        if(_auxActive && _auxInput==3 && HandleAux3Key(e.Key,e.IsRepeat)){e.Handled=true;return;}
        if(_auxActive && _auxInput==2)
        {
            if(_discWindow is {} disc && DiscPlaybackView.KeyAction(e.Key) is {} action)
            { if(!e.IsRepeat || DiscPlaybackView.Repeats(action))disc.Handle(action);e.Handled=true;return; }
            if(e.Key is Key.Escape or Key.F11) { if(!e.IsRepeat){ToggleFullscreen();_auxPreviousTopmost=Topmost;}e.Handled=true;return; }
            if(e.Key is not (Key.W or Key.S)) { if(e.Key==Key.Enter&&!e.IsRepeat&&_discWindow is null)LaunchDisc();e.Handled=true;return; }
        }
        if(_auxActive && e.Key is not (Key.W or Key.S))LeaveAux(resume:true);
        if (HandleChannelNumber(e)) return;
        if (e.Key == Key.C)
        {
            if (!e.IsRepeat) ToggleTemporaryCrop();
            e.Handled = true;
            return;
        }
        if (e.Key is Key.M or Key.VolumeMute)
        {
            if (!e.IsRepeat) ToggleVolumeMute();
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Q or Key.Apps && _onDemandPlaying && !IsOnDemandVisible && GuideOverlay.Visibility != Visibility.Visible)
        { if(!e.IsRepeat)ReturnToOnDemandPlayback();e.Handled=true;return; }
        if (e.Key is Key.Q or Key.Apps && IsOnDemandVisible && _onDemandView==OnDemandView.Episodes)
        { if(!e.IsRepeat)ToggleRandomActionsFocus();e.Handled=true;return; }
        if (e.Key is Key.Q or Key.Apps && GuideOverlay.Visibility == Visibility.Visible)
        {
            if (!e.IsRepeat) ToggleGuideOptionsFocus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.L)
        {
            if (!e.IsRepeat) ReturnToLastChannel();
            e.Handled = true;
            return;
        }
        if (e.Key is Key.W or Key.S)
        {
            if (IsOnDemandVisible) ExitOnDemand();
            if (GuideOverlay.Visibility == Visibility.Visible) HideGuide();
            PlayChannel(_channelIndex + (e.Key == Key.W ? 1 : -1), deferTune: true);
            e.Handled = true;
            return;
        }
        if(_savedStreamWaiting && e.Key==Key.Enter){if(!e.IsRepeat)RetrySavedStream();e.Handled=true;return;}
        if (e.Key == Key.Space)
        {
            if (!e.IsRepeat) ToggleInfo();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.G)
        {
            if (!e.IsRepeat) _ = ToggleKeyboardGuideAsync();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && !e.IsRepeat)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.X && !e.IsRepeat &&
            (GuideOverlay.Visibility == Visibility.Visible || ChannelBanner.Visibility == Visibility.Visible || IsOnDemandVisible))
        {
            ToggleFavoriteForCurrentContext();
            e.Handled = true;
            return;
        }
        if ((GuideOverlay.Visibility == Visibility.Visible || IsOnDemandVisible && _onDemandView==OnDemandView.Episodes || _onDemandPlaying && !IsOnDemandVisible) && !e.IsRepeat &&
            (e.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0 &&
            e.Key is Key.LeftShift or Key.RightShift)
        {
            _shiftTapPending = true;
            e.Handled = true;
            return;
        }
        if (GuideOverlay.Visibility == Visibility.Visible && _guideOptionsFocused)
        {
            if (e.Key is Key.Right or Key.Down)
            {
                MoveGuideOptionWithArrow(e.Key);
                e.Handled = true;
                return;
            }
            if (e.Key is Key.Left or Key.Up)
            {
                MoveGuideOptionWithArrow(e.Key);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                if (!e.IsRepeat) ActivateGuideOption();
                e.Handled = true;
                return;
            }
        }
        if (IsOnDemandVisible)
        {
            if (e.Key == Key.Back)
            {
                if (!e.IsRepeat && !_backKeyDown)
                {
                    _backKeyDown = true;
                    _backKeyHoldTriggered = false;
                    _backKeyHoldTimer.Stop();
                    _backKeyHoldTimer.Start();
                }
                e.Handled = true;
                return;
            }
            if (e.Key is Key.Up or Key.Left)
            {
                MoveOnDemandWithArrow(e.Key);
                e.Handled = true;
                return;
            }
            if (e.Key is Key.Down or Key.Right)
            {
                MoveOnDemandWithArrow(e.Key);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                if (!e.IsRepeat) ActivateOnDemandSelection();
                e.Handled = true;
                return;
            }
        }
        if (e.Key==Key.Right && GuideOverlay.Visibility!=Visibility.Visible && !IsOnDemandVisible &&
            !_onDemandPlaying && !IsTuning && HasTimeshiftMarker && ArchivePlayback && _localOpening!=null)
        {
            if(!e.IsRepeat)_=SeekLocal(30_000);
            e.Handled=true;
            return;
        }
        if (GuideOverlay.Visibility == Visibility.Visible && e.Key == Key.Enter)
        {
            if (!e.IsRepeat) AcceptGuideChannel();
            e.Handled = true;
            return;
        }
        if (GuideOverlay.Visibility == Visibility.Visible &&
            e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            MoveGuideSelection(e.Key);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Back && GuideOverlay.Visibility == Visibility.Visible)
        {
            if (!e.IsRepeat)
            {
                if (_guideOptionsFocused) LeaveGuideOptionsFocus();
                else _ = ToggleKeyboardGuideAsync();
            }
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Add or Key.OemPlus or Key.VolumeUp) ChangeVolume(1);
        if (e.Key is Key.Subtract or Key.OemMinus or Key.VolumeDown) ChangeVolume(-1);
        if (e.Key == Key.F11)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Window_KeyUp(object sender, KeyEventArgs e)
    {
        if (IsOnDemandSearchEditing)
        {
            if (e.Key is Key.Escape or Key.Enter) { EndOnDemandSearchEditing(); e.Handled = true; }
            return;
        }
        var input = new PlayerKeyInput(e.Key, e.IsRepeat, Keyboard.Modifiers) { Handled = e.Handled };
        HandlePlayerKeyUp(input);
        e.Handled = input.Handled;
    }

    private void HandlePlayerKeyUp(PlayerKeyInput e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift)
        {
            if (_shiftTapPending && !_fakePowerOff) {if(IsOnDemandVisible)ToggleRandomActionsFocus();else if(GuideOverlay.Visibility==Visibility.Visible)ToggleGuideOptionsFocus();else if(_onDemandPlaying)ReturnToOnDemandPlayback();}
            _shiftTapPending = false;
        }
        if (e.Key != Key.Back || !_backKeyDown) return;
        _backKeyHoldTimer.Stop();
        _backKeyDown = false;
        if (!_backKeyHoldTriggered && IsOnDemandVisible)
            GoBackOnDemand();
        _backKeyHoldTriggered = false;
        e.Handled = true;
    }

    private async Task CycleInfoGuideAsync()
    {
        if (_onDemandPlaying) { ApplyOnDemandInfo(); ShowOnDemandTransport("INFO"); }
        if (GuideOverlay.Visibility == Visibility.Visible)
        {
            var returnChannel = _guideEntryChannelIndex;
            var acceptPreview = _guideChannelFocused;
            HideGuide();
            if (!acceptPreview && returnChannel != _channelIndex)
                PlayChannel(returnChannel, showBanner: false);
            return;
        }

        if (ChannelBanner.Visibility == Visibility.Visible)
        {
            await ShowGuideAsync();
            return;
        }

        _channelBannerTimer.Stop();
        ChannelBanner.Visibility = Visibility.Visible;
        _channelBannerTimer.Interval = TimeSpan.FromSeconds(5);
        _channelBannerTimer.Start();
    }

    private async Task ShowGuideAsync()
    {
        if(_savedStreamWaiting){CancelSavedStream();PlayChannel(_channelIndex,showBanner:false);}
        ++_onDemandOpenGeneration;
        var opening = ++_guideLoadGeneration;
        await RefreshChannelDirectoryAsync(beforeGuide: true);
        if (_channelDirectoryClosed || _residentHidden || opening != _guideLoadGeneration) return;
        _channelBannerTimer.Stop();
        ChannelBanner.Visibility = Visibility.Collapsed;
        GuideOverlay.Visibility = Visibility.Visible;
        ResetGuideInactivityTimer();
        GuideClockText.Text = DateTime.Now.ToString("h:mm tt");
        GuideSelectedShowText.Text = "LOADING GUIDE…";
        GuideSelectedChannelNumberText.Text = string.Empty;
        GuideSelectedChannelNameText.Text = string.Empty;
        GuideSelectedEpisodeCodeText.Text = string.Empty;
        GuideSelectedTimeText.Text = string.Empty;
        GuideSelectedEpisodeText.Text = string.Empty;
        GuideSelectedDescriptionText.Text = string.Empty;
        VolumeOverlay.Visibility = Visibility.Collapsed;
        GuideVolumeOverlay.Visibility = Visibility.Collapsed;
            OnDemandVolumeOverlay.Visibility = Visibility.Collapsed;
        _guideEntryChannelIndex = _channelIndex;
        _guideChannelFocused = false;
        _guideOptionsFocused = false;
        _guideOptionIndex = 0;

        ConfigureResponsiveGuideLayout();
        UpdateGuideOptionSelection();
        UpdateGuideFooterInstructions();
        PositionPlayerInPreview(GuidePreviewHost);

        var playbackNow = _guideData.PlaybackNow;
        _guideData.InvalidateScheduleCache();
        _guideChannels = [];
        ConfigureGuideWindow(playbackNow);

        await LoadGuideWindowAsync(_guideWindowStart, playbackNow, _guideEntryChannelIndex);
    }

    private void HideGuide()
    {
        ++_guideLoadGeneration;
        _guidePageLoading = false;
        _guideResizeTimer.Stop();
        _guideInactivityTimer.Stop();
        _guideOptionsFocused = false;
        UpdateGuideOptionSelection();
        GuideOverlay.Visibility = Visibility.Collapsed;
        GuideVolumeOverlay.Visibility = Visibility.Collapsed;
            OnDemandVolumeOverlay.Visibility = Visibility.Collapsed;
        PlayerView.Width = double.NaN;
        PlayerView.Height = double.NaN;
        PlayerView.HorizontalAlignment = HorizontalAlignment.Stretch;
        PlayerView.VerticalAlignment = VerticalAlignment.Stretch;
        UpdateVideoOverscan();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyScreenBorder();
        QueuePresentationLayout();
    }

    private async Task RefreshGuideForCurrentSizeAsync()
    {
        if (GuideOverlay.Visibility != Visibility.Visible || _guideChannels.Count == 0) return;
        ConfigureResponsiveGuideLayout();
        PositionPlayerInPreview(GuidePreviewHost);

        var selected = SelectedGuideProgram();
        var anchor = selected is null ? _guideWindowStart : GuideBrowsing.VisibleAnchor(selected.Start, selected.Stop, _guideWindowStart, _guideWindowStop);
        var columns = GuideTimeColumns;
        var start = anchor >= _guideWindowStart.AddMinutes(columns * 30) ? GuideBrowsing.Round(anchor) : _guideWindowStart;
        await LoadGuideWindowAsync(start, anchor, _guideChannelIndex);
    }

    private void SetGuideTimeLabels()
    {
        GuideDayText.Text = _guideWindowStart.LocalDateTime.ToString("ddd M/d", System.Globalization.CultureInfo.InvariantCulture);
        GuideTimeHeaderPanel.Children.Clear();
        GuideTimeHeaderPanel.ColumnDefinitions.Clear();
        for (var column = 0; column < _guideTimeColumnCount; column++)
        {
            GuideTimeHeaderPanel.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            var divider = new Border
            {
                Width = 1,
                Height = 24,
                Background = new SolidColorBrush(Color.FromRgb(74, 79, 83)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(divider, column);
            GuideTimeHeaderPanel.Children.Add(divider);

            var label = new OverflowTextBlock
            {
                Text = _guideWindowStart.AddMinutes(column * 30).LocalDateTime.ToString("h:mm tt"),
                Foreground = Brushes.White,
                FontSize = 19 * Math.Min(1.5, GuideTextScale),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 0)
            };
            Grid.SetColumn(label, column);
            GuideTimeHeaderPanel.Children.Add(label);
        }
    }

    private void ConfigureGuideWindow(DateTimeOffset playbackNow)
    {
        _guideWindowStart = new DateTimeOffset(
            playbackNow.Year, playbackNow.Month, playbackNow.Day, playbackNow.Hour,
            playbackNow.Minute < 30 ? 0 : 30, 0, playbackNow.Offset);
        _guideTimeColumnCount = GuideTimeColumns;
        _guideWindowStop = _guideWindowStart.AddMinutes(_guideTimeColumnCount * 30);
        SetGuideTimeLabels();
    }

    private void ConfigureResponsiveGuideLayout()
    {
        ApplyFullscreenUiScale();
        if (_isFullscreen || ReferenceUi)
        {
            var layout = TvUiScale.FullscreenGuide(PresentationWidth, PresentationHeight, ReferenceUi);
            GuideTopRow.Height = new GridLength(layout.PreviewHeight / UiScale);
            GuidePreviewColumn.Width = new GridLength(layout.PreviewWidth / UiScale);
            GuideInfoColumn.Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            GuideTopRow.Height = new GridLength(1, GridUnitType.Star);
            GuideInfoColumn.Width = new GridLength(56, GridUnitType.Star);
            GuidePreviewColumn.Width = new GridLength(44, GridUnitType.Star);
        }
        GuideChannelRows.Height = new GridLength(GuideVisibleRowCount * CurrentGuideRowHeight);
        GuideControlsRow.Height = new GridLength(CurrentGuideRowHeight);
        GuideTimelineHeader.ColumnDefinitions[0].Width = new GridLength(180 * GuideTextScale);
        GuideDayText.FontSize = 20 * Math.Min(1.5, GuideTextScale);
        GuideFooterText.FontSize = 14 * GuideTextScale;
        foreach (var label in GuideTimeHeaderPanel.Children.OfType<TextBlock>())
            label.FontSize = 19 * Math.Min(1.5, GuideTextScale);
        GuideQuickActionsPanel.Visibility = _guideOptionsFocused || _isFullscreen || ReferenceUi || PresentationWidth >= 1500
            ? Visibility.Visible
            : Visibility.Collapsed;
        var timelineWidth = PresentationWidth / UiScale;
        GuideTimelineHeader.Width = timelineWidth;
        GuideRowsPanel.Width = timelineWidth;
    }

    private void BuildGuideRows()
    {
        GuideRowsPanel.Children.Clear();
        GuideRowsPanel.RowDefinitions.Clear();
        GuideRowsPanel.ColumnDefinitions.Clear();
        _guideCells.Clear();
        _guideChannelCells.Clear();
        GuideRowsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180 * GuideTextScale) });
        GuideRowsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var guideRowHeight = CurrentGuideRowHeight;
        const int guideRowCount = GuideVisibleRowCount;
        for (var row = 0; row < guideRowCount; row++)
            GuideRowsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(guideRowHeight) });

        ClampGuideVisibleWindow();
        var visibleChannelCount = Math.Min(guideRowCount, Math.Max(0, _guideChannels.Count - _guideVisibleChannelStart));
        for (var row = 0; row < visibleChannelCount; row++)
        {
            var channelIndex = _guideVisibleChannelStart + row;
            var channel = _guideChannels[channelIndex];
            var channelCell = new Border
            {
                Background = (Brush)FindResource("SilverBrush"),
                BorderBrush = Brushes.Black,
                BorderThickness = new Thickness(0, 0, 1, 1),
                Child = new StackPanel
                {
                    Width = 162 * GuideTextScale,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10 * GuideTextScale, 0),
                    Children =
                    {
                        new OverflowTextBlock
                        {
                            Text = channel.Number,
                            Foreground = Brushes.Black,
                            FontSize = 16 * GuideTextScale,
                            FontWeight = FontWeights.SemiBold,
                            Width = 32 * GuideTextScale,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            TextAlignment = TextAlignment.Left
                        },
                        new OverflowTextBlock
                        {
                            Text = channel.Name.ToUpperInvariant(),
                            Foreground = Brushes.Black,
                            FontSize = 15 * GuideTextScale,
                            FontWeight = FontWeights.SemiBold,
                            TextAlignment = TextAlignment.Right
                        }
                    }
                }
            };
            var clickableChannelIndex = channelIndex;
            channelCell.MouseLeftButtonDown += (_, e) =>
            {
                if (_mouseRemoteEnabled) return;
                _guideChannelIndex = clickableChannelIndex;
                _guideProgramIndex = FindProgramAt(_guideChannels[_guideChannelIndex], _guideWindowStart);
                _guideChannelFocused = true;
                PreviewGuideChannel();
                UpdateGuideSelection();
                ResetGuideInactivityTimer();
                e.Handled = true;
            };
            Grid.SetRow(channelCell, row);
            GuideRowsPanel.Children.Add(channelCell);
            _guideChannelCells.Add(new GuideChannelCellVisual(channelCell, channelIndex));

            var programGrid = new Grid { Background = Brushes.Black };
            Grid.SetRow(programGrid, row);
            Grid.SetColumn(programGrid, 1);
            GuideRowsPanel.Children.Add(programGrid);
            var cursor = _guideWindowStart;
            for (var index = 0; index < channel.Programs.Count; index++)
            {
                var program = channel.Programs[index];
                var displayStart = program.DisplayStart ?? program.Start;
                var displayStop = program.DisplayStop ?? program.Stop;
                var clippedStart = displayStart < _guideWindowStart ? _guideWindowStart : displayStart;
                var clippedStop = displayStop > _guideWindowStop ? _guideWindowStop : displayStop;
                if (clippedStop <= clippedStart) continue;
                if (clippedStart > cursor)
                {
                    programGrid.ColumnDefinitions.Add(new ColumnDefinition
                    {
                        Width = new GridLength((clippedStart - cursor).TotalMinutes, GridUnitType.Star)
                    });
                }
                var column = programGrid.ColumnDefinitions.Count;
                programGrid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength((clippedStop - clippedStart).TotalMinutes, GridUnitType.Star)
                });
                var cell = new GuideProgramCell
                {
                    Background = BrushFor(program.Category),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(126, 132, 137)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8 * GuideTextScale, 3 * GuideTextScale, 6 * GuideTextScale, 2 * GuideTextScale),
                    Child = new TextBlock
                    {
                        Text = program.DisplayTitle,
                        Foreground = Brushes.White,
                        FontSize = 15 * GuideTextScale,
                        FontWeight = FontWeights.SemiBold,
                        TextAlignment = TextAlignment.Left,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                };
                Y2Kable.Themes.ThemeSurfaces.SetIsFavorite(cell, program.IsAvailable && _episodeFavorites.Contains(program.ShowName, program.Title));
                var clickableProgramChannelIndex = channelIndex;
                var clickableProgramIndex = index;
                cell.MouseLeftButtonDown += (_, e) =>
                {
                    if (_mouseRemoteEnabled) return;
                    _guideChannelIndex = clickableProgramChannelIndex;
                    _guideProgramIndex = clickableProgramIndex;
                    _guideChannelFocused = false;
                    UpdateGuideSelection();
                    ResetGuideInactivityTimer();
                    e.Handled = true;
                };
                Grid.SetColumn(cell, column);
                programGrid.Children.Add(cell);
                _guideCells.Add(new GuideCellVisual(cell, channelIndex, index));
                cursor = clippedStop;
            }
            if (cursor < _guideWindowStop)
            {
                programGrid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength((_guideWindowStop - cursor).TotalMinutes, GridUnitType.Star)
                });
            }
        }

        for (var row = visibleChannelCount; row < guideRowCount; row++)
        {
            var blankChannel = new Border
            {
                Background = (Brush)FindResource("SilverBrush"),
                BorderBrush = Brushes.Black,
                BorderThickness = new Thickness(0, 0, 1, 1)
            };
            Grid.SetRow(blankChannel, row);
            GuideRowsPanel.Children.Add(blankChannel);
            var blankSchedule = new Border
            {
                Background = (Brush)FindResource("GunmetalBrush"),
                BorderBrush = new SolidColorBrush(Color.FromRgb(126, 132, 137)),
                BorderThickness = new Thickness(1)
            };
            Grid.SetRow(blankSchedule, row);
            Grid.SetColumn(blankSchedule, 1);
            GuideRowsPanel.Children.Add(blankSchedule);
        }
        RefreshViewerTheme();
    }

    private void ClampGuideVisibleWindow()
    {
        const int visibleRows = GuideVisibleRowCount;
        var maximumStart = Math.Max(0, _guideChannels.Count - visibleRows);
        _guideVisibleChannelStart = Math.Clamp(_guideVisibleChannelStart, 0, maximumStart);
        if (_guideChannelIndex < _guideVisibleChannelStart)
            _guideVisibleChannelStart = _guideChannelIndex;
        else if (_guideChannelIndex >= _guideVisibleChannelStart + visibleRows)
            _guideVisibleChannelStart = _guideChannelIndex - visibleRows + 1;
        _guideVisibleChannelStart = Math.Clamp(_guideVisibleChannelStart, 0, maximumStart);
    }

    private void MoveGuideSelection(Key key)
    {
        if (_guideChannels.Count == 0 || _guidePageLoading) return;
        ResetGuideInactivityTimer();

        if (_guideChannelFocused)
        {
            if (key == Key.Left)
            {
                HideGuide();
                return;
            }
            if (key == Key.Right)
            {
                _guideChannelFocused = false;
                UpdateGuideSelection();
                return;
            }
            if (key is Key.Up or Key.Down)
            {
                _guideChannelIndex = (_guideChannelIndex + (key == Key.Up ? -1 : 1) + _guideChannels.Count) % _guideChannels.Count;
                _guideProgramIndex = FindProgramAt(_guideChannels[_guideChannelIndex], _guideWindowStart);
                PreviewGuideChannel();
                UpdateGuideSelection();
            }
            return;
        }

        var selected = SelectedGuideProgram();
        var anchor = selected is null ? _guideWindowStart : GuideBrowsing.VisibleAnchor(selected.Start, selected.Stop, _guideWindowStart, _guideWindowStop);
        if (key is Key.Up or Key.Down)
        {
            _guideChannelIndex = (_guideChannelIndex + (key == Key.Up ? -1 : 1) + _guideChannels.Count) % _guideChannels.Count;
            _guideProgramIndex = FindProgramAt(_guideChannels[_guideChannelIndex], anchor);
        }
        else
        {
            var programs = _guideChannels[_guideChannelIndex].Programs;
            if (key == Key.Left && _guideProgramIndex == 0)
            {
                if (_guideWindowStart > GuideBrowsing.Round(_guideData.PlaybackNow))
                {
                    var target = selected is not null && selected.Start < _guideWindowStart ? selected.Start.AddTicks(-1) : _guideWindowStart.AddTicks(-1);
                    PageGuide(false, target);
                    return;
                }
                _guideChannelFocused = true;
                PreviewGuideChannel();
                UpdateGuideSelection();
                return;
            }
            if (key == Key.Right && _guideProgramIndex >= programs.Count - 1)
            {
                var target = selected is not null && selected.Stop > _guideWindowStop ? selected.Stop : _guideWindowStop;
                PageGuide(true, target);
                return;
            }
            var direction = key == Key.Left ? -1 : 1;
            _guideProgramIndex = Math.Clamp(_guideProgramIndex + direction, 0, Math.Max(0, programs.Count - 1));
        }
        UpdateGuideSelection();
    }

    private void AcceptGuideChannel()
    {
        var selected = _guideChannels.ElementAtOrDefault(_guideChannelIndex);
        if (selected is null) return;
        // Select the live channel, regardless of which time slot is highlighted.
        var index = Array.FindIndex(Channels, channel => channel.Id == selected.Id);
        if (index < 0) return;
        var alreadyPreviewing = index == _channelIndex && !_onDemandPlaying;
        HideGuide();
        if (!alreadyPreviewing)
            PlayChannel(index, showBanner: false, skipPixelation: true);
    }

    private void PreviewGuideChannel()
    {
        if (_guideChannelIndex != _channelIndex)
            PlayChannel(_guideChannelIndex, showBanner: false, skipPixelation: true);
    }

    private void UpdateGuideSelection()
    {
        if (_guideChannels.Count == 0) return;
        var previousVisibleStart = _guideVisibleChannelStart;
        ClampGuideVisibleWindow();
        if (previousVisibleStart != _guideVisibleChannelStart)
            BuildGuideRows();

        foreach (var cell in _guideChannelCells)
            cell.Border.Background = _guideChannelFocused && cell.ChannelIndex == _guideChannelIndex
                ? (Brush)FindResource("GuideSelectionBrush")
                : (Brush)FindResource("SilverBrush");

        foreach (var channelCell in _guideChannelCells)
            Y2Kable.Themes.ThemeSurfaces.SetActiveChannel(channelCell.Border, channelCell.ChannelIndex == _guideChannelIndex);

        foreach (var cell in _guideCells)
        {
            var scheduledProgram = _guideChannels[cell.ChannelIndex].Programs[cell.ProgramIndex];
            var isSelected = !_guideChannelFocused &&
                             cell.ChannelIndex == _guideChannelIndex && cell.ProgramIndex == _guideProgramIndex;
            cell.Border.Background = isSelected
                ? (Brush)FindResource("GuideSelectionBrush")
                : BrushFor(scheduledProgram.Category);
            if (cell.Border.Child is TextBlock text)
                text.Foreground = isSelected
                    ? Brushes.Black
                    : Brushes.White;
        }

        var channel = _guideChannels[_guideChannelIndex];
        var program = SelectedGuideProgram();
        if (program is null) return;
        GuideSelectedShowText.Text = program.DisplayTitle;
        GuideSelectedChannelNumberText.Text = channel.Number;
        GuideSelectedChannelNameText.Text = channel.Name.ToUpperInvariant();
        GuideSelectedTimeText.Text = program.IsAvailable ? $"{(program.AirtimeStart ?? program.Start).LocalDateTime:ddd M/d · h:mm tt} – {program.Stop.LocalDateTime:h:mm tt}" : "";
        GuideSelectedEpisodeText.Text = program.DisplayEpisodeTitle;
        GuideSelectedEpisodeCodeText.Text = program.IsAvailable ? program.EpisodeCode : string.Empty;
        GuideSelectedDescriptionText.Text = program.Description ?? string.Empty;
        UpdateGuideFavoriteStar();
        RefreshViewerTheme();
    }

    private GuideProgram? SelectedGuideProgram()
    {
        if (_guideChannels.Count == 0) return null;
        var programs = _guideChannels[_guideChannelIndex].Programs;
        return programs.Count == 0 ? null : programs[Math.Clamp(_guideProgramIndex, 0, programs.Count - 1)];
    }

    private static int FindProgramAt(GuideChannel channel, DateTimeOffset time)
    {
        for (var i = 0; i < channel.Programs.Count; i++)
            if (channel.Programs[i].Start <= time && channel.Programs[i].Stop > time) return i;
        if (channel.Programs.Count == 0) return 0;
        return channel.Programs
            .Select((program, index) => (index, distance: Math.Abs((program.Start - time).TotalSeconds)))
            .MinBy(item => item.distance).index;
    }

    private Brush BrushFor(GuideCategory category) => category switch
    {
        GuideCategory.Sports => (Brush)FindResource("GuideSportsBrush"),
        GuideCategory.Kids => (Brush)FindResource("GuideKidsBrush"),
        GuideCategory.Movie => (Brush)FindResource("GuideMovieBrush"),
        _ => (Brush)FindResource("GuideTelevisionBrush")
    };

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (IsOnDemandVisible && !_mouseRemoteEnabled && OnDemandListView.IsMouseOver)
        {
            if (e.Delta != 0) MoveOnDemandSelection(e.Delta > 0 ? -1 : 1);
            e.Handled = true;
            return;
        }
        e.Handled = ProcessMouseWheel(e.Delta);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;


        if (IsOnDemandVisible && OnDemandSearchBox.IsMouseOver) return;
        if (IsOnDemandSearchEditing)
        {
            EndOnDemandSearchEditing();
            if (_mouseRemoteEnabled) { _suppressLeftClick = e.ChangedButton == MouseButton.Left; _suppressRightClick = e.ChangedButton == MouseButton.Right; e.Handled = true; return; }
        }
        if (ReferenceEquals(sender, VideoInputSurface)) VideoInputSurface.Focus();
        e.Handled = ProcessMouseButtonDown(e.ChangedButton);
    }

    private bool ProcessMouseButtonDown(MouseButton button)
    {
        if (_screenFitDialog is not null) return false;
        if (!_playbackReady) return false;
        if (_fakePowerOff || _bedtimeBlocked) return true;
        if (button == MouseButton.Middle)
        {
            _middleMouseDown = true;
            _middleMouseHoldTriggered = false;
            _middleMouseHoldTimer.Stop();
            _middleMouseHoldTimer.Start();
            return true;
        }

        if (!_mouseRemoteEnabled) return false;

        if (_mouseChordActive && button is (MouseButton.Left or MouseButton.Right)) return true;
        if (button == MouseButton.Left)
        {
            _leftMouseDown = true;
            _leftMouseHoldTriggered = false;
            if (GuideOverlay.Visibility == Visibility.Visible || IsOnDemandVisible)
            {
                _leftMouseHoldTimer.Stop();
                _leftMouseHoldTimer.Start();
            }
        }
        else if (button == MouseButton.Right)
        {
            _rightMouseDown = true;
            _rightMouseHoldTriggered = false;
            if (GuideOverlay.Visibility == Visibility.Visible || IsOnDemandVisible)
            {
                _rightMouseHoldTimer.Stop();
                _rightMouseHoldTimer.Start();
            }
        }

        if (_leftMouseDown && _rightMouseDown && !_mouseChordActive)
            BeginMouseChord();

        return button is MouseButton.Left or MouseButton.Right;
    }

    private void Window_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = ProcessMouseButtonUp(e.ChangedButton);
    }

    private bool ProcessMouseButtonUp(MouseButton button)
    {
        if (_screenFitDialog is not null) return false;
        if (!_playbackReady) return false;
        if (_fakePowerOff || _bedtimeBlocked) return true;
        if (button == MouseButton.Middle)
        {
            _middleMouseDown = false;
            _middleMouseHoldTimer.Stop();
            if (_mouseRemoteEnabled && !_middleMouseHoldTriggered &&
                GuideOverlay.Visibility == Visibility.Visible)
                ToggleGuideOptionsFocus();
            if (_mouseRemoteEnabled)
            {
                Cursor = Cursors.None;
                Mouse.OverrideCursor = Cursors.None;
            }
            return true;
        }

        if (!_mouseRemoteEnabled) return false;

        // Consume the first release once. Suppression stays latched for the other button.
        if (_mouseChordActive && _mouseChordStage==0 && button is (MouseButton.Left or MouseButton.Right))
        {
            var origin=_mouseChordOrigin;
            CancelMouseChord();
            if (origin==MouseChordOrigin.Guide && GuideOverlay.Visibility==Visibility.Visible)
                AcceptGuideChannel();
            else if (origin is MouseChordOrigin.CleanVideo or MouseChordOrigin.Info && !IsOnDemandVisible)
                _=ShowGuideAsync();
        }
        if (button == MouseButton.Left)
        {
            _leftMouseDown = false;
            _leftMouseHoldTimer.Stop();
            if (_mouseChordActive || _suppressLeftClick)
            {
                _suppressLeftClick = false;
                CancelMouseChord();
            }
            else if (!_leftMouseHoldTriggered)
            {
                HandleShortMouseClick(isLeft: true);
            }
        }
        else if (button == MouseButton.Right)
        {
            _rightMouseDown = false;
            _rightMouseHoldTimer.Stop();
            if (_mouseChordActive || _suppressRightClick)
            {
                _suppressRightClick = false;
                CancelMouseChord();
            }
            else if (!_rightMouseHoldTriggered)
            {
                HandleShortMouseClick(isLeft: false);
            }
        }

        return button is MouseButton.Left or MouseButton.Right;
    }

    private bool ProcessMouseWheel(int delta)
    {
        if (_screenFitDialog is not null) return false;
        if (_fakePowerOff || _bedtimeBlocked) return true;
        if (!_mouseRemoteEnabled) return false;
        var direction = Math.Sign(delta);
        if (direction == 0) return true;

        if (IsOnDemandVisible)
        {
            MoveOnDemandSelection(direction > 0 ? -1 : 1);
            return true;
        }

        if (GuideOverlay.Visibility == Visibility.Visible && _guideOptionsFocused)
        {
            MoveGuideOptionSelection(direction > 0 ? -1 : 1);
            return true;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastWheelInputUtc).TotalMilliseconds > 650 || direction != _wheelDirection)
        {
            _wheelDeltaAccumulator = 0;
            _wheelGestureArmed = false;
            _wheelDirection = direction;
        }

        _lastWheelInputUtc = now;
        _wheelDeltaAccumulator += delta;
        const int wheelDetent = 120;
        while (Math.Abs(_wheelDeltaAccumulator) >= wheelDetent)
        {
            _wheelDeltaAccumulator -= direction * wheelDetent;
            if (!_wheelGestureArmed)
            {
                _wheelGestureArmed = true;
                continue;
            }
            ChangeVolume(direction);
        }
        return true;
    }

    private void ResetGuideInactivityTimer()
    {
        if (_fakePowerOff || _bedtimeBlocked || GuideOverlay.Visibility != Visibility.Visible) return;
        _guideInactivityTimer.Stop();
        _guideInactivityTimer.Start();
    }

    private void DismissGuideForInactivity()
    {
        _guideInactivityTimer.Stop();
        if (GuideOverlay.Visibility != Visibility.Visible) return;
        var returnChannel = _guideEntryChannelIndex;
        HideGuide();
        if (returnChannel != _channelIndex)
            PlayChannel(returnChannel, showBanner: false);
    }

    private bool IsMouseInputForY2Kable(NativePoint point)
    {
        if (_windowHandle == IntPtr.Zero || !GetWindowRect(_windowHandle, out var bounds)) return false;
        return IsPlaybackWindowActive() &&
               point.X >= bounds.Left && point.X < bounds.Right &&
               point.Y >= bounds.Top && point.Y < bounds.Bottom;
    }

    private void BeginMouseChord()
    {
        _leftMouseHoldTimer.Stop();
        _rightMouseHoldTimer.Stop();
        _mouseChordActive = true;
        _suppressLeftClick = true;
        _suppressRightClick = true;
        _mouseChordStage = 0;
        _mouseChordOrigin = IsOnDemandVisible
            ? MouseChordOrigin.OnDemand
            : GuideOverlay.Visibility == Visibility.Visible
                ? MouseChordOrigin.Guide
                : ChannelBanner.Visibility == Visibility.Visible
                    ? MouseChordOrigin.Info
                    : MouseChordOrigin.CleanVideo;
        _bothMouseHoldTimer.Stop();
        _bothMouseHoldTimer.Start();
    }

    private async Task HandleMouseChordTickAsync()
    {
        _bothMouseHoldTimer.Stop();
        if (!_mouseChordActive || !_leftMouseDown || !_rightMouseDown) return;

        if (_mouseChordOrigin == MouseChordOrigin.OnDemand)
        {
            ExitOnDemand();
            _mouseChordActive = false;
            return;
        }

        if (_mouseChordOrigin == MouseChordOrigin.CleanVideo && _mouseChordStage == 0)
        {
            _mouseChordStage = 1;
            _channelBannerTimer.Stop();
            ChannelBanner.Visibility = Visibility.Visible;
            _channelBannerTimer.Interval = TimeSpan.FromSeconds(5);
            _channelBannerTimer.Start();
            _bothMouseHoldTimer.Start();
            return;
        }

        if (_mouseChordOrigin == MouseChordOrigin.CleanVideo)
        {
            await ShowGuideAsync();
        }
        else if (_mouseChordOrigin == MouseChordOrigin.Guide)
        {
            DismissGuideForInactivity();
        }
        else
        {
            _channelBannerTimer.Stop();
            ChannelBanner.Visibility = Visibility.Collapsed;
        }

        _mouseChordActive = false;
    }

    private void CancelMouseChord()
    {
        _bothMouseHoldTimer.Stop();
        _mouseChordActive = false;
        _mouseChordStage = 0;
    }

    private void HandleSingleMouseHold(bool isLeft)
    {
        var timer = isLeft ? _leftMouseHoldTimer : _rightMouseHoldTimer;
        timer.Stop();
        if (!_mouseRemoteEnabled || _mouseChordActive ||
            (GuideOverlay.Visibility != Visibility.Visible && !IsOnDemandVisible)) return;
        if (isLeft && (!_leftMouseDown || _rightMouseDown)) return;
        if (!isLeft && (!_rightMouseDown || _leftMouseDown)) return;

        if (IsOnDemandVisible)
        {
            if (isLeft) return;
            _rightMouseHoldTriggered = true;
            GoBackOnDemand();
            return;
        }

        if (_guideOptionsFocused)
        {
            if (isLeft) return;
            _rightMouseHoldTriggered = true;
            LeaveGuideOptionsFocus();
            return;
        }

        if (isLeft)
            _leftMouseHoldTriggered = true;
        else
            _rightMouseHoldTriggered = true;
        MoveGuideSelection(isLeft ? Key.Left : Key.Right);
    }

    private void HandleShortMouseClick(bool isLeft)
    {
        if (IsOnDemandVisible)
        {
            if (isLeft)
                ActivateOnDemandSelection();
            else
                GoBackOnDemand();
        }
        else if (GuideOverlay.Visibility == Visibility.Visible && _guideOptionsFocused)
        {
            if (isLeft)
                ActivateGuideOption();
            else
                LeaveGuideOptionsFocus();
        }
        else if (GuideOverlay.Visibility == Visibility.Visible)
            MoveGuideSelection(isLeft ? Key.Up : Key.Down);
        else
            PlayChannel(_channelIndex + (isLeft ? -1 : 1), deferTune: true);
    }

    private void SetMouseRemoteEnabled(bool enabled)
    {
        _mouseRemoteEnabled = enabled;
        if (enabled)
        {
            CaptureRemoteCursor();
            if (GuideOverlay.Visibility == Visibility.Visible)
                UpdateGuideFooterInstructions();
            if (IsOnDemandVisible)
                UpdateOnDemandFooterInstructions();
            return;
        }

        ReleaseRemoteCursor();

        _leftMouseHoldTimer.Stop();
        _rightMouseHoldTimer.Stop();
        CancelMouseChord();
        _leftMouseDown = false;
        _rightMouseDown = false;
        _suppressLeftClick = false;
        _suppressRightClick = false;
        if (GuideOverlay.Visibility == Visibility.Visible)
            UpdateGuideFooterInstructions();
        if (IsOnDemandVisible)
            UpdateOnDemandFooterInstructions();
        if (GetCursorPos(out var point) && IsMouseInputForY2Kable(point))
            ShowCustomCursor(point);
    }

    private void CaptureRemoteCursor()
    {
        if (_screenFitDialog is not null) return;
        _customCursorHideTimer.Stop();
        HideCustomCursor(restoreNativeCursor: false);
        if (!_cursorCaptured)
        {
            GetCursorPos(out _savedCursorPosition);
            _cursorCaptured = true;
            while (ShowCursor(false) >= 0) { }
        }

        Cursor = Cursors.None;
        RootLayout.Cursor = Cursors.None;
        PlayerView.Cursor = Cursors.None;
        GuideOverlay.Cursor = Cursors.None;
        Mouse.OverrideCursor = Cursors.None;
        UpdateRemoteCursorClip();
    }

    private void UpdateRemoteCursorClip()
    {
        if (_screenFitDialog is not null) return;
        if (!_cursorCaptured || _windowHandle == IntPtr.Zero || !GetWindowRect(_windowHandle, out var bounds)) return;
        var centerX = bounds.Left + (bounds.Right - bounds.Left) / 2;
        var centerY = bounds.Top + (bounds.Bottom - bounds.Top) / 2;
        SetCursorPos(centerX, centerY);
        var capturePoint = new NativeRect(centerX, centerY, centerX + 1, centerY + 1);
        ClipCursor(ref capturePoint);
    }

    private void ReleaseRemoteCursor()
    {
        ClipCursor(IntPtr.Zero);
        Cursor = Cursors.Arrow;
        RootLayout.Cursor = Cursors.Arrow;
        PlayerView.Cursor = Cursors.Arrow;
        GuideOverlay.Cursor = Cursors.Arrow;
        VideoInputSurface.Cursor=Cursors.Arrow;
        if(_videoOverlayWindow is {} overlay)overlay.Cursor=Cursors.Arrow;
        Mouse.OverrideCursor = null;
        if (!_cursorCaptured) return;

        while (ShowCursor(true) < 0) { }
        SetCursorPos(_savedCursorPosition.X, _savedCursorPosition.Y);
        _cursorCaptured = false;
    }

    private void ShowCustomCursor(NativePoint screenPoint)
    {
        if (_screenFitDialog is not null) return;
        if ((_fakePowerOff || _bedtimeBlocked) && IsPlaybackWindowActive())
        {
            HideCustomCursor(restoreNativeCursor: false);
            Cursor = Cursors.None;
            Mouse.OverrideCursor = Cursors.None;
            return;
        }
        if (_mouseRemoteEnabled || !IsPlaybackWindowActive())
        {
            HideCustomCursor(restoreNativeCursor: !_mouseRemoteEnabled);
            return;
        }

        Cursor = Cursors.None;
        RootLayout.Cursor = Cursors.None;
        PlayerView.Cursor = Cursors.None;
        GuideOverlay.Cursor = Cursors.None;
        Mouse.OverrideCursor = Cursors.None;

        var screen = new Point(screenPoint.X, screenPoint.Y);
        var playerPoint = VideoInputSurface.PointFromScreen(screen);
        var overPlayer = playerPoint.X >= 0 && playerPoint.Y >= 0 &&
                         playerPoint.X < VideoInputSurface.ActualWidth && playerPoint.Y < VideoInputSurface.ActualHeight && VideoInputSurface.IsVisible;
        if (overPlayer)
        {
            Canvas.SetLeft(VideoCustomCursor, playerPoint.X - 1);
            Canvas.SetTop(VideoCustomCursor, playerPoint.Y - 1);
            VideoCustomCursor.Visibility = Visibility.Visible;
            WindowCustomCursor.Visibility = Visibility.Collapsed;
        }
        else
        {
            var windowPoint = RootLayout.PointFromScreen(screen);
            if (windowPoint.X < 0 || windowPoint.Y < 0 ||
                windowPoint.X >= RootLayout.ActualWidth || windowPoint.Y >= RootLayout.ActualHeight)
            {
                HideCustomCursor(restoreNativeCursor: true);
                return;
            }
            Canvas.SetLeft(WindowCustomCursor, windowPoint.X - 1);
            Canvas.SetTop(WindowCustomCursor, windowPoint.Y - 1);
            WindowCustomCursor.Visibility = Visibility.Visible;
            VideoCustomCursor.Visibility = Visibility.Collapsed;
        }

        _customCursorHideTimer.Stop();
        _customCursorHideTimer.Start();
    }

    private void HideCustomCursor(bool restoreNativeCursor)
    {
        if (_screenFitDialog is not null) { VideoCustomCursor.Visibility=WindowCustomCursor.Visibility=Visibility.Collapsed;Mouse.OverrideCursor=null;Cursor=Cursors.Arrow;return; }
        VideoCustomCursor.Visibility = Visibility.Collapsed;
        WindowCustomCursor.Visibility = Visibility.Collapsed;
        if (!restoreNativeCursor || _mouseRemoteEnabled || ((_fakePowerOff || _bedtimeBlocked) && IsPlaybackWindowActive())) return;
        Cursor = Cursors.Arrow;
        RootLayout.Cursor = Cursors.Arrow;
        PlayerView.Cursor = Cursors.Arrow;
        GuideOverlay.Cursor = Cursors.Arrow;
        VideoInputSurface.Cursor=Cursors.Arrow;
        if(_videoOverlayWindow is {} overlay)overlay.Cursor=Cursors.Arrow;
        Mouse.OverrideCursor = null;
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _restoreWindowStyle = WindowStyle;
            _restoreResizeMode = ResizeMode;
            _restoreWindowState = WindowState;
            _restoreTopmost = Topmost;
            _restoreMinWidth = MinWidth;
            _restoreMinHeight = MinHeight;
            _restoreWindowBounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            MinWidth = MinHeight = 0;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            _fullscreenTaskbar.BeginEntry();
            _isFullscreen = true;
            ApplyFullscreenBounds();
        }
        else
        {
            MarkPlaybackFullscreen(false);
            _isFullscreen = false;
            WindowState = WindowState.Normal;
            MinWidth = _restoreMinWidth;
            MinHeight = _restoreMinHeight;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
            WindowStyle = _restoreWindowStyle;
            ResizeMode = _restoreResizeMode;
            Topmost = _restoreTopmost;
            Left = _restoreWindowBounds.Left;
            Top = _restoreWindowBounds.Top;
            Width = _restoreWindowBounds.Width;
            Height = _restoreWindowBounds.Height;
            WindowState = _restoreWindowState;
            Y2Kable.Layout.LowResolutionWindows.Constrain(this,Y2Kable.Layout.LowResolutionWindows.WorkingArea(this));
            _isFullscreen = false;
        }

        Dispatcher.BeginInvoke(() =>
        {
            ApplyScreenBorder();
            RootLayout.UpdateLayout();
            ApplyFullscreenUiScale();
            if (GuideOverlay.Visibility == Visibility.Visible)
            {
                ConfigureResponsiveGuideLayout();
                BuildGuideRows();
                UpdateGuideSelection();
                PositionPlayerInPreview(GuidePreviewHost);
            }
            else if (IsOnDemandVisible) PositionPlayerInOnDemandPreview();
            if (_mouseRemoteEnabled) UpdateRemoteCursorClip();
        }, DispatcherPriority.Loaded);
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_screenFitDialog is not null) return;
        if (_mouseRemoteEnabled)
        {
            Cursor = Cursors.None;
            Mouse.OverrideCursor = Cursors.None;
            HideCustomCursor(restoreNativeCursor: false);
            return;
        }
        if (GetCursorPos(out var point)) ShowCustomCursor(point);
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_customCursorHideTimer is null || _channelDirectoryClosed) return;
        if (_mouseRemoteEnabled) return;
        if (GetCursorPos(out var point)) ShowCustomCursor(point);
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        if (GetCursorPos(out var point) && IsMouseInputForY2Kable(point)) return;
        if (!_mouseRemoteEnabled)
        {
            _customCursorHideTimer.Stop();
            HideCustomCursor(restoreNativeCursor: true);
        }
    }

    private void Window_Activated(object? sender, EventArgs e)
    {
        if (_screenFitDialog is not null) return;
        if (_customCursorHideTimer is null) return;
        if (_mouseRemoteEnabled && !_cursorCaptured) CaptureRemoteCursor();
        Dispatcher.BeginInvoke(FocusPlaybackSurface, DispatcherPriority.Input);
        if (!_mouseRemoteEnabled && GetCursorPos(out var point) && IsMouseInputForY2Kable(point))
            ShowCustomCursor(point);
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_customCursorHideTimer is null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (IsPlaybackWindowActive()) return;
            ResetInactiveInput();
        }, DispatcherPriority.Input);
    }

    private void ResetInactiveInput()
    {
        ClearChannelNumber();
        _shiftTapPending = false;
        _backKeyHoldTimer.Stop();
        _backKeyDown = false;
        if (_mouseRemoteEnabled) { ReleaseRemoteCursor(); return; }
        _customCursorHideTimer.Stop();
        HideCustomCursor(restoreNativeCursor: true);
    }

    private void ChangeVolume(int amount) => SetVolume(_displayVolume + amount);

    private void ToggleVolumeMute()
    {
        if (_fakePowerOff || _bedtimeBlocked) return;
        _volumeMuted = !_volumeMuted;
        ApplyPlaybackAudioState();
        ShowVolumeLevel();
    }

    private void SetVolume(int value)
    {
        if (_fakePowerOff || _bedtimeBlocked) return;
        _displayVolume = Math.Clamp(value, 0, 100);
        _volumeMuted = false;
        ApplyPlaybackAudioState();
        ShowVolumeLevel();
    }

    private void ShowVolumeLevel()
    {
        _=UpdateWeatherSound();
        SaveViewerMemory();
        VolumeLabel.Text = GuideVolumeLabel.Text = OnDemandVolumeLabel.Text = _volumeMuted ? "MUTE" : "VOLUME";
        VolumeNumber.Text = _displayVolume.ToString();
        GuideVolumeNumber.Text = _displayVolume.ToString();
        OnDemandVolumeNumber.Text = _displayVolume.ToString();
        UpdateVolumeBar();
        OnDemandVolumeOverlay.Visibility = Visibility.Collapsed;
        if (IsOnDemandVisible)
        {
            VolumeOverlay.Visibility = Visibility.Collapsed;
            GuideVolumeOverlay.Visibility = Visibility.Collapsed;
            OnDemandVolumeOverlay.Visibility = Visibility.Visible;
        }
        else if (GuideOverlay.Visibility == Visibility.Visible)
        {
            VolumeOverlay.Visibility = Visibility.Collapsed;
            GuideVolumeOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            GuideVolumeOverlay.Visibility = Visibility.Collapsed;
            OnDemandVolumeOverlay.Visibility = Visibility.Collapsed;
            VolumeOverlay.Visibility = Visibility.Visible;
        }
        _volumeOverlayTimer.Stop();
        _volumeOverlayTimer.Start();
    }

    private void VolumeTrack_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVolumeBar();

    private void UpdateVolumeBar()
    {
        var usableWidth = Math.Max(0, VolumeTrack.ActualWidth - VolumeTrack.BorderThickness.Left - VolumeTrack.BorderThickness.Right);
        VolumeFill.Width = usableWidth * _displayVolume / 100d;
        var guideUsableWidth = Math.Max(0, GuideVolumeTrack.ActualWidth - GuideVolumeTrack.BorderThickness.Left - GuideVolumeTrack.BorderThickness.Right);
        GuideVolumeFill.Width = guideUsableWidth * _displayVolume / 100d;
        if (OnDemandVolumeTrack is not null)
            OnDemandVolumeFill.Width = Math.Max(0, OnDemandVolumeTrack.ActualWidth - OnDemandVolumeTrack.BorderThickness.Left - OnDemandVolumeTrack.BorderThickness.Right) * _displayVolume / 100d;
    }

    private async void Window_Closed(object? sender, EventArgs e)
    {
        _clockPanel.Dispose();
        _remoteMapperBridge?.Dispose();
        ClearChannelNumber();
        _channelDirectoryClosed = true;
        HideOnDemandTransport();
        _directTune?.Cancel();
        CancelChannelTune();
        _bannerRequest.Cancel();
        SaveCurrentOnDemandProgress();
        _onDemandProgressTimer.Stop();
        _blockBoundaryTimer.Stop();
        _programRefreshTimer.Stop();
        _familyPolicyTimer.Stop();
        _channelDirectoryHttp.Dispose();
        ReleaseRemoteCursor();
        if (_playbackInitialization is not null)
        {
            try { await _playbackInitialization; } catch { }
        }
        _delayedFeed.CancelTune();
        if (_playbackSwitches is not null) await _playbackSwitches.DisposeAsync();
        PlayerView.MediaPlayer = null;
        await Task.Run(() => { _player?.Dispose(); _libVlc?.Dispose(); });
        _metadata.Dispose();
        _guideData.Dispose();
        await _delayedFeed.DisposeAsync();
        await _directDeparture;
        if (_directPlay is not null) await _directPlay.DisposeAsync();
        _bugHttp.Dispose();
        await ClientRuntime.CloseAsync();
        if(!ClientRuntime.Testing)Application.Current.Shutdown();
    }

    private sealed record ChannelInfo(string Number, string Name, string Id, bool Available = true);
    private sealed record GuideChannelCellVisual(Border Border, int ChannelIndex);
    private sealed record GuideCellVisual(Border Border, int ChannelIndex, int ProgramIndex);
    private enum MouseChordOrigin { CleanVideo, Info, Guide, OnDemand }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint
    {
        public readonly int X;
        public readonly int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeRect
    {
        public readonly int Left;
        public readonly int Top;
        public readonly int Right;
        public readonly int Bottom;

        public NativeRect(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();


    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool show);

    [DllImport("user32.dll")]
    private static extern bool ClipCursor(ref NativeRect bounds);

    [DllImport("user32.dll", EntryPoint = "ClipCursor")]
    private static extern bool ClipCursor(IntPtr bounds);
}
