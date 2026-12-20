using System.Windows;
namespace Y2Kable;
public partial class App : Application
{
    private ResidentInstance? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        Y2Kable.Layout.LowResolutionWindows.WatchDialogs();
        base.OnStartup(e);
        instance=new("Host",()=>{if(MainWindow is Y2Kable.MainWindow player)player.ReopenResident();});
        if(!instance.IsFirst){Shutdown();return;}
        MainWindow=new MainWindow();MainWindow.Show();
    }
    protected override void OnExit(ExitEventArgs e){instance?.Dispose();base.OnExit(e);}
}
