using Y2Kable.Installer;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Uninstall;

// Environment inputs are search roots, not preselected Client executables.
internal sealed record ClientSearchEnvironment(string[] SearchRoots,string[] ShortcutFolders,bool IncludeWindows=true,int DirectoryLimit=20000);
internal static class ClientLocator
{
    static readonly HashSet<string> Skip=new(StringComparer.OrdinalIgnoreCase){"Windows","$Recycle.Bin","System Volume Information","node_modules",".git",".codex","Codex","Source","bin","obj","Backups","Backup","Checkpoints","Rollback Checkpoints"};
    public static ClientSearchEnvironment Current(){
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var folder in new[]{Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}){
            var path=Environment.GetFolderPath(folder);if(!string.IsNullOrWhiteSpace(path))roots.Add(folder==Environment.SpecialFolder.LocalApplicationData?Path.Combine(path,"Programs"):path);
        }
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"));
        foreach(var drive in DriveInfo.GetDrives())try{if(drive.IsReady&&drive.DriveType is DriveType.Fixed or DriveType.Removable){
            foreach(var name in new[]{"Y2Kable","Y2Kable Client","Cable","Programs/Y2Kable","Programs/Y2Kable Client"})roots.Add(Path.Combine(drive.RootDirectory.FullName,name));
            foreach(var folder in Directory.GetDirectories(drive.RootDirectory.FullName).Where(p=>Path.GetFileName(p).Contains("y2k",StringComparison.OrdinalIgnoreCase)))roots.Add(folder);
        }}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return new(roots.ToArray(),new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory,Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms}.Select(Environment.GetFolderPath).Where(p=>p.Length>0).ToArray());
    }
    public static IEnumerable<string> Search(IEnumerable<string> roots,ICollection<string> warnings,int limit=20000,int depth=6,CancellationToken token=default){
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var pending=new Queue<(string Path,int Depth)>();foreach(var root in roots)if(Directory.Exists(root))pending.Enqueue((root,0));int count=0;
        while(pending.Count>0){token.ThrowIfCancellationRequested();var (path,level)=pending.Dequeue();
            try{path=Full(path);if(!seen.Add(path))continue;if(++count>limit){warnings.Add("The automatic search reached its limit. Use Choose Client or Choose Folder for another location.");yield break;}
                NoLinks(path);if(File.Exists(Path.Combine(path,"release.json"))||File.Exists(Path.Combine(path,"server-config.json"))||File.Exists(Path.Combine(path,"Beta.ps1")))continue;
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){warnings.Add("Could not search: "+path);continue;}
            var exe=Path.Combine(path,"Y2Kable.Client.exe");if(File.Exists(exe))yield return exe;
            if(level>=depth)continue;
            string[] children;try{children=Directory.GetDirectories(path);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){warnings.Add("Could not search: "+path);continue;}
            foreach(var child in children)if(!Skip.Contains(Path.GetFileName(child)))pending.Enqueue((child,level+1));
        }
    }
    public static string[] ManualCandidates(string input,ICollection<string> warnings){
        var path=Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
        if(!Path.IsPathFullyQualified(path))throw new IOException("Choose the Client shortcut, Y2Kable.Client.exe, or its installed folder. You can also paste its full path.");
        path=Full(path);NoLinks(path);
        if(path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)){
            if(!File.Exists(path))throw new IOException("That shortcut is unavailable. Choose the installed Client folder instead.");
            path=Discovery.ResolveShortcut(path);if(!Path.IsPathFullyQualified(path)||!File.Exists(path))throw new IOException("That shortcut points to a missing application. Choose the installed Client folder instead.");
        }
        if(Directory.Exists(path)){
            if(File.Exists(Path.Combine(path,"release.json")))throw new IOException("That is an extracted setup package. Choose the installed Client folder or the shortcut you normally use.");
            var found=Search([path],warnings,10000,6).ToArray();if(found.Length==0)throw new IOException("No Y2Kable.Client.exe was found in that folder. Choose the Client's usual shortcut or its installed application folder; the uninstaller can stay anywhere.");return found;
        }
        if(!File.Exists(path))throw new IOException("That location is unavailable. Reconnect its drive or choose the Client's current shortcut or folder.");
        if(!Path.GetFileName(path).Equals("Y2Kable.Client.exe",StringComparison.OrdinalIgnoreCase))throw new IOException("Choose Y2Kable.Client.exe or its shortcut. Do not select Client Setup or the Test Client Uninstaller.");
        return [path];
    }
}
