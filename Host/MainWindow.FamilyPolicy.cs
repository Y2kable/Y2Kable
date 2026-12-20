using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Y2Kable.AdminTools;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly FamilySettingsStore _familySettingsStore = new();
    private bool _familyPolicyRefreshBusy;
    private bool _bedtimeBlocked;
    private OnDemandCatalogItem? _bedtimeOnDemandItem;
    private long _bedtimeOnDemandPosition;

    private async Task RefreshFamilyPolicyAsync(bool applyChannelFilter = true)
    {
        if (_familyPolicyRefreshBusy || _channelDirectoryClosed) return;
        _familyPolicyRefreshBusy = true;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                var settings = FamilyControlsBackend.Installed().Read().Settings;
                var policy = LocalPolicy(settings);
                var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
                    TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId));
                return (Settings: settings, Policy: policy,
                    Bedtime: policy is not null && FamilySettingsStore.IsWithinBedtime(policy, TimeOnly.FromDateTime(localNow.DateTime)));
            });
            if (_channelDirectoryClosed) return;
            _hostWebRoute=snapshot.Policy?.WebRoute;
            ApplyPcPixelation(snapshot.Policy?.ChannelSettleMilliseconds ?? new Y2Kable.Core.PlaybackSettingsStore().Load().ChannelSettleMilliseconds);
            await ApplyPcPlaybackModeAsync(snapshot.Policy);
            var kidChanged = _kidModeEnabled != (snapshot.Policy?.KidMode == true);
            _kidModeEnabled = snapshot.Policy?.KidMode == true;
            Aux3Runtime.Receiver?.SetKidMode(_kidModeEnabled);EnforceAux3KidMode();
            KidModeQuickActionButton.Opacity = _kidModeEnabled ? 1 : 0.72;
            BedtimeStatusText.Text = snapshot.Policy is null
                ? "No policy is assigned to this PC."
                : $"Viewing resumes at {FamilySettingsStore.ParseTime(snapshot.Policy.End):h:mm tt}.";
            ApplyBedtimeState(snapshot.Bedtime);
            if (kidChanged && applyChannelFilter && _channelDirectoryLoaded) await ApplyKidChannelFilterAsync();
            if(FamilyControlsBackend.Installed() is ServerFamilyControlsBackend live)
            {
                using var process=System.Diagnostics.Process.GetCurrentProcess();
                await live.Report(new(process.Id,process.StartTime.ToUniversalTime(),snapshot.Settings.Revision,_kidModeEnabled,_bedtimeBlocked,_playbackSettings.DirectPlay){WebRoute=Y2Kable.Core.ExternalStreamingSettings.Report(ExternalSettingsPath,_hostWebRoute),AppliedWebOverride=_hostWebRoute,PlaybackMode=_playbackSettings.ResolvedMode,Aux3=Aux3Runtime.Receiver?.Announcement()});
            }
            else await Task.Run(()=>Y2Kable.Server.FamilyPolicyReceipt.Write(_familySettingsStore.FilePath,
                snapshot.Policy?.Id ?? "", snapshot.Settings.Revision, _kidModeEnabled, _bedtimeBlocked));
        }
        catch(Exception ex)
        {
            try { await Task.Run(()=>Y2Kable.Server.FamilyPolicyReceipt.Write(_familySettingsStore.FilePath,
                "local-"+Environment.MachineName,"",_kidModeEnabled,_bedtimeBlocked,"PC Controls could not finish applying: "+ex.Message)); } catch { }
            // Keep the last valid policy. A corrupt or briefly locked file must not silently turn controls off.
        }
        finally { _familyPolicyRefreshBusy = false; }
    }

    private static ClientFamilyPolicy? LocalPolicy(FamilySettings settings) => settings.Clients.FirstOrDefault(client =>
        client.Id.Equals("local-" + Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        ?? settings.Clients.FirstOrDefault(client => client.ComputerName?.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) == true);

    private async Task ToggleLocalKidModeAsync()
    {
        FamilySettings settings;
        try { settings = await Task.Run(()=>FamilyControlsBackend.Installed().Read().Settings); }
        catch (Exception ex) { ShowPolicyNotice("PC Controls unavailable", ex.Message); return; }
        var policy = LocalPolicy(settings) ?? new("local-" + Environment.MachineName, Environment.MachineName, ComputerName: Environment.MachineName);
        var next = !policy.KidMode;
        if (settings.Pin is null)
        {
            ShowPolicyNotice("Set the household PIN first", "Open Admin Tools → PC Controls and set a PIN before enabling Kid Mode.");
            return;
        }
        if (!next)
        {
            var entered = HouseholdPinPrompt.Ask(this, "Leave Kid Mode", "Enter the household PIN to turn off Kid Mode.");
            if (entered is null) return;
            var valid = await Task.Run(() => settings.Pin.Verify(entered));
            if (!valid) { ShowPolicyNotice("Incorrect PIN", "Kid Mode is still on."); return; }
        }
        var clients = settings.Clients.Select(client => client.Id.Equals(policy.Id, StringComparison.OrdinalIgnoreCase)
            ? client with { KidMode = next } : client).ToList();
        if (!clients.Any(client => client.Id.Equals(policy.Id, StringComparison.OrdinalIgnoreCase))) clients.Add(policy with { KidMode = next });
        try
        {
            await Task.Run(() => FamilyControlsBackend.Installed().Save(settings with { Clients = clients }, settings.Revision));
            await RefreshFamilyPolicyAsync();
        }
        catch (Exception ex) { ShowPolicyNotice("Kid Mode was not changed", ex.Message); }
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
            if (_bedtimeOnDemandItem is { } item && System.IO.File.Exists(item.Path))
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
