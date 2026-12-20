using System.Windows;

namespace Y2Kable.AdminTools;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        CompactWindowLayout.WatchDialogs();
        if (e.Args.FirstOrDefault() == "--media-library-folder")
        {
            StartupUri = null;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                if (e.Args.Length != 2 || !System.IO.Path.IsPathFullyQualified(e.Args[1]))
                    throw new ArgumentException("Select the server installation's configuration file.");
                new MediaLibraryFolderWindow(e.Args[1], setup: true).ShowDialog();
                Shutdown(0); // Skip/Cancel is not a failed installation.
            }
            catch (Exception ex)
            {
                MessageBox.Show("The optional folder preference could not be opened. You can continue setup and configure it later in Admin Tools.\n\n" + ex.Message,
                    "Media Library Folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(0);
            }
            return;
        }
        base.OnStartup(e);
    }
}
