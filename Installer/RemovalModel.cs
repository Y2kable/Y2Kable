using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public sealed record DataLocation(string Path,string Description,bool Directory=true,bool Owned=false);
public enum RemovalMode { KeepData, RemoveData, TestClient }
public sealed record RemovalFile(string Path,string Sha256,string Kind);
public sealed record RemovalPlan(Installation Installation,RemovalMode Mode,RemovalFile[] Files,string[] Retained,DataLocation[] Data,string[] Executables);

public static class InstallationOwnership
{
    public static string UninstallerName(string role)=>"Y2Kable "+role+" Uninstaller.exe";
    public static string Id(Installation i){if(string.IsNullOrWhiteSpace(i.InstallationId))return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Full(i.Root).ToUpperInvariant()+"|"+i.Role)))[..24];if(i.InstallationId.Length is <16 or >64||!i.InstallationId.All(char.IsAsciiLetterOrDigit))throw new IOException("Invalid installation identity.");return i.InstallationId;}
    public static Installation Prepare(Installation i)=>i with {InstallationId=Id(i),State="Installed",PendingRemoval=null,RetainedData=true,DataLocations=Locations(i).ToArray()};
    public static bool Same(string a,string b)=>Full(a).Equals(Full(b),StringComparison.OrdinalIgnoreCase);
    public static bool Overlap(string a,string b)=>Same(a,b)||Inside(a,b)||Inside(b,a);
    public static string ViewerData(Installation i)=>Path.Combine(File.Exists(Path.Combine(i.Root,".y2kable-beta"))?Path.Combine(i.Root,"Data"):Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),i.Role=="Host"?"Y2Kable":"Y2Kable Client");
    public static IEnumerable<DataLocation> Locations(Installation i)
    {
        if(i.Role=="Sender"){
            yield return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kable Stream Sender"),"Shared StreamSender profiles",true,false);
            yield break;
        }
        // Only canonical application data folders are independently owned. An
        // external/legacy location is a reference, never permission to erase it.
        DataLocation Folder(string p,string label)=>new(Full(p),label,true,Inside(p,i.Root));
        if(!i.CompanionOnly)yield return Folder(ViewerData(i),i.Role+" preferences and connection");
        foreach(var component in new[]{"Settings","Station"})if(i.Components.TryGetValue(component,out var dir)){
            string data=File.Exists(Path.Combine(dir,"portable.txt"))?Path.Combine(dir,"Data"):
                component=="Station"?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kstation"):
                Path.Combine(FindPortableData(dir),"Y2Ksettings");
            yield return Folder(data,component=="Station"?"Station library, managed games and saves":"Settings and controller mappings");
        }
        if(i.Components.ContainsKey("Sender"))yield return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kable Stream Sender"),"Shared StreamSender profiles",true,false);
        if(i.Role=="Host"&&!i.CompanionOnly){
            foreach(var p in new[]{"Data/Tunarr","Data/Portal","Library"})yield return Folder(Path.Combine(i.Root,p),p=="Library"?"Host library metadata":p);
            foreach(var p in new[]{"server-config.json","portal-service.json","beta-options.json","playback-settings.json"})yield return new(Path.Combine(i.Root,p),"Host configuration",false,true);
            var config=Path.Combine(i.Root,"server-config.json");
            if(File.Exists(config)){
                using var doc=JsonDocument.Parse(File.ReadAllText(config));
                foreach(var name in new[]{"MediaRoot","ParentMediaFolder","LibraryRoot","TunarrRoot"})
                    if(doc.RootElement.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String&&value.GetString() is {Length:>0} p)
                        // Explicit media locations are always protected, including
                        // media placed inside an otherwise application-owned root.
                        yield return new(Full(p),name,name!="",false);
            }
            if(i.PortalConfiguration is {} portal)yield return new(Full(portal),"Portal configuration",false,false);
        }
    }
    static string FindPortableData(string directory){for(var d=new DirectoryInfo(directory);d is not null;d=d.Parent)if(File.Exists(Path.Combine(d.FullName,".y2kable-beta")))return Path.Combine(d.FullName,"Data");return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);}
    public static Installation[] Known(string registryFile)
    {
        if(!File.Exists(registryFile))return [];
        // Do not silently ignore a corrupt installation index during removal.
        return Read<string[]>(registryFile).Distinct(StringComparer.OrdinalIgnoreCase).Select(root=>{
            NoLinks(root);var record=Path.Combine(root,"y2kable-installation.json");
            if(!File.Exists(record))return null;
            var i=Read<Installation>(record);if(!Same(i.Root,root))throw new IOException("An installation record points at a different folder. Nothing was removed.");return i;
        }).OfType<Installation>().ToArray();
    }
}

