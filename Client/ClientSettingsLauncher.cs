using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
namespace Y2Kable;
internal static class ClientSettingsLauncher
{
    internal static void Open(Window owner)
    {
        try{
            var pointer=Path.Combine(ClientRuntime.DataRoot,"settings-path.json");
            var path=File.Exists(pointer)?JsonSerializer.Deserialize<string>(File.ReadAllText(pointer)):null;
            path??=Path.Combine(AppContext.BaseDirectory,"Y2Ksettings","Y2Ksettings.exe");
            if(!File.Exists(path))throw new IOException("Install the complete Y2Kable update to add Y2Ksettings.");
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)!});
        }catch(Exception ex){MessageBox.Show(owner,ex.Message,"Y2Ksettings");}
    }
}
