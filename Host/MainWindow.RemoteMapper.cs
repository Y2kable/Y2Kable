using System.Windows;
using System.Windows.Input;
using Y2Kable.RemoteInput;

namespace Y2Kable;

public partial class MainWindow
{
    private PlayerBridge? _remoteMapperBridge;
    private sealed class PlayerKeyInput(Key key, bool repeat, ModifierKeys modifiers)
    {
        public Key Key { get; } = key;
        public bool IsRepeat { get; } = repeat;
        public ModifierKeys Modifiers { get; } = modifiers;
        public bool Handled { get; set; }
    }
    private void InitializeRemoteMapperBridge()
    {
        _remoteMapperBridge = new(this, IsPlaybackWindowActive, ReceiveMapperInput, ResetMapperHeldInput, ActivateForRemote);
        if (_videoOverlayWindow is not null) _remoteMapperBridge.TrackWindow(_videoOverlayWindow);
    }
    private void ResetMapperHeldInput()
    {
        _shiftTapPending = false; _textKeyRepeat = false;
        _backKeyDown = false; _backKeyHoldTriggered = false; _backKeyHoldTimer.Stop();
    }
    private void ReceiveMapperInput(RoutedKey input)
    {
        if (_residentReopening) return;
        if (input.Action == RemoteAction.ForgetSeries)
        { if (!input.Packet.Released && !input.Repeat && !_fakePowerOff && !_bedtimeBlocked) ForgetSelectedSeries(); return; }
        if (_residentHidden)
        {
            if (ResidentRemoteInput.ShouldWake(input))
                ReopenResidentCore(fullscreen:true);
            return;
        }
        if(!_fakePowerOff&&!_bedtimeBlocked&&_auxActive&&_auxInput is 2 or 3&&input.Action==RemoteAction.Crop43){if(_auxInput==2&&!input.Packet.Released&&!input.Repeat)ToggleAuxCrop();return;}
        if(!_fakePowerOff && !_bedtimeBlocked && _auxActive && _auxInput==2 && _discWindow is null && input.Action is {} waitingAction && waitingAction is not (RemoteAction.ChannelUp or RemoteAction.ChannelDown or RemoteAction.Aux or RemoteAction.Power or RemoteAction.Fullscreen))
        { if(!input.Packet.Released&&!input.Repeat&&waitingAction==RemoteAction.Select)LaunchDisc();return; }
        if(!_fakePowerOff && !_bedtimeBlocked && _auxActive && _auxInput==2 && _discWindow is not null && input.Action is {} discAction && discAction is not (RemoteAction.ChannelUp or RemoteAction.ChannelDown or RemoteAction.Aux or RemoteAction.Power or RemoteAction.Fullscreen)){if(!input.Packet.Released&&(!input.Repeat||DiscPlaybackView.Repeats(discAction)))_discWindow.Handle(discAction);return;}
        if(_auxActive && _auxInput==3 && input.Action is {} aux3Action && aux3Action is not (RemoteAction.ChannelUp or RemoteAction.ChannelDown or RemoteAction.Aux or RemoteAction.Power or RemoteAction.Guide or RemoteAction.Back or RemoteAction.LastChannel)){if(!input.Packet.Released)HandleAux3Key(MapperActionKey(aux3Action),input.Repeat);return;}
        if(input.FromRemote && !input.Packet.Released && _auxActive && input.Action != RemoteAction.Aux && (_auxInput!=2 || input.Action is RemoteAction.ChannelUp or RemoteAction.ChannelDown or RemoteAction.Power))
            LeaveAux(resume: input.Action is not (RemoteAction.ChannelUp or RemoteAction.ChannelDown));
        if (input.FromRemote && IsOnDemandSearchEditing) EndOnDemandSearchEditing();
        ResetGuideInactivityTimer(); ResetOnDemandInactivityTimer();
        if (input.FromRemote && (input.Action is RemoteAction.LastChannel or RemoteAction.Back) &&
            (IsOnDemandVisible || _onDemandPlaying))
        {
            if (!input.Packet.Released && !input.Repeat && !_fakePowerOff && !_bedtimeBlocked)
            {
                if (IsOnDemandVisible) GoBackOnDemand();
                else ShowOnDemand();
            }
            return;
        }
        if (input.Action is RemoteAction.Pause or RemoteAction.Rewind or RemoteAction.Live)
        {
            if (input.Packet.Released || input.Repeat || !_playbackReady || _fakePowerOff || _bedtimeBlocked) return;
            _shiftTapPending = false;
            if (input.Action == RemoteAction.Pause) ToggleTimeshiftPause();
            else if (input.Action == RemoteAction.Rewind) RewindPlayback();
            else ReturnToTimeshiftMarker();
            return;
        }
        var key = input.Action is { } action ? MapperActionKey(action) : KeyInterop.KeyFromVirtualKey(input.Packet.Key);
        var modifiers = ModifierKeys.None;
        if (!input.FromRemote)
        {
            if (input.Modifiers.HasFlag(KeyModifiers.Shift)) modifiers |= ModifierKeys.Shift;
            if (input.Modifiers.HasFlag(KeyModifiers.Control)) modifiers |= ModifierKeys.Control;
            if (input.Modifiers.HasFlag(KeyModifiers.Alt)) modifiers |= ModifierKeys.Alt;
            if (input.Modifiers.HasFlag(KeyModifiers.Windows)) modifiers |= ModifierKeys.Windows;
        }
        if (key == Key.None) return;
        // NOLEGACY affects only this process while its playback window is active.
        // Preserve Alt+F4 here; desktop switching and system shortcuts remain Windows' responsibility.
        if (!input.FromRemote && key == Key.F4 && modifiers.HasFlag(ModifierKeys.Alt) && !input.Packet.Released)
        { Close(); return; }
        if (!input.FromRemote && modifiers.HasFlag(ModifierKeys.Windows)) { _shiftTapPending=false; if(!input.Packet.Released)HandleOverlayMonitorShortcut(new PlayerKeyInput(key,input.Repeat,modifiers));return; }
        if (!input.FromRemote && IsOnDemandSearchEditing)
        {
            if (!input.Packet.Released)
            {
                if (key is Key.Escape or Key.Enter) EndOnDemandSearchEditing();
                else OnDemandSearchKeyboard.Apply(OnDemandSearchBox, key, modifiers, WindowsInput.Text(input));
            }
            return;
        }
        var e = new PlayerKeyInput(key, input.Repeat, modifiers);
        if (input.Packet.Released) HandlePlayerKeyUp(e);
        else
        {
            HandlePlayerKeyDown(e);
            if (!input.FromRemote && !e.Handled && !input.Repeat && _playbackReady && !_fakePowerOff && !_bedtimeBlocked &&
                (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0)
            {
                switch (RemoteKeyboard.Symbol(WindowsInput.Text(input)))
                {
                    case PlaybackKeyAction.Pause: _shiftTapPending = false; ToggleTimeshiftPause(); break;
                    case PlaybackKeyAction.Rewind: _shiftTapPending = false; RewindPlayback(); break;
                    case PlaybackKeyAction.Live: _shiftTapPending = false; ReturnToTimeshiftMarker(); break;
                }
            }
        }
    }
    private static Key MapperActionKey(RemoteAction action) => action switch
    {
        RemoteAction.Mute => Key.M, RemoteAction.VolumeUp => Key.VolumeUp, RemoteAction.VolumeDown => Key.VolumeDown,
        RemoteAction.ChannelUp => Key.W, RemoteAction.ChannelDown => Key.S, RemoteAction.LastChannel => Key.L,
        RemoteAction.Guide => Key.G, RemoteAction.Info => Key.Space, RemoteAction.QuickMenu => Key.Q,
        RemoteAction.Favorites => Key.X, RemoteAction.Up => Key.Up, RemoteAction.Down => Key.Down,
        RemoteAction.Left => Key.Left, RemoteAction.Right => Key.Right, RemoteAction.Select => Key.Enter,
        RemoteAction.Back => Key.Back, RemoteAction.Power => Key.P, RemoteAction.Fullscreen => Key.Escape,
        RemoteAction.Crop43 => Key.C, RemoteAction.Aux => Key.A,
        >= RemoteAction.Digit0 and <= RemoteAction.Digit9 => Key.D0 + (action - RemoteAction.Digit0),
        _ => Key.None
    };
}
