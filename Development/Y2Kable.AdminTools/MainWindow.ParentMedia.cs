using System.Windows;
namespace Y2Kable.AdminTools;
public partial class MainWindow
{
    private void CheckLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning) return;
        try { new LibraryReviewWindow { Owner = this }.ShowDialog(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Check Library", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void ParentMediaFolder_Click(object sender, RoutedEventArgs e)
    {
        try { new MediaLibraryFolderWindow { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog(); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Media Library Folder",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }
}
