using System.Diagnostics;
using Y2Kable.Installer;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Uninstall;

internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try{
            if(args.Length==2&&args[0]=="--workflow-check"){UiWorkflowChecks.Run(args[1]);return;}
            if(args.Length==2&&args[0]=="--ui-check"){UiChecks.Run(args[1]);return;}
            if(args.Length==2&&args[0]=="--worker-check"){
                var folder=Relaunch(AppContext.BaseDirectory,true,Full(args[1]));var until=DateTime.UtcNow.AddSeconds(45);
                while(Directory.Exists(folder)&&DateTime.UtcNow<until)Thread.Sleep(100);
                if(Directory.Exists(folder))throw new IOException("The temporary uninstaller worker did not clean up.");
                File.WriteAllText(Path.Combine(args[1],"worker-passed.txt"),"Copied self-contained worker launched, rendered its isolated UI checks, exited and removed only its temporary executable/helper.");return;
            }
            bool testing=args.Contains("--test-client")||Path.GetFileName(Environment.ProcessPath!).Contains("Test Client",StringComparison.OrdinalIgnoreCase);
            string? root=null;var index=Array.IndexOf(args,"--root");if(index>=0&&index+1<args.Length)root=Full(args[index+1]);
            root??=AppContext.BaseDirectory;
            if(!args.Contains("--worker")){
                if(!testing){var i=Read<Installation>(Path.Combine(root,"y2kable-installation.json"));if(!InstallationOwnership.Same(i.Root,root))throw new IOException("This uninstaller does not match its installation.");}
                Relaunch(root,testing);return;
            }
            using var single=new Mutex(true,"Local\\Y2Kable.OfflineSetup",out var first);
            if(!first)throw new IOException("Finish the open Y2Kable setup or uninstaller before continuing.");
            Application.Run(new UninstallWindow(root,testing));
        }catch(Exception ex){if(args.Length==2&&args[0].EndsWith("-check")){Directory.CreateDirectory(args[1]);File.WriteAllText(Path.Combine(args[1],"error.txt"),ex.ToString());}else MessageBox.Show(ex.Message,"Y2Kable Uninstaller",MessageBoxButtons.OK,MessageBoxIcon.Error);Environment.ExitCode=1;}
    }
    static string Relaunch(string root,bool testing,string? uiCheck=null)
    {
        // The worker carries its own .NET runtime and runs outside the selected
        // installation so it can remove the installed executable safely.
        var folder=Path.Combine(Path.GetTempPath(),"Y2Kable Uninstall",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var worker=Path.Combine(folder,"Y2Kable Uninstaller.exe");File.Copy(Environment.ProcessPath!,worker);
        var start=new ProcessStartInfo(worker){UseShellExecute=false};
        if(uiCheck is not null){start.ArgumentList.Add("--ui-check");start.ArgumentList.Add(uiCheck);}
        else{foreach(var a in new[]{"--worker","--root",root})start.ArgumentList.Add(a);if(testing)start.ArgumentList.Add("--test-client");}
        using var process=Process.Start(start)??throw new IOException("Could not start the uninstaller.");
        // Cleanup is limited to the exact copied worker and its own helper. It
        // never recursively removes a directory or deletes installed data.
        var script=Path.Combine(folder,"cleanup.ps1");
        File.WriteAllText(script,"""
param([int]$Worker,[string]$Exe,[string]$Expected)
$ErrorActionPreference='Stop'
Wait-Process -Id $Worker -ErrorAction SilentlyContinue
$problem=$Exe+'.cleanup-error.txt'
for($n=0;$n -lt 60;$n++){
 try{
  if(Test-Path -LiteralPath $Exe){
   $stream=[IO.File]::OpenRead($Exe);$digest=[Security.Cryptography.SHA256]::Create()
   try{$actual=([BitConverter]::ToString($digest.ComputeHash($stream))).Replace('-','')}finally{$stream.Dispose();$digest.Dispose()}
   if($actual -ne $Expected){throw "Worker hash changed. Expected $Expected; actual $actual"}
   Remove-Item -LiteralPath $Exe -Force
  }
  if(Test-Path -LiteralPath $problem){Remove-Item -LiteralPath $problem -Force}
  break
 }catch{$_ | Out-File -LiteralPath $problem;Start-Sleep -Milliseconds 300}
}
if(Test-Path -LiteralPath $Exe){exit 1}
$own=$PSCommandPath;$dir=Split-Path -LiteralPath $own
Remove-Item -LiteralPath $own -Force
if((Get-ChildItem -LiteralPath $dir -Force | Measure-Object).Count -eq 0){[IO.Directory]::Delete($dir,$false)}
""");
        var clean=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell/v1.0/powershell.exe")){UseShellExecute=false,CreateNoWindow=true};
        foreach(var a in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-Worker",process.Id.ToString(),"-Exe",worker,"-Expected",Hash(worker).ToUpperInvariant()})clean.ArgumentList.Add(a);
        Process.Start(clean)?.Dispose();
        return folder;
    }
}
