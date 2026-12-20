using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Web.WebView2.Core;
namespace Y2Kable;
internal static class WeatherRuntime
{
    static readonly SemaphoreSlim gate=new(1);
    public static bool Available(){try{return !string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString());}catch(WebView2RuntimeNotFoundException){return false;}}
    public static async Task Ensure()
    {
        if(Available())return;await gate.WaitAsync();
        try{
            if(Available())return;string? installer=null;
            for(var folder=new DirectoryInfo(AppContext.BaseDirectory);folder is not null;folder=folder.Parent){var file=Path.Combine(folder.FullName,"Dependencies","MicrosoftEdgeWebView2RuntimeInstallerX64.exe");if(File.Exists(file)){installer=file;break;}}
            if(installer is null)throw new IOException("Weather runtime installer is missing from this package.");
            await using(var stream=File.OpenRead(installer)){var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream));if(hash!="2688308AF55753C62FDA4E8140024E230C1FFC16B7C091B25889572F38DFF6E8")throw new IOException("Weather runtime installer verification failed.");}
            var start=new ProcessStartInfo(installer){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("/silent");start.ArgumentList.Add("/install");using var process=Process.Start(start)??throw new IOException("Could not prepare the weather display.");
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));await process.WaitForExitAsync(deadline.Token);
            if(!Available())throw new IOException("Weather display preparation did not finish. Run the included offline WebView2 installer and try again.");
        }finally{gate.Release();}
    }
}
