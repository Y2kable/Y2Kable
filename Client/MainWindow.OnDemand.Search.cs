using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Y2Kable;

public partial class MainWindow
{
    private IReadOnlyList<OnDemandCatalogItem> _onDemandSearchSource = [];
    private bool _resettingOnDemandSearch;
    private bool IsOnDemandSearchEditing => IsOnDemandVisible && OnDemandSearchBox?.IsKeyboardFocusWithin == true;

    private void ResetOnDemandSearch()
    {
        _resettingOnDemandSearch = true;
        try { OnDemandSearchBox.Clear(); _onDemandSearchSource = []; }
        finally { _resettingOnDemandSearch = false; }
    }

    private void OnDemandSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_resettingOnDemandSearch || !IsOnDemandVisible) return;
        if (_onDemandView == OnDemandView.Categories)
            OpenOnDemandCategory(OnDemandCategory.All);
        else
        {
            _onDemandVisibleItems = OnDemandSearch.Filter(_onDemandSearchSource, OnDemandSearchBox.Text);
            _onDemandSelectionIndex = 0;
            BuildOnDemandList();
            UpdateOnDemandItemContext();
        }
        RefreshViewerTheme();
        ResetOnDemandInactivityTimer();
    }

    private void OnDemandSearch_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ResetMapperHeldInput();
        _onDemandInactivityTimer.Stop();
    }

    private void OnDemandSearch_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ResetOnDemandInactivityTimer();

    private void EndOnDemandSearchEditing()
    {
        if (!IsOnDemandSearchEditing) return;
        Keyboard.ClearFocus();
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(OnDemandSearchBox), null);
        Focus();
        ResetMapperHeldInput();
        ResetOnDemandInactivityTimer();
    }
}
