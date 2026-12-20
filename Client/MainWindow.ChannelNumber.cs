using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly ChannelNumberEntry _numberEntry = new();
    private readonly Stopwatch _numberClock = Stopwatch.StartNew();
    private DispatcherTimer? _numberTimer;
    private long _numberHideAt;

    private bool HandleChannelNumber(PlayerKeyInput e)
    {
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox) return false;
        var digit = e.Key is >= Key.D0 and <= Key.D9 ? (int)e.Key - (int)Key.D0
            : e.Key is >= Key.NumPad0 and <= Key.NumPad9 ? (int)e.Key - (int)Key.NumPad0 : -1;
        if (digit < 0)
        {
            if (_numberEntry.Pending && e.Key == Key.Enter)
            { if (!e.IsRepeat) CommitChannelNumber(); e.Handled = true; return true; }
            if (e.Key is not (Key.LeftShift or Key.RightShift)) ClearChannelNumber();
            return false;
        }
        e.Handled = true;
        if (e.IsRepeat) return true;
        var width = Math.Max(2, Channels.Select(c => c.Number.Length).DefaultIfEmpty(2).Max());
        var commit = _numberEntry.Add(digit, width, _numberClock.ElapsedMilliseconds);
        ChannelEntryNumber.Text = _numberEntry.Digits;
        ChannelEntryNumber.Foreground = Brushes.White;
        ChannelEntryCaret.Visibility = Visibility.Visible;
        ChannelEntryCaret.Opacity = 1;
        ChannelEntryOverlay.Visibility = Visibility.Visible;
        ChannelEntryPopup.HorizontalOffset = Math.Max(0, RootLayout.ActualWidth - (ChannelEntryOverlay.Width + 24) * OverlayScale);
        TvUiScale.SetScale(ChannelEntryOverlay, OverlayScale);
        ChannelEntryPopup.VerticalOffset = 24 * OverlayScale;
        ChannelEntryPopup.IsOpen = true;
        _numberTimer ??= NewNumberTimer();
        _numberTimer.Start();
        if (commit) CommitChannelNumber();
        return true;
    }

    private DispatcherTimer NewNumberTimer()
    {
        LocationChanged += UpdateChannelNumberPlacement;
        RootLayout.SizeChanged += UpdateChannelNumberPlacement;
        StateChanged += UpdateChannelNumberPlacement;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(75) };
        timer.Tick += (_, _) =>
        {
            if (_channelDirectoryClosed || _fakePowerOff || _bedtimeBlocked) { ClearChannelNumber(); return; }
            var now = _numberClock.ElapsedMilliseconds;
            if (_numberEntry.Due(now)) CommitChannelNumber();
            if (_numberEntry.Pending) ChannelEntryCaret.Opacity = _numberEntry.CaretVisible(now) ? 1 : 0;
            else if (now >= _numberHideAt) ClearChannelNumber();
        };
        return timer;
    }

    private void UpdateChannelNumberPlacement(object? sender, EventArgs e)
    {
        if (!ChannelEntryPopup.IsOpen) return;
        if (WindowState == WindowState.Minimized || !IsVisible) { ClearChannelNumber(); return; }
        TvUiScale.SetScale(ChannelEntryOverlay, OverlayScale);
        ChannelEntryPopup.VerticalOffset = 24 * OverlayScale;
        var left = Math.Max(0, RootLayout.ActualWidth - (ChannelEntryOverlay.Width + 24) * OverlayScale);
        // WPF popups do not automatically follow their owner's screen-location changes.
        // Invalidating the offset makes WPF reposition it using the current target/DPI.
        ChannelEntryPopup.HorizontalOffset = left + 0.01;
        ChannelEntryPopup.HorizontalOffset = left;
    }

    private void CommitChannelNumber()
    {
        if (!_numberEntry.Pending) return;
        var text = _numberEntry.Digits;
        _numberEntry.Confirm();
        ChannelEntryCaret.Visibility = Visibility.Collapsed;
        _numberHideAt = _numberClock.ElapsedMilliseconds + ChannelNumberEntry.ConfirmationMs;
        var index = int.TryParse(text, out var number)
            ? Array.FindIndex(Channels, c => int.TryParse(c.Number, out var n) && n == number) : -1;
        if (index < 0)
        {
            ChannelEntryNumber.Text = "—";
            ChannelEntryNumber.Foreground = Brushes.White;
            return; // Invalid/filtered channel never interrupts the current video.
        }
        if (IsOnDemandVisible) { _onDemandEntryChannelIndex = _channelIndex; ExitOnDemand(); }
        if (GuideOverlay.Visibility == Visibility.Visible) HideGuide();
        PlayChannel(index, showBanner: false, skipPixelation: true);
        ChannelEntryNumber.Text = number.ToString();
        ChannelEntryNumber.Foreground = new SolidColorBrush(Color.FromRgb(247, 242, 153));
    }

    private void ClearChannelNumber()
    {
        _numberTimer?.Stop(); _numberEntry.Clear();
        ChannelEntryPopup.IsOpen = false;
        ChannelEntryOverlay.Visibility = Visibility.Collapsed;
    }
}
