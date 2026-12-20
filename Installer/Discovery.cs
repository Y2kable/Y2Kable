using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public static class Discovery
{
    public static string RegistryFile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kable","installations.json");
    public static string ResolveShortcut(string path)
    {
        if(!path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))return path;
        var type=Type.GetTypeFromProgID("WScript.Shell")??throw new IOException("Windows shortcuts are unavailable.");
        dynamic shell=Activator.CreateInstance(type)!;
        try{dynamic shortcut=shell.CreateShortcut(path);try{
            string target=shortcut.TargetPath;
            if(Path.GetFileName(target).Equals("powershell.exe",StringComparison.OrdinalIgnoreCase)){
                // Host player shortcuts launch Beta.ps1 with -Action Watch. Resolve the
                // install from the actual script argument, even for a custom location.
                var match=System.Text.RegularExpressions.Regex.Match((string)shortcut.Arguments,
                    """(?:^|\s)-File\s+"([^"]+)"(?:\s|$)""",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if(match.Success){
                    string script=match.Groups[1].Value;
                    if(Path.IsPathFullyQualified(script)&&Path.GetFileName(script).Equals("Beta.ps1",StringComparison.OrdinalIgnoreCase)&&File.Exists(script))
                        return Path.GetDirectoryName(script)!;
                }
            }
            return target;
        }finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);}}
        finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);}
    }
    internal static void RetargetManual(string path,string previous,string current)
    {
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try{
            dynamic link=shell.CreateShortcut(path);
            try{
                if(!InstallationOwnership.Same((string)link.TargetPath,previous)||(string)link.Arguments!="")
                    throw new IOException("Unexpected manual shortcut target.");
                if(((string)link.IconLocation).Equals(previous+",0",StringComparison.OrdinalIgnoreCase))
                    link.IconLocation=current+",0";
                link.TargetPath=current;
                link.Save();
            }finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);}
        }finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);}
    }
    public static bool ShortcutMatches(string path,string target,string arguments)
    {
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try{dynamic shortcut=shell.CreateShortcut(path);try{return !string.IsNullOrWhiteSpace((string)shortcut.TargetPath)&&InstallationOwnership.Same((string)shortcut.TargetPath,target)&&(string)shortcut.Arguments==arguments;}finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);}}
        finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);}
    }
    static string? Property(string path,string property)
    {
        if(!File.Exists(path))return null;
        using var json=JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.TryGetProperty(property,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    }
    static string? SavedPath(string path){if(!File.Exists(path))return null;using var doc=JsonDocument.Parse(File.ReadAllText(path));return doc.RootElement.ValueKind==JsonValueKind.String?doc.RootElement.GetString():null;}
    static string DataRoot(string root,string player)
    {
        if(File.Exists(Path.Combine(root,".y2kable-beta")))return Path.Combine(root,"Data",player);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),player);
    }
    public static Installation Inspect(string requested,string role)
    {
        if(role=="Sender")return InspectSender(requested);
        requested=Full(ResolveShortcut(requested));NoLinks(requested);
        var folder=File.Exists(requested)?Path.GetDirectoryName(requested)!:requested;
        string? root=null;
        for(var at=new DirectoryInfo(folder);at is not null;at=at.Parent){
            if(File.Exists(Path.Combine(at.FullName,"release.json")))throw new IOException("Choose the installed application, not an extracted setup package.");
            if(File.Exists(Path.Combine(at.FullName,"y2kable-installation.json"))) {
                var saved=Read<Installation>(Path.Combine(at.FullName,"y2kable-installation.json"));
                Validate(saved,role);return saved with{Version=File.Exists(saved.Player)&&Number(AppVersion(saved.Player))>Number(saved.Version)?AppVersion(saved.Player):saved.Version,Fresh=false};
            }
            if(File.Exists(Path.Combine(at.FullName,"setup-complete.json"))||File.Exists(Path.Combine(at.FullName,"server-config.json"))){root=at.FullName;break;}
        }
        root??=folder;
        var setupRole=Property(Path.Combine(root,"setup-complete.json"),"Role");
        var config=Path.Combine(root,"server-config.json");
        var detected=setupRole=="Client only"?"Client":setupRole=="Full setup"?"Host":
            File.Exists(config)&&File.Exists(Property(config,"HouseholdServerExecutable")??"")?"Host":
            File.Exists(Path.Combine(folder,"Y2Kable.Client.exe"))||File.Exists(Path.Combine(root,"Programs/Client/Y2Kable.Client.exe"))?"Client":"Unknown";
        if(detected!=role)throw new IOException($"This is a {detected} installation. Open the {detected} package for this PC.");
        var components=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var player=role=="Host"?Property(config,"ClientExecutable")??Path.Combine(root,"Programs/Host/Y2Kable.exe"):
            File.Exists(Path.Combine(folder,"Y2Kable.Client.exe"))?Path.Combine(folder,"Y2Kable.Client.exe"):Path.Combine(root,"Programs/Client/Y2Kable.Client.exe");
        components[role]=Path.GetDirectoryName(player)!;
        var playerFolder=components[role];
        var viewerData=DataRoot(root,role=="Host"?"Y2Kable":"Y2Kable Client");
        var settings=SavedPath(Path.Combine(viewerData,"settings-path.json"));
        settings??=new[]{Path.Combine(root,"Programs/Settings/Y2Ksettings.exe"),Path.Combine(root,"Y2Ksettings/Y2Ksettings.exe"),Path.Combine(playerFolder,"Settings/Y2Ksettings.exe"),Path.Combine(playerFolder,"Y2Ksettings.exe")}.FirstOrDefault(File.Exists);
        settings??=Path.Combine(root,"Programs/Settings/Y2Ksettings.exe");

        components["Settings"]=Path.GetDirectoryName(settings)!;
        var station=SavedPath(Path.Combine(viewerData,"aux-settings.json"))??Property(Path.Combine(root,"station-location.json"),"Exe");
        station??=new[]{Path.Combine(root,"Programs/Station/Y2Kstation.exe"),Path.Combine(playerFolder,"Y2K Station/Y2Kstation.exe"),Path.Combine(root,"Y2K Station/Y2Kstation.exe")}.FirstOrDefault(File.Exists);
        if(station is not null&&File.Exists(station))components["Station"]=Path.GetDirectoryName(station)!;
        string? portalConfig=null;bool legacy=false;
        if(role=="Host"){
            components["Server"]=Path.GetDirectoryName(Property(config,"HouseholdServerExecutable")??Path.Combine(root,"Programs/Server/"+ServiceNames.Television))!;
            components["TunarrExe"]=Property(config,"TunarrExecutable")??Path.Combine(root,"Tools/tunarr.exe");
            var portal=Property(Path.Combine(root,"portal-service.json"),"Executable")??Path.Combine(root,"Programs/Portal/"+ServiceNames.Control);
            components["Portal"]=Path.GetDirectoryName(portal)!;portalConfig=Property(Path.Combine(root,"portal-service.json"),"Configuration");
            var admin=new[]{Path.Combine(root,"Programs/Admin/Y2Kable.AdminTools.exe"),Path.Combine(root,"Development/Y2Kable.AdminTools/bin/Release/net10.0-windows/Y2Kable.AdminTools.exe")}.FirstOrDefault(File.Exists)??throw new IOException("Select a complete Host installation with Admin Tools.");
            components["Admin"]=Path.GetDirectoryName(admin)!;
            legacy=!File.Exists(Path.Combine(root,"Programs/Host/Y2Kable.exe"));
        }
        var result=new Installation(root,role,AppVersion(player),components,player){LegacyHost=legacy,PortalConfiguration=portalConfig,Portable=File.Exists(Path.Combine(root,".y2kable-beta")),LegacyManifest=File.Exists(Path.Combine(root,"package-manifest.json"))?Path.Combine(root,"package-manifest.json"):null};
        Validate(result,role);return result;
    }
    public static Installation InspectSender(string requested){
        requested=Full(ResolveShortcut(requested));NoLinks(requested);var folder=File.Exists(requested)?Path.GetDirectoryName(requested)!:requested;
        for(var at=new DirectoryInfo(folder);at is not null;at=at.Parent){
            if(File.Exists(Path.Combine(at.FullName,"release.json")))throw new IOException("Choose the installed Stream Sender, not the extracted setup package.");
            var record=Path.Combine(at.FullName,"y2kable-installation.json");
            if(File.Exists(record)){var saved=Read<Installation>(record);if(saved.ManagedByRoot is not null)throw new IOException("Stream Sender is managed by the Host or Client installation at "+saved.ManagedByRoot+". Use that setup to update it.");if(saved.Role=="Sender"){Validate(saved,"Sender");return saved with{Version=AppVersion(saved.Player),Fresh=false};}if(saved.Components.ContainsKey("Sender"))throw new IOException("Stream Sender is included in this "+saved.Role+" installation. Use its setup to update it.");break;}
        }
        var exe=Path.Combine(folder,"Y2Kable.StreamSender.exe");if(!File.Exists(exe))throw new IOException("Choose your installed Y2Kable.StreamSender.exe or its shortcut.");
        return new(folder,"Sender",AppVersion(exe),new(){{"Sender",folder}},exe){Portable=false};
    }
    public static void Validate(Installation installation,string role)
    {
        if(installation.Role!=role)throw new IOException("This package is for "+role+" PCs.");
        NoLinks(installation.Root);if(!installation.Fresh&&!installation.CompanionOnly&&installation.State=="Installed"&&!File.Exists(installation.Player))throw new IOException("The original application is unavailable.");
        if(installation.State is not("Installed" or "Removed" or "TestReset"))throw new IOException("This installation needs removal recovery before updating.");
        foreach(var path in installation.Components.Values)NoLinks(path);
        var dirs=installation.Components.Where(p=>p.Key!="TunarrExe").Select(p=>Full(p.Value)).ToArray();
        // Legacy Settings can share a client folder; never assume a whole directory is disposable.
        if(dirs.Any(p=>p==Path.GetPathRoot(p)))throw new IOException("An application cannot use the drive root.");
    }
    public static Installation Fresh(string root,string role)
    {
        root=Full(root);NoLinks(root);if(root==Path.GetPathRoot(root))throw new IOException("Choose a separate empty installation folder.");
        if(Directory.Exists(root)&&Directory.EnumerateFileSystemEntries(root).Any()){
            var recovery=InstallEngine.Journals(root);
            if(Directory.Exists(recovery))foreach(var file in Directory.GetFiles(recovery,"journal.json",SearchOption.AllDirectories)){
                NoLinks(file);var journal=Read<UpdateJournal>(file);
                if(journal.State!="Complete"&&journal.Original.Fresh&&journal.Role==role&&Full(journal.Root)==root&&Full(journal.Original.Root)==root){Validate(journal.Original,role);return journal.Original;}
            }
            throw new IOException("Choose a separate empty installation folder.");
        }
        var parts=(role=="Sender"?new[]{"Sender"}:role=="Host"?new[]{"Host","Admin","Server","Portal","Settings","Station","Sender"}:new[]{"Client","Settings","Station","Sender"}).ToDictionary(n=>n,n=>Path.Combine(root,"Programs",n));
        if(role=="Host")parts["TunarrExe"]=Path.Combine(root,"Tools/tunarr.exe");
        return new(root,role,"0.0.0",parts,Path.Combine(parts[role],role=="Sender"?"Y2Kable.StreamSender.exe":role=="Host"?"Y2Kable.exe":"Y2Kable.Client.exe"),true);
    }
    public static Installation[] Find(string role,string packageRoot)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool incomplete=false;
        if(File.Exists(RegistryFile))try{foreach(var p in Read<string[]>(RegistryFile))paths.Add(p);}catch(JsonException){incomplete=true;}
        var documents=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        foreach(var p in new[]{Path.Combine(documents,"Y2Kable"),Path.Combine(documents,"Y2Kable Host"),Path.Combine(documents,"Y2Kable Client"),Path.Combine(documents,"Y2Kable Stream Sender"),Path.Combine(documents,"Cable/Y2Kable Stream Sender"),Path.Combine(documents,"Cable"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs/Y2Kable")})paths.Add(p);
        foreach(var process in Process.GetProcessesByName(role=="Sender"?"Y2Kable.StreamSender":role=="Host"?"Y2Kable":"Y2Kable.Client"))try{if(process.MainModule?.FileName is {} p)paths.Add(p);}catch(System.ComponentModel.Win32Exception){}
        foreach(var dir in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory,Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms}){
            var path=Environment.GetFolderPath(dir);if(!Directory.Exists(path))continue;
            foreach(var file in Directory.EnumerateFiles(path,"*Y2K*.lnk",SearchOption.AllDirectories))try{paths.Add(ResolveShortcut(file));}catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or IOException){}
        }
        return FindCandidates(role,packageRoot,paths,incomplete);
    }
    internal static Installation[] FindCandidates(string role,string packageRoot,IEnumerable<string> paths,bool incomplete)
    {
        var found=new List<Installation>();foreach(var path in paths){
            if(!Directory.Exists(path)&&!File.Exists(path)||Inside(path,packageRoot))continue;
            try{var item=Inspect(path,role);if(!found.Any(i=>Full(i.Player).Equals(Full(item.Player),StringComparison.OrdinalIgnoreCase)))found.Add(item);}catch(Exception ex) when(ex is IOException or JsonException or ArgumentException or UnauthorizedAccessException){
                var folder=File.Exists(path)?Path.GetDirectoryName(path)!:path;
                if(File.Exists(Path.Combine(folder,"Programs/Host/Y2Kable.exe"))&&File.Exists(Path.Combine(folder,"server-config.json")))incomplete=true;
            }
        }
        if(role=="Host"&&found.Count==0&&incomplete)throw new IOException("Saved installation information could not be verified.");
        return found.ToArray();
    }
    public static Installation WithSender(Installation installation,Installation? existing=null)
    {
        if(installation.Role=="Sender")return installation;
        if(existing is null && installation.Components.ContainsKey("Sender"))return installation;
        if(existing is not null){Validate(existing,"Sender");if(existing.ManagedByRoot is not null && !Full(existing.ManagedByRoot).Equals(Full(installation.Root),StringComparison.OrdinalIgnoreCase))throw new IOException("This Sender belongs to another installation.");}
        var parts=new Dictionary<string,string>(installation.Components){["Sender"]=existing?.Components["Sender"]??Path.Combine(installation.Root,"Programs/Sender")};
        return installation with{Components=parts,SenderInstallationRoot=existing is not null && File.Exists(Path.Combine(existing.Root,"y2kable-installation.json"))?existing.Root:null};
    }
    public static void Register(Installation installation)
    {
        var roots=File.Exists(RegistryFile)?Read<string[]>(RegistryFile):[];
        Write(RegistryFile,roots.Append(installation.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
