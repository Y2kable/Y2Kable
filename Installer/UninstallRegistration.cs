using Microsoft.Win32;
using System.Runtime.InteropServices;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public static class UninstallRegistration
{
    const string BaseKey=@"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    static string Key(Installation i)=>BaseKey+"\\Y2Kable."+i.Role+"."+InstallationOwnership.Id(i);
    public static void Register(Installation i)
    {
        if(i.Role is not("Host" or "Client"))return;
        var exe=Path.Combine(i.Root,InstallationOwnership.UninstallerName(i.Role));if(!File.Exists(exe))return;
        using(var prior=Registry.CurrentUser.OpenSubKey(Key(i)))if(prior?.GetValue("InstallLocation") is string other&&!InstallationOwnership.Same(other,i.Root))throw new IOException("Another installation owns this Windows uninstall entry. Its entry was preserved.");
        using var key=Registry.CurrentUser.CreateSubKey(Key(i));
        key.SetValue("DisplayName","Y2Kable "+i.Role+" ("+Path.GetFileName(i.Root)+")");key.SetValue("DisplayVersion",i.Version);
        key.SetValue("Publisher","Y2Kable");key.SetValue("InstallLocation",Full(i.Root));key.SetValue("UninstallString","\""+exe+"\"");
        key.SetValue("DisplayIcon",i.Player+",0");key.SetValue("NoModify",1,RegistryValueKind.DWord);key.SetValue("NoRepair",1,RegistryValueKind.DWord);
    }
    public static void Remove(Installation i)
    {
        using(var key=Registry.CurrentUser.OpenSubKey(Key(i))){
            if(key is null)return;
            if(key.GetValue("InstallLocation") is not string location||!InstallationOwnership.Same(location,i.Root))throw new IOException("The Windows uninstall entry belongs to another location and was kept.");
        }
        Registry.CurrentUser.DeleteSubKeyTree(Key(i),false);
    }
    public static (string Target,string Arguments) Shortcut(string path)
    {
        NoLinks(path);dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try{dynamic link=shell.CreateShortcut(path);try{return((string)link.TargetPath,(string)link.Arguments);}finally{Marshal.FinalReleaseComObject(link);}}
        finally{Marshal.FinalReleaseComObject(shell);}
    }
    public static bool OwnedCommand(string command,IReadOnlyCollection<string> executables)
    {
        // Exact executable token, never a substring match against a folder/name.
        var value=command.Trim();string exe;
        if(value.StartsWith('"')){var end=value.IndexOf('"',1);if(end<2)return false;exe=value[1..end];}
        else{var end=value.IndexOf(' ');exe=end<0?value:value[..end];}
        return Path.IsPathFullyQualified(exe)&&executables.Any(p=>InstallationOwnership.Same(p,exe));
    }
    public static void RemoveWindowsEntries(RemovalPlan plan,IEnumerable<string> shortcutFolders,bool registry=true)
    {
        var i=plan.Installation;var files=plan.Files.Where(f=>f.Kind=="Application").Select(f=>f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var folder in shortcutFolders.Distinct(StringComparer.OrdinalIgnoreCase)){
            var ignored=new List<string>();
            foreach(var p in RemovalPlanner.Walk(folder,ignored).Where(p=>p.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))){
                var link=Shortcut(p);
                bool owned=Path.IsPathFullyQualified(link.Target)&&files.Contains(Full(link.Target));
                if(!owned&&plan.Mode!=RemovalMode.TestClient&&Path.GetFileName(link.Target).Equals("powershell.exe",StringComparison.OrdinalIgnoreCase))
                    owned=new[]{"Beta.ps1","Stop-Y2Kable.ps1","Network.ps1"}.Any(n=>files.Contains(Path.Combine(i.Root,n))&&link.Arguments.Contains("-File \""+Path.Combine(i.Root,n)+"\"",StringComparison.OrdinalIgnoreCase));
                if(owned){NoLinks(p);File.Delete(p);}
            }
        }
        if(!registry)return;
        using(var run=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true)){
            if(run is not null)foreach(var name in run.GetValueNames())if(run.GetValue(name) is string cmd&&OwnedCommand(cmd,plan.Executables)){
                run.DeleteValue(name,false);
                using var approval=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",true);approval?.DeleteValue(name,false);
            }
        }
        Remove(i);
        // Keep the root in the installation index as a reinstallable receipt.
        // Other roots, including a retained Sender, are never deregistered here.
    }
}
