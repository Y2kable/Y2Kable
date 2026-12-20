using System.Configuration;
using System.Data;
using System.Windows;
using LibVLCSharp.Shared;

namespace Y2Kable;

public partial class App : Application
{
    private ResidentInstance? instance;
    protected override async void OnStartup(StartupEventArgs e)
    {
        Y2Kable.Layout.LowResolutionWindows.WatchDialogs();
        base.OnStartup(e);
        if(e.Args.Length>=2&&e.Args[0]=="--connection-check"){
            try{await ConnectionChecks.Run(e.Args[1]);Shutdown(0);}catch(Exception ex){System.IO.File.WriteAllText(e.Args[1]+".error.txt",ex.ToString());Shutdown(1);}return;
        }
        if(e.Args.Length>=2&&e.Args[0]=="--check"){
            try{await ClientChecks.Run(e.Args[1]);Shutdown(0);}catch(Exception ex){System.IO.File.WriteAllText(e.Args[1]+".error.txt",ex.ToString());Shutdown(1);}return;
        }
        instance=new("Client",()=>{if(MainWindow is Y2Kable.MainWindow player)player.ReopenResident();else {var target=Windows.OfType<OfflineAux3Window>().FirstOrDefault()??MainWindow;target?.Show();if(target is not null&&target.WindowState==WindowState.Minimized)target.WindowState=WindowState.Normal;target?.Activate();}});
        if(!instance.IsFirst){Shutdown();return;}
        Aux3Runtime.Get(ClientRuntime.DataRoot);
        var settingsOnly=e.Args.Contains("--settings");string? connectionError=null;
        if(!settingsOnly){
            try{
                if(ClientRuntime.LoadSettings() is not null){
                    await ClientRuntime.ReconnectAsync();
                    var player=new MainWindow{Title="Y2Kable Client"};MainWindow=player;player.Show();return;
                }
            }catch(Exception ex) when(ex is System.IO.IOException or System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException){
                connectionError="Couldn't reconnect to your saved Host. Your settings are kept. "+ex.Message;
            }
        }
        var setup=new ConnectionWindow(settingsOnly,connectionError:connectionError);MainWindow=setup;setup.Show();
    }
    protected override void OnExit(ExitEventArgs e){instance?.Dispose();base.OnExit(e);}
}
