using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace Y2Kable.Installer;

public sealed record PayloadFile(string Path,string Sha256,long Bytes);
public sealed record ReleasePackage(string Role,string Version,string ReleaseId,string LauncherHash,PayloadFile[] Files)
{
    public int SchemaVersion {get;init;}=1;
    public PayloadFile[] LegacyFiles {get;init;}=[];
    public Dictionary<string,string> ComponentVersions {get;init;}=[];
}
public sealed record OwnedFile(string LogicalPath,string Target,string Sha256,long Bytes);
public sealed record Installation(string Root,string Role,string Version,Dictionary<string,string> Components,string Player,bool Fresh=false)
{
    public string[] OptionalAdditions {get;init;}=[];
    // Operation scope is also retained in the recovery journal; normal receipts clear it.
    public string[]? SelectedComponents {get;init;}
    public bool CompanionOnly {get;init;}
    public string InstallationId {get;init;}="";
    public string State {get;init;}="Installed";
    public string? PendingRemoval {get;init;}
    public bool RetainedData {get;init;}=true;
    public DataLocation[] DataLocations {get;init;}=[];
    public OwnedFile[] Files {get;init;}=[];
    public string? SenderInstallationRoot {get;init;}
    public string? ManagedByRoot {get;init;}
    public string? LegacyManifest {get;init;}
    public string? PortalConfiguration {get;init;}
    public bool LegacyHost {get;init;}
    public bool Portable {get;init;}=true;
    public override string ToString()=>$"{Role} {Version} — {Root}";
}
public sealed record InstallProgress(string Message,int Done=0,int Total=0);
public static class PackagePaths
{
    public const string ManualName="Y2Kable User Manual.pdf";
    // Older receipts need to remain valid for upgrade, removal and recovery.
    internal const string PreviousManualName="Y2Kable Experimental Beta - User Manual.pdf";
    public static string LauncherName(string role)=>role switch{"Host"=>"Y2Kable Host Setup.exe","Client"=>"Y2Kable Client Setup.exe","Sender"=>"Y2Kable Stream Sender Setup.exe",_=>throw new IOException("Invalid setup role.")};
    public static readonly JsonSerializerOptions Json=new(){WriteIndented=true,PropertyNameCaseInsensitive=true};
    public static string Full(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool Inside(string path,string root)=>Full(path).StartsWith(Full(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static void NoLinks(string path)
    {
        for(var at=Full(path);!string.IsNullOrEmpty(at);at=Path.GetDirectoryName(at)!)
            if((File.Exists(at)||Directory.Exists(at))&&(File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0)throw new IOException("Choose the actual folder, not a linked folder.");
    }
    public static string Child(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.IndexOfAny([':', '\0'])>=0||relative.Split('/','\\').Any(p=>p is "" or "." or ".."))throw new IOException("Invalid package path.");
        var path=Full(Path.Combine(root,relative));if(!Inside(path,root))throw new IOException("Package path escaped its folder.");NoLinks(path);return path;
    }
    public static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
    public static T Read<T>(string path)=>JsonSerializer.Deserialize<T>(File.ReadAllText(path),Json)??throw new IOException("Invalid installation record: "+Path.GetFileName(path));
    public static void Write<T>(string path,T value)
    {
        NoLinks(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+".new-"+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllText(temp,JsonSerializer.Serialize(value,Json));
            // Readers (including progress monitors and scanners) can briefly deny
            // deletion of the old journal. Keep the old record intact and retry
            // only Windows access/sharing failures; persistent failures still abort.
            for(int attempt=0;;attempt++){
                try{File.Move(temp,path,true);break;}
                catch(Exception ex) when(attempt<5 && ex is IOException or UnauthorizedAccessException && (ex.HResult&0xffff) is 5 or 32 or 33){Thread.Sleep(40*(attempt+1));}
            }
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static bool Mutable(string path)=>!path.Replace('\\','/').StartsWith("Weather/",StringComparison.Ordinal)&&path.Replace('\\','/').Split('/').Any(p=>new[]{"Data","Library","Games","Saves","Emulators","Profiles","Themes","Logs","Channel Branding"}.Contains(p,StringComparer.OrdinalIgnoreCase));
    public static Version Number(string value)=>System.Version.TryParse(value.Split('+')[0],out var version)?new Version(version.Major,version.Minor,Math.Max(0,version.Build),Math.Max(0,version.Revision)):throw new IOException("The installed version could not be identified. No files changed.");
    public static string AppVersion(string path)
    {
        var dll=Path.ChangeExtension(path,".dll");var info=FileVersionInfo.GetVersionInfo(File.Exists(dll)?dll:path);
        var value=info.ProductVersion??info.FileVersion??"";
        if(Path.GetFileName(path).Equals("Y2Kstation.exe",StringComparison.OrdinalIgnoreCase)&&
            (string.IsNullOrEmpty(value)||value is "0.0.0" or "0.0.0.0")){
            var bytes=File.ReadAllBytes(path);
            foreach(var offset in new[]{0,1}){
                var match=System.Text.RegularExpressions.Regex.Match(System.Text.Encoding.Unicode.GetString(bytes,offset,bytes.Length-offset),@"Y2Kstation(?: .)? Alpha (\d+\.\d+\.\d+)");
                if(match.Success)return match.Groups[1].Value;
            }
            throw new IOException("Cannot identify the existing Station version. Its files were preserved.");
        }
        var old=System.Text.RegularExpressions.Regex.Match(value,@"^1\.0\.0\+playback\.(0\.2\.\d+)");
        return old.Success?old.Groups[1].Value:Number(value).ToString();
    }
    public static ReleasePackage Load(string root)
    {
        NoLinks(root);var package=Read<ReleasePackage>(Child(root,"release.json"));
        if(package.Role is not("Host" or "Client" or "Sender")||!Guid.TryParse(package.ReleaseId,out _)||package.Files.Length==0)throw new IOException("Invalid release package.");
        Number(package.Version);
        if(package.SchemaVersion is <1 or >3)throw new IOException("This package needs a newer setup application.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in package.Files){
            Child(root,file.Path);
            if(!names.Add(file.Path)||file.Bytes<0||file.Sha256.Length!=64||!file.Sha256.All(Uri.IsHexDigit)||Mutable(file.Path))throw new IOException("Invalid application file list.");
            if(!Allowed(file.Path,package.Role))throw new IOException("The package contains files for the wrong installation role.");
        }
        if(package.ComponentVersions.TryGetValue("Settings",out var settingsVersion) && Number(settingsVersion)>=new Version(0,5,17,0) &&
            package.Files.Any(f=>f.Path.Replace('\\','/').StartsWith("StartupHelper/TunarrRecovery/",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("This package mixes Settings recovery with the retired Tunarr watchdog. Use a corrected package.");
        if(package.Role=="Host") {
            var newTv=names.Contains("Programs/Server/"+ServiceNames.Television);var newControl=names.Contains("Programs/Portal/"+ServiceNames.Control);
            if(newTv!=newControl || newTv&&(names.Contains("Programs/Server/"+ServiceNames.Legacy)||names.Contains("Programs/Portal/"+ServiceNames.Legacy)))
                throw new IOException("The package mixes old and new service executables. Use a complete matching Host package.");
        }
        var required=package.Role=="Sender"?new[]{"Programs/Sender/Y2Kable.StreamSender.exe"}:package.Role=="Host"?new[]{"Programs/Host/Y2Kable.exe","Programs/Admin/Y2Kable.AdminTools.exe","Programs/Server/"+(ServiceNames.Renamed(package)?ServiceNames.Television:ServiceNames.Legacy),"Programs/Portal/"+(ServiceNames.Renamed(package)?ServiceNames.Control:ServiceNames.Legacy),"Tools/tunarr.exe","Beta.ps1"}:new[]{"Programs/Client/Y2Kable.Client.exe"};
        foreach(var path in package.Role=="Sender" ? required : required.Concat(new[]{"Programs/Settings/Y2Ksettings.exe","Programs/Station/Y2Kstation.exe"}))
            if(!names.Contains(path))throw new IOException("Incomplete "+package.Role+" package: "+path);
        if(package.SchemaVersion>=2 && package.Role!="Sender" && (!names.Contains("Programs/Sender/Y2Kable.StreamSender.exe") || !package.ComponentVersions.ContainsKey("Sender")))throw new IOException("Incomplete package: Stream Sender is required.");
        if(package.SchemaVersion>=3 && package.Role!="Sender" && !names.Contains(InstallationOwnership.UninstallerName(package.Role)))throw new IOException("Incomplete package: the role uninstaller is required.");
        if(package.LauncherHash.Length!=64||Hash(Child(root,LauncherName(package.Role)))!=package.LauncherHash)throw new IOException("The setup launcher has changed. Extract the complete download again.");
        return package;
    }
    public static bool Allowed(string path,string role)
    {
        path=path.Replace('\\','/');
        if(role is "Host" or "Client" && path==InstallationOwnership.UninstallerName(role))return true;
        if(path.StartsWith("Programs/",StringComparison.Ordinal)){
            var parts=path.Split('/');return parts.Length>2&&(role=="Sender"?new[]{"Sender"}:role=="Host"?new[]{"Host","Admin","Server","Portal","Settings","Station","Sender"}:new[]{"Client","Settings","Station","Sender"}).Contains(parts[1]);
        }
        if(role=="Sender")return path.StartsWith("Docs/")||path.StartsWith("Source/");
        if(role=="Client" && (path.StartsWith("Tools/")||path.StartsWith("StartupHelper/")||path.EndsWith(".ps1")))return false;
        return path.StartsWith("Docs/")||path.StartsWith("Source/")||path.StartsWith("Weather/")||path.StartsWith("Dependencies/")||
            role=="Host"&&(path.StartsWith("Tools/")||path.StartsWith("StartupHelper/"))||
            new[]{".y2kable-beta",ManualName,PreviousManualName}.Contains(path)||
            role=="Host"&&new[]{"Beta.ps1","Stop-Y2Kable.ps1","Network.ps1","Y2Kable-Configuration.ps1","StationSetup.ps1","Station.Update.ps1","Station.payload.json"}.Contains(path);
    }
    public static string Target(Installation installation,string logical)
    {
        var parts=logical.Replace('\\','/').Split('/');
        if(parts.Length>2&&parts[0]=="Programs"&&installation.Components.TryGetValue(parts[1],out var component))return Child(component,string.Join('/',parts.Skip(2)));
        if(logical=="Tools/tunarr.exe"&&installation.Components.TryGetValue("TunarrExe",out var tunarr)){NoLinks(tunarr);return Full(tunarr);}
        // Legacy Host installations retain their configuration and launch scripts.
        if(installation.LegacyHost && (logical.StartsWith("StartupHelper/")||logical.EndsWith(".ps1")||logical==".y2kable-beta"))
            return Child(installation.Root,"Installed package/"+logical);
        return Child(installation.Root,logical);
    }
}
