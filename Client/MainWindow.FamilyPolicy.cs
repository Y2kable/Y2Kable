using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Y2Kable.AdminTools;

namespace Y2Kable;

public partial class MainWindow
{
    private bool _familyPolicyRefreshBusy;
    private bool _connectionLost, _localResetBusy;
    private bool _bedtimeBlocked;
    private OnDemandCatalogItem? _bedtimeOnDemandItem;
    private long _bedtimeOnDemandPosition;
    private async Task RefreshFamilyPolicyAsync(bool applyChannelFilter = true)
    {
        if(_familyPolicyRefreshBusy||_localResetBusy||_channelDirectoryClosed)return;
        _familyPolicyRefreshBusy=true;
        try {
            ClientRuntime.PlaybackState=_residentHidden?"idle":_bedtimeBlocked?"blocked":_onDemandPlaying?"on-demand":_player.State==LibVLCSharp.Shared.VLCState.Paused?"paused":"live";
            var policy=await ClientRuntime.HeartbeatAsync();
            ApplyPcPixelation(ClientRuntime.Playback.ChannelSettleMilliseconds);
            await ApplyPcPlaybackModeAsync(ClientRuntime.Playback.DirectPlay);
            var changed=_kidModeEnabled!=policy.KidMode;
            _kidModeEnabled=policy.KidMode;
            Aux3Runtime.Receiver?.SetKidMode(_kidModeEnabled);EnforceAux3KidMode();
            KidModeQuickActionButton.Opacity=_kidModeEnabled?1:0.72;

            EnforceCachedPolicy();
            if(changed&&applyChannelFilter&&_channelDirectoryLoaded)await ApplyKidChannelFilterAsync();
            ClientRuntime.AppliedRevision=policy.Revision;
        }catch {
            EnforceCachedPolicy();
            if(DateTimeOffset.UtcNow-ClientRuntime.LastPolicyAt>TimeSpan.FromSeconds(45))
                try{await ClientRuntime.ReconnectAsync();}catch{}
        }finally{_familyPolicyRefreshBusy=false;}
    }
    private void EnforceCachedPolicy()
    {
        if(!_playbackReady||_channelDirectoryClosed)return;
        var p=ClientRuntime.Policy;
        var lost=p is null||DateTimeOffset.UtcNow-ClientRuntime.LastPolicyAt>TimeSpan.FromSeconds(45);
        _connectionLost=lost;
        LocalResetButton.Visibility=lost?Visibility.Visible:Visibility.Collapsed;
        bool bedtime=false;
        if(p is not null && p.Bedtime){
            var now=TimeZoneInfo.ConvertTime(p.ServerTime+(DateTimeOffset.UtcNow-ClientRuntime.LastPolicyAt),TimeZoneInfo.FindSystemTimeZoneById(p.TimeZoneId));
            bedtime=FamilySettingsStore.IsWithinBedtime(new(p.ProfileId,p.Name,Bedtime:true,Start:p.Start,End:p.End),TimeOnly.FromDateTime(now.DateTime));
        }
        BedtimeHeading.Text=lost?"SERVER DISCONNECTED":"BEDTIME";
        BedtimeStatusText.Text=lost?"Reconnecting automatically. Press Enter to open Settings.":$"Viewing resumes at {p?.End}.";
        ApplyBedtimeState(bedtime || lost && !(_auxActive && _auxInput==3));
    }
    private async Task ResetLocalConnectionAsync()
    {
        if(_localResetBusy||!_connectionLost)return;
        _localResetBusy=true;LocalResetButton.IsEnabled=false;
        BedtimeStatusText.Text="Resetting this PC's connection. Your settings are saved…";
        try
        {
            while(_familyPolicyRefreshBusy && !_channelDirectoryClosed)await Task.Delay(100);
            if(_channelDirectoryClosed)return;
            ApplyBedtimeState(true);
            StopPlayback();await _directDeparture;await StopPlaybackAsync();
            await ClientRuntime.ReconnectAsync();
            EnforceCachedPolicy();
        }
        catch(Exception ex){BedtimeStatusText.Text="Settings kept. "+ex.Message+" Open Settings to retry.";}
        finally{_localResetBusy=false;LocalResetButton.IsEnabled=true;}
    }
    private void LocalReset_Click(object sender,RoutedEventArgs e)=>OpenLocalSettings();

