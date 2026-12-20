using System.Diagnostics;
using Y2Kable.Installer;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Uninstall;

internal sealed class RemovalRuntime:IRemovalRuntime
{
    public async Task Stop(RemovalPlan plan,CancellationToken token)
    {
        var processes=new List<Process>();
        foreach(var p in Process.GetProcesses()){
            try{if(p.Id!=Environment.ProcessId&&p.MainModule?.FileName is {} exe&&plan.Executables.Any(e=>InstallationOwnership.Same(e,exe)))processes.Add(p);else p.Dispose();}
            catch(System.ComponentModel.Win32Exception){p.Dispose();}catch(InvalidOperationException){p.Dispose();}
        }
        try{
            foreach(var p in processes)if(p.ProcessName is "Y2Kstation"||p.ProcessName is "Y2Ksettings" or "Y2Kable.AdminTools" && p.MainWindowHandle!=IntPtr.Zero)
                throw new IOException("Save your work and close "+p.ProcessName+", then try again. No files were removed.");
            // Settings owns Tunarr recovery; stop it and supervisors before workers.
            // Otherwise they could restart a
            // service while files are being removed. Never signal global events.
            foreach(var p in processes.OrderByDescending(p=>p.ProcessName.Contains("Supervisor") || p.ProcessName=="Y2Ksettings")){
                token.ThrowIfCancellationRequested();if(p.HasExited)continue;
                if(p.ProcessName is "Y2Ksettings" or "Y2Kable.StreamSender"){
                    var sameName=Process.GetProcessesByName(p.ProcessName);
                    try{
                        if(sameName.Any(other=>other.Id!=p.Id))throw new IOException("Close "+p.ProcessName+" before uninstalling; another copy is running.");
                        if(!p.HasExited&&p.MainModule?.FileName is {} own){
                            var exit=new ProcessStartInfo(own){UseShellExecute=false,CreateNoWindow=true};exit.ArgumentList.Add("--exit");
                            using var command=Process.Start(exit);if(command is not null)await command.WaitForExitAsync(token);
                        }
                    }finally{foreach(var other in sameName)other.Dispose();}
                }
                if(p.HasExited)continue;
                if(p.MainWindowHandle!=IntPtr.Zero)p.CloseMainWindow();
                using var wait=CancellationTokenSource.CreateLinkedTokenSource(token);wait.CancelAfter(1500);
                try{await p.WaitForExitAsync(wait.Token);}catch(OperationCanceledException)when(!token.IsCancellationRequested){
                    if(!p.HasExited)p.Kill(false);await p.WaitForExitAsync(token);
                }
            }
        }finally{foreach(var p in processes)p.Dispose();}
    }
    public void RemoveIntegration(RemovalPlan plan)=>UninstallRegistration.RemoveWindowsEntries(plan,new[]{
        Path.Combine(plan.Installation.Root,"Shortcuts"),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),Environment.GetFolderPath(Environment.SpecialFolder.Startup)});
}
