using static Y2Kable.Installer.PackagePaths;

namespace Y2Kable.Installer;

internal static class ComponentPlan
{
    internal static string Exe(string name)=>name switch {
        "Host"=>"Y2Kable.exe", "Client"=>"Y2Kable.Client.exe", "Settings"=>"Y2Ksettings.exe",
        "Station"=>"Y2Kstation.exe","Sender"=>"Y2Kable.StreamSender.exe",_=>throw new IOException("Unknown component.")
    };

    internal static string Folder(string value)
    {
        value=Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        if(!Path.IsPathFullyQualified(value))throw new IOException("Enter a full installation path.");
        return Full(value);
    }

    internal static Installation At(string value,string role)
    {
        var root=Folder(value);
        if(!File.Exists(root)&&(!Directory.Exists(root)||!Directory.EnumerateFileSystemEntries(root).Any()))
            return Discovery.Fresh(root,role);
        try{return Discovery.Inspect(root,role);}
        catch(IOException) when(Directory.Exists(InstallEngine.Journals(root))&&!File.Exists(Path.Combine(root,"y2kable-installation.json")))
        {return Discovery.Fresh(root,role);}
    }

    internal static string Suggested(Installation i,string name)=>i.Components.GetValueOrDefault(name,Path.Combine(i.Root,"Programs",name));

    internal static Installation Prepare(Installation original,ReleasePackage package,
        IReadOnlyCollection<string> checkedNames,IReadOnlyDictionary<string,string> destinations,out string[] newer)
    {
        if(checkedNames.Count==0)throw new IOException("Select at least one component.");
        var components=new Dictionary<string,string>(original.Components);
        var selected=new List<string>();var additions=new List<string>();var preserved=new List<string>();
        var receipt=original.Files.ToList();var senderRoot=original.SenderInstallationRoot;
        foreach(var name in new[]{original.Role,"Settings","Station","Sender"}){
            var previous=Suggested(original,name);
            if(!checkedNames.Contains(name)){
                if(name!=original.Role&&!File.Exists(Path.Combine(previous,Exe(name)))&&
                   !receipt.Any(f=>f.LogicalPath.StartsWith("Programs/"+name+"/")))components.Remove(name);
                continue;
            }
            var folder=name==original.Role?original.Components[name]:Folder(destinations[name]);
            NoLinks(folder);
            if(folder==Path.GetPathRoot(folder)||File.Exists(folder))throw new IOException("Choose an application folder for "+name+".");
            var changed=!InstallationOwnership.Same(previous,folder);
            var exe=Path.Combine(folder,Exe(name));var exists=File.Exists(exe);
            if(exists && Number(AppVersion(exe))>Number(package.ComponentVersions[name])){
                if(name==original.Role)throw new IOException("The installed "+name+" is newer than this package.");
                preserved.Add(name);
                // A skipped destination cannot replace an existing registered location.
                if(!File.Exists(Path.Combine(previous,Exe(name)))&&
                   !receipt.Any(f=>f.LogicalPath.StartsWith("Programs/"+name+"/")))components.Remove(name);
                continue;
            }
            if(name!=original.Role){
                foreach(var peer in components.Where(c=>c.Key!=name&&c.Key!="TunarrExe")){
                    if(InstallationOwnership.Same(folder,peer.Value)&&(changed||original.Fresh||!exists))
                        throw new IOException("Choose distinct folders for "+name+" and "+peer.Key+".");
                }
                if(name=="Sender"&&changed)senderRoot=null;
                // A folder inside another managed role must never be claimed by this role.
                for(var at=new DirectoryInfo(folder);at is not null;at=at.Parent){
                    var record=Path.Combine(at.FullName,"y2kable-installation.json");if(!File.Exists(record))continue;
                    var owner=Read<Installation>(record);
                    if(InstallationOwnership.Same(owner.Root,original.Root))break;
                    if(name=="Sender"&&owner.Role=="Sender"&&InstallationOwnership.Same(folder,owner.Components["Sender"])
                       &&(owner.ManagedByRoot is null||InstallationOwnership.Same(owner.ManagedByRoot,original.Root))){
                        senderRoot=owner.Root;break;
                    }
                    throw new IOException(name+" belongs to a different installation at "+owner.Root+".");
                }
                if(changed){
                    receipt.RemoveAll(f=>f.LogicalPath.StartsWith("Programs/"+name+"/",StringComparison.Ordinal));
                }
                if(!exists||changed||!original.Components.ContainsKey(name)||original.Fresh)additions.Add(name);
            }
            components[name]=folder;
            selected.Add(name);
        }
        newer=preserved.ToArray();
        return original with{Components=components,Files=receipt.ToArray(),SelectedComponents=selected.ToArray(),
            OptionalAdditions=additions.ToArray(),SenderInstallationRoot=senderRoot};
    }
}
