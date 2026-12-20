using System.Diagnostics;
using System.Text.Json;

namespace Y2Kable.Core;

public static class StartupHelperClient
{
    private static string Helper(Y2KableRuntimeConfig config)
    {
        var roots = new[] { Path.GetDirectoryName(config.LibraryRoot), Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath()) };
        return roots.OfType<string>().Select(root => Path.Combine(root,"StartupHelper","Y2Kable-Startup.ps1"))
            .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("The startup helper is missing. Restore the StartupHelper folder from your Y2Kable installation package.");
    }
    private static ProcessStartInfo Command(string helper, string mode)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe"))
        { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=Path.GetDirectoryName(helper) };
        foreach(var arg in new[]{"-NoProfile","-ExecutionPolicy","Bypass","-WindowStyle","Hidden","-File",helper,"-Mode",mode})start.ArgumentList.Add(arg);
        return start;
    }
    public static async Task<(bool Success,string Message)> RepairAsync(Y2KableRuntimeConfig config,CancellationToken token=default)
    {
        var helper=Helper(config);
        var result=Path.Combine(Path.GetDirectoryName(helper)!,"Runs",Guid.NewGuid().ToString("N")+".json");
        var start=Command(helper,"Repair");
        start.ArgumentList.Add("-Headless");start.ArgumentList.Add("-ResultPath");start.ArgumentList.Add(result);
        using var process=Process.Start(start) ?? throw new IOException("The startup helper could not open.");
        await process.WaitForExitAsync(token);
        if(!File.Exists(result))return(false,"The helper stopped without a result. Open the desktop Fix Y2Kable shortcut for startup setup and details.");
        using var document=JsonDocument.Parse(await File.ReadAllTextAsync(result,token));
        return(document.RootElement.GetProperty("Success").GetBoolean(),document.RootElement.GetProperty("Message").GetString() ?? "Open the startup helper for details.");
    }
    public static void OpenSetup(Y2KableRuntimeConfig config)
    { using var process=Process.Start(Command(Helper(config),"Setup")); }
}