public static class RemovalPlanner
{
    static readonly string[] ConnectionNames=["connection.json","client-identity.json","connection-preferences.json","enrollment.json"];
    static readonly HashSet<string> MediaExtensions=new(StringComparer.OrdinalIgnoreCase){".mp4",".mkv",".avi",".mov",".wmv",".mpg",".mpeg",".m4v",".ts",".m2ts",".webm",".mp3",".flac",".wav",".iso",".rom"};
    internal static bool CanonicalData(Installation i,DataLocation d,string path)
    {
        // Recovery happens after portable markers may have been staged. Use
        // the recorded layout and fixed application data locations, not live
        // marker discovery that could now resolve to another profile.
        var roots=new List<string>{Path.Combine(i.Root,"Data",i.Role=="Host"?"Y2Kable":"Y2Kable Client"),Path.Combine(i.Root,"Data/Y2Ksettings")};
        foreach(var c in new[]{"Settings","Station"})if(i.Components.TryGetValue(c,out var dir))roots.Add(Path.Combine(dir,"Data"));
        if(i.Role=="Host")roots.AddRange(new[]{"Data/Tunarr","Data/Portal","Library","server-config.json","portal-service.json","beta-options.json","playback-settings.json"}.Select(p=>Path.Combine(i.Root,p)));
        return d.Owned&&Inside(d.Path,i.Root)&&roots.Any(r=>InstallationOwnership.Same(r,d.Path))&&(InstallationOwnership.Same(path,d.Path)||d.Directory&&Inside(path,d.Path))&&(!MediaExtensions.Contains(Path.GetExtension(path))||d.Description.StartsWith("Station",StringComparison.Ordinal));
    }
    public static RemovalPlan Build(Installation i,RemovalMode mode,IReadOnlyCollection<Installation> known)
    {
        NoLinks(i.Root);if(i.Role is not("Host" or "Client")||SameRootDrive(i.Root))throw new IOException("This is not a removable Host or Client installation.");
        if(mode==RemovalMode.TestClient && i.Role!="Client")throw new IOException("The test tool only removes standalone Clients.");
        var peers=known.Where(p=>!InstallationOwnership.Same(p.Root,i.Root)&&(p.State!="Removed"||p.RetainedData)).ToArray();
        if(peers.Any(p=>p.Role=="Host"&&p.Components.Values.Any(c=>InstallationOwnership.Same(c,i.Components.GetValueOrDefault("Client",i.Player)))))throw new IOException("This Client location is part of a Host and was preserved.");
        var retained=new List<string>();var files=new Dictionary<string,RemovalFile>(StringComparer.OrdinalIgnoreCase);
        var data=InstallationOwnership.Locations(i).DistinctBy(d=>Full(d.Path),StringComparer.OrdinalIgnoreCase).ToArray();
        var peerPaths=peers.SelectMany(p=>p.Components.Values.Concat(InstallationOwnership.Locations(p).Select(d=>d.Path))).ToArray();
        bool Shared(string path)=>peerPaths.Any(p=>InstallationOwnership.Same(path,p)||Inside(path,p));
        bool MediaReference(string path)=>data.Any(d=>d.Description is "MediaRoot" or "ParentMediaFolder" && (InstallationOwnership.Same(path,d.Path)||Inside(path,d.Path)));
        void Add(string path,string? hash,string kind){
            path=Full(path);try{NoLinks(path);}catch(IOException){retained.Add("Linked path kept: "+path);return;}
            if(!File.Exists(path))return;
            if(Shared(path)||kind!="Application"&&MediaReference(path)){retained.Add("Shared or original media kept: "+path);return;}
            var actual=Hash(path);if(hash is not null&&!actual.Equals(hash,StringComparison.OrdinalIgnoreCase)){retained.Add("Changed application file kept: "+path);return;}
            files[path]=new(path,actual,kind);
        }
        foreach(var f in i.Files){
            if(!Allowed(f.LogicalPath,i.Role)||Mutable(f.LogicalPath)||!InstallationOwnership.Same(Target(i,f.LogicalPath),f.Target))throw new IOException("Invalid application ownership record. Nothing was removed.");
            if(mode==RemovalMode.TestClient&&!f.LogicalPath.StartsWith("Programs/Client/",StringComparison.Ordinal)&&f.LogicalPath!=InstallationOwnership.UninstallerName("Client"))continue;
            if(mode!=RemovalMode.RemoveData&&(f.LogicalPath==".y2kable-beta"||f.LogicalPath.EndsWith("/portable.txt",StringComparison.OrdinalIgnoreCase)))continue;
            Add(f.Target,f.Sha256,"Application");
        }
        if(mode==RemovalMode.TestClient){
            if(File.Exists(i.Player)&&!files.ContainsKey(Full(i.Player)))throw new IOException("This Client executable is changed or shared and was kept: "+i.Player);
            var viewer=InstallationOwnership.ViewerData(i);
            // Only these application-defined connection files are reset. Screen
            // Fit, controllers and household data are not part of this action.
            if(Directory.Exists(viewer))foreach(var path in Directory.EnumerateFiles(viewer)){
                var name=Path.GetFileName(path);
                if(ConnectionNames.Any(n=>name==n||name==n+".bak"||name==n+".previous"||name.StartsWith(n+".",StringComparison.Ordinal)&&name.EndsWith(".tmp",StringComparison.Ordinal)))Add(path,null,"Connection");
            }
        }else foreach(var d in data){
            if(mode==RemovalMode.KeepData||!d.Owned||Shared(d.Path)){if(File.Exists(d.Path)||Directory.Exists(d.Path))retained.Add(d.Description+": "+d.Path);continue;}
            if(!d.Directory){Add(d.Path,null,"Data");continue;}
            foreach(var path in Walk(d.Path,retained)){
                if(MediaExtensions.Contains(Path.GetExtension(path))&&!d.Description.StartsWith("Station",StringComparison.Ordinal)){retained.Add("Media file kept: "+path);continue;}
                Add(path,null,"Data");
            }
        }
        var executables=files.Values.Where(f=>f.Kind=="Application"&&Path.GetExtension(f.Path).Equals(".exe",StringComparison.OrdinalIgnoreCase)).Select(f=>f.Path).ToArray();
        retained.Add("Any unrecognized files remain in: "+i.Root);
        return new(i,mode,files.Values.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray(),retained.Distinct().ToArray(),data.Select(d=>d with{Owned=d.Owned&&!Shared(d.Path)&&!MediaReference(d.Path)}).ToArray(),executables);
    }
    static bool SameRootDrive(string path)=>InstallationOwnership.Same(path,Path.GetPathRoot(Full(path))!);
    public static IEnumerable<string> Walk(string root,List<string> retained)
    {
        if(!Directory.Exists(root))yield break;
        try{NoLinks(root);}catch(IOException){retained.Add("Linked folder kept: "+root);yield break;}
        foreach(var f in Directory.EnumerateFiles(root)){
            if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0){retained.Add("Linked file kept: "+f);continue;}yield return f;
        }
        foreach(var d in Directory.EnumerateDirectories(root))foreach(var f in Walk(d,retained))yield return f;
    }
}
