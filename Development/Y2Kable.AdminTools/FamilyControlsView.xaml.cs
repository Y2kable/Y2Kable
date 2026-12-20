using System.Windows;
using System.Windows.Controls;

namespace Y2Kable.AdminTools;

public partial class FamilyControlsView : UserControl
{
    public FamilyControlsModel Model { get; }
    private readonly System.Windows.Threading.DispatcherTimer _timer=new(){Interval=TimeSpan.FromSeconds(5)};
    public FamilyControlsView() : this(FamilyControlsBackend.Installed()) { }
    public FamilyControlsView(FamilySettingsStore store)
        :this(new LocalFamilyControlsBackend(store)) { }
    public FamilyControlsView(IFamilyControlsBackend backend)
    {
        InitializeComponent(); Model = new(backend,load:!backend.IsLive); DataContext = Model;
        _timer.Tick+=async (_,_)=>await Model.RefreshConnectionsAsync();
        IsVisibleChanged+=async (_,_)=>{if(IsVisible){using var activity = (Window.GetWindow(this) as MainWindow)?.TrackActivity();_timer.Start();await Model.RefreshConnectionsAsync();}else _timer.Stop();};
        Unloaded+=(_,_)=>_timer.Stop();
    }
    private void Save_Click(object sender, RoutedEventArgs e)
    { try { Model.Save(); } catch (Exception ex) { Model.Status = "Not saved: " + ex.Message; } }
    private void AddProfile_Click(object sender, RoutedEventArgs e) => Model.AddProfile();
    private void RemoveProfile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FamilyClientRow row) return;
        if (!row.CanRemove) { Model.Status = "The Server PC profile cannot be removed."; return; }
        if (MessageBox.Show(Window.GetWindow(this), $"Remove the settings profile for {row.Name}? This does not remove software or media from that PC.",
            "Remove PC profile", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) Model.Remove(row);
    }
    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (Model.HasUnsavedChanges && MessageBox.Show(Window.GetWindow(this), "Discard unsaved PC control changes and reload?", "Reload settings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Model.Reload();
    }
    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new HouseholdPinWindow(Model) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }
}