    private Task ToggleLocalKidModeAsync()
    {
        ShowPolicyNotice("PC Controls", "Change this PC's Kid Mode in the server portal under PC Controls. This client cannot change the household's saved rules.");
        return Task.CompletedTask;
    }

    private void ApplyBedtimeState(bool blocked)
    {
        if (blocked == _bedtimeBlocked) return;
        _bedtimeBlocked = blocked;
        if (blocked && _auxActive) { LeaveAux(resume:false); ActivateForRemote(); }
        if (blocked)
        {
            _bedtimeOnDemandItem = _onDemandPlaying ? _currentOnDemandItem : null;
            _bedtimeOnDemandPosition = _onDemandPlaying ? Math.Max(0, _player.Time) : 0;
            SaveCurrentOnDemandProgress();
            StopPlayback();
            _player.Mute = true;
            PlayerView.Visibility = Visibility.Hidden;
            ChannelBanner.Visibility = GuideOverlay.Visibility = OnDemandOverlay.Visibility = Visibility.Collapsed;
            _guideInactivityTimer.Stop(); _onDemandInactivityTimer.Stop(); _channelBannerTimer.Stop();
            BedtimeOverlay.Visibility = Visibility.Visible;
            HideCustomCursor(restoreNativeCursor: false);
            Mouse.OverrideCursor = Cursors.None;
        }
        else
        {
            BedtimeOverlay.Visibility = Visibility.Collapsed;
            PlayerView.Visibility = Visibility.Visible;
            ApplyPlaybackAudioState();
            Mouse.OverrideCursor = null;
            if (_bedtimeOnDemandItem is { } item && ClientRuntime.IsMediaId(item.Path))
                StartOnDemandPlayback(item, _bedtimeOnDemandPosition);
            else if (Channels.Length > 0)
                PlayChannel(_channelIndex, showBanner: true);
            _bedtimeOnDemandItem = null;
            _bedtimeOnDemandPosition = 0;
        }
    }

    private static void ShowPolicyNotice(string title, string message) => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    private sealed class HouseholdPinPrompt : Window
    {
        private readonly PasswordBox _pin = new() { FontSize = 25, MaxLength = 8, HorizontalContentAlignment = HorizontalAlignment.Center };
        private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(5) };
        private HouseholdPinPrompt(Window owner, string title, string instruction)
        {
            Owner = owner; Title = title; Width = 460; Height = 245; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = new SolidColorBrush(Color.FromRgb(52, 58, 64));
            var ok = new Button { Content = "ENTER", Width = 120, Height = 38, IsDefault = true, Margin = new Thickness(8) };
            var cancel = new Button { Content = "CANCEL", Width = 120, Height = 38, IsCancel = true, Margin = new Thickness(8) };
            ok.Click += (_, _) => { if (HouseholdPin.IsValid(_pin.Password)) DialogResult = true; };
            _idleTimer.Tick += (_, _) =>
            {
                _idleTimer.Stop();
                if (IsVisible) DialogResult = false;
            };
            PreviewKeyDown += (_, _) =>
            {
                _idleTimer.Stop();
                _idleTimer.Start();
            };
            Closed += (_, _) => _idleTimer.Stop();
            Content = new StackPanel { Margin = new Thickness(28), Children =
            {
                new OverflowTextBlock { Text = instruction, Foreground = Brushes.White, FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,16) },
                _pin,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,12,0,0), Children = { cancel, ok } }
            }};
            Loaded += (_, _) =>
            {
                _pin.Focus();
                _idleTimer.Start();
            };
        }
        internal static string? Ask(Window owner, string title, string instruction)
        {
            var prompt = new HouseholdPinPrompt(owner, title, instruction);
            if(owner is MainWindow viewer)viewer.AttachViewerTheme(prompt);
            return prompt.ShowDialog() == true ? prompt._pin.Password : null;
        }
    }
}
