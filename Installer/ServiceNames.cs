using System.Text.Json.Nodes;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public static class ServiceNames
{
    public const string Legacy = "Y2Kable.Server.exe";
    public const string Television = "Y2Kable TV Service.exe";
    public const string Control = "Y2Kable Control Service.exe";
    public static string Name(string component) => component switch { "Server"=>Television,"Portal"=>Control,_=>throw new ArgumentException("Not a service component.") };
    public static IEnumerable<string> Candidates(Installation i,string component) => new[]{Name(component),Legacy}.Select(n=>Path.Combine(i.Components[component],n));
    public static string Installed(Installation i,string component) => Candidates(i,component).FirstOrDefault(File.Exists) ?? Path.Combine(i.Components[component],Name(component));
    public static bool Renamed(ReleasePackage package) => package.Files.Any(f=>f.Path=="Programs/Server/"+Television);
    public static IEnumerable<(string Path,string Text)> ConfigurationChanges(Installation i,ReleasePackage package)
    {
        if(i.Role!="Host" || !Renamed(package)) yield break;
        foreach(var (component,file,field) in new[]{("Server","server-config.json","HouseholdServerExecutable"),("Portal","portal-service.json","Executable")}) {
            var path=Path.Combine(i.Root,file);
            if(!File.Exists(path))throw new IOException("Missing service registration: "+file);
            var json=JsonNode.Parse(File.ReadAllText(path))??throw new IOException("Unreadable service registration: "+file);
            var before=json[field]?.GetValue<string>()??throw new IOException("Missing service executable in "+file);
            var next=Path.Combine(i.Components[component],Name(component));
            if(Full(before).Equals(Full(next),StringComparison.OrdinalIgnoreCase))continue;
            if(!Candidates(i,component).Any(p=>Full(p).Equals(Full(before),StringComparison.OrdinalIgnoreCase)))
                throw new IOException("The registered "+component+" executable differs from this installation. Its settings were preserved.");
            json[field]=next;
            yield return(path,json.ToJsonString(new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        }
    }
    // Use registrations, not process names, so rollback maps new firewall paths back too.
    public static Dictionary<string,string> FirewallMoves(Installation i)
    {
        var moves=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(i.Role!="Host")return moves;
        foreach(var (component,file,field) in new[]{("Server","server-config.json","HouseholdServerExecutable"),("Portal","portal-service.json","Executable")}) {
            var path=Path.Combine(i.Root,file);if(!File.Exists(path))continue;
            var configured=JsonNode.Parse(File.ReadAllText(path))?[field]?.GetValue<string>();
            if(configured is null)continue;
            var candidates=Candidates(i,component).ToArray();
            if(!candidates.Any(p=>Full(p).Equals(Full(configured),StringComparison.OrdinalIgnoreCase)))continue;
            foreach(var candidate in candidates)if(!Full(candidate).Equals(Full(configured),StringComparison.OrdinalIgnoreCase))moves[Full(candidate)]=Full(configured);
        }
        return moves;
    }
}
