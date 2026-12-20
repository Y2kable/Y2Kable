using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Y2Kable;

public partial class MainWindow
{
    private bool _guideOptionsFocused;
    private int _guideOptionIndex;
    private bool _kidModeEnabled;

    private IReadOnlyList<Border> GuideOptionButtons =>
    [
        OnDemandLaunchButton,
        ResumeOnDemandButton,
        FavoritesOnDemandButton,
        PlayPauseQuickActionButton,
        ReplayTenQuickActionButton,
        LiveQuickActionButton,
        KidModeQuickActionButton
    ];

    private void ToggleGuideOptionsFocus()
    {
        if (GuideOverlay.Visibility != Visibility.Visible) return;
        _guideOptionsFocused = !_guideOptionsFocused;
        if (_guideOptionsFocused)
        {
            _guideOptionIndex = Math.Clamp(_guideOptionIndex, 0, GuideOptionButtons.Count - 1);
            GuideQuickActionsPanel.Visibility = Visibility.Visible;
        }
        UpdateGuideOptionSelection();
        UpdateGuideFooterInstructions();
        ResetGuideInactivityTimer();
    }

    private void LeaveGuideOptionsFocus()
    {
        if (!_guideOptionsFocused) return;
        _guideOptionsFocused = false;
        UpdateGuideOptionSelection();
        ConfigureResponsiveGuideLayout();
        UpdateGuideFooterInstructions();
        ResetGuideInactivityTimer();
    }

    private void MoveGuideOptionSelection(int delta)
    {
        if (!_guideOptionsFocused || GuideOptionButtons.Count == 0) return;
        _guideOptionIndex = (_guideOptionIndex + delta + GuideOptionButtons.Count) % GuideOptionButtons.Count;
        UpdateGuideOptionSelection();
        ResetGuideInactivityTimer();
    }

    private void MoveGuideOptionWithArrow(Key key)
    {
        _guideOptionIndex = RemoteKeyboard.Move(_guideOptionIndex, key,
            [new Point(0, 0), new Point(1, 0), new Point(1, 1), new Point(2, 0),
             new Point(2, 1), new Point(3, 0), new Point(3, 1)]);
        UpdateGuideOptionSelection();
        ResetGuideInactivityTimer();
    }

    private void UpdateGuideOptionSelection()
    {
        var buttons = GuideOptionButtons;
        for (var index = 0; index < buttons.Count; index++)
        {
            var selected = _guideOptionsFocused && index == _guideOptionIndex;
            buttons[index].BorderBrush = selected
                ? (Brush)FindResource("GuideSelectionBrush")
                : new SolidColorBrush(Color.FromRgb(63, 67, 70));
            buttons[index].BorderThickness = new Thickness(selected ? 4 : 2);
        }
    }

    private void UpdateGuideFooterInstructions()
    {
        if (_guideOptionsFocused)
        {
            GuideFooterText.Text = _mouseRemoteEnabled
                ? "QUICK ACTIONS   •   WHEEL: MOVE   •   LEFT CLICK: SELECT   •   RIGHT CLICK: BACK   •   MIDDLE CLICK: RETURN TO GUIDE"
                : "QUICK ACTIONS   •   ARROWS: MOVE   •   ENTER: SELECT   •   Q: RETURN TO GUIDE   •   CLICK ANY BUTTON";
            return;
        }

        GuideFooterText.Text = _mouseRemoteEnabled
            ? "L / R: ROW   •   HOLD: TIME   •   TAP BOTH: GUIDE / TUNE   •   HOLD BOTH: INFO / EXIT   •   MIDDLE: ACTIONS"
            : "TV GUIDE   •   ARROWS: BROWSE   •   ENTER: WATCH   •   X: FAVORITE   •   SPACE: INFO   •   G: CLOSE   •   Q: ACTIONS";
    }

    private void GuideQuickAction_Click(object sender, MouseButtonEventArgs e)
    {
        if (_mouseRemoteEnabled || sender is not Border border) return;
        var index = GuideOptionButtons.ToList().IndexOf(border);
        if (index < 0) return;
        _guideOptionsFocused = true;
        _guideOptionIndex = index;
        UpdateGuideOptionSelection();
        ActivateGuideOption();
        e.Handled = true;
    }

    private void ActivateGuideOption()
    {
        if (!_guideOptionsFocused) return;
        ResetGuideInactivityTimer();
        switch (_guideOptionIndex)
        {
            case 0:
                ShowOnDemand();
                break;
            case 1:
                ResumeLastOnDemand();
                break;
            case 2:
                ShowOnDemand();
                OpenOnDemandCategory(OnDemandCategory.Favorites);
                break;
            case 3:
                ToggleTimeshiftPause();
                break;
            case 4:
                RewindPlayback();
                break;
            case 5:
                ReturnToTimeshiftMarker();
                break;
            case 6:
                _ = ToggleLocalKidModeAsync();
                break;
        }
    }
}
