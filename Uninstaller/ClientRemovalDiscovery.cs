using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using Y2Kable.Installer;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Uninstall;

internal sealed record ClientDiscoveryResult(Installation[] Clients,Installation[] Known,string[] Warnings,string[] Roots);
internal static class ClientRemovalDiscovery
{
    public static Installation[] Find(string? registryFile=null,IEnumerable<string>? candidateOverride=null)=>Scan(registryFile,candidateOverride).Clients;
    static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception;
    public static ClientDiscoveryResult Scan(string? registryFile=null,IEnumerable<string>? candidateOverride=null,ClientSearchEnvironment? environment=null,IEnumerable<string>? additionalCandidates=null)
    {
        var warnings=new List<string>();var known=new List<Installation>();
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var hostRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Warning(string path,Exception ex)=>warnings.Add("Saved information could not be used and was preserved: "+path+" ("+ex.GetType().Name+")");
        void Root(string path){if(Path.IsPathFullyQualified(path))roots.Add(Full(path));}
        void Record(string root){
            if(!visited.Add(root))return;var record=Path.Combine(root,"y2kable-installation.json");if(!File.Exists(record))return;
            try{
                NoLinks(record);var i=Read<Installation>(record);if(i.Role=="Host")hostRoots.Add(root);
                if(i.Root is null||!Path.IsPathFullyQualified(i.Root)||!InstallationOwnership.Same(i.Root,root)||i.Role is not("Host" or "Client" or "Sender")||i.Components is null||i.Components.Any(c=>string.IsNullOrWhiteSpace(c.Value)||!Path.IsPathFullyQualified(c.Value))||i.Player is null||!Path.IsPathFullyQualified(i.Player)||i.Files is null||i.Files.Any(f=>f is null))throw new IOException("Invalid saved installation layout.");
                known.Add(i);if(i.Role=="Client"&&i.State!="Removed")candidates.Add(i.Player);
            }catch(Exception ex) when(Expected(ex)){Warning(record,ex);}
        }
        var index=registryFile??Discovery.RegistryFile;
        if(File.Exists(index))try{NoLinks(index);foreach(var root in Read<string[]>(index)){if(root is not null)Root(root);}}catch(Exception ex) when(Expected(ex)){Warning(index,ex);}
        if(candidateOverride is not null)candidates.UnionWith(candidateOverride);
        else{
            environment??=ClientLocator.Current();
            foreach(var path in environment.SearchRoots)Root(path);
            candidates.UnionWith(ClientLocator.Search(environment.SearchRoots,warnings,environment.DirectoryLimit));
            var docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if(environment.IncludeWindows)foreach(var name in new[]{"Y2Kable","Y2Kable Host","Y2Kable Client","Cable"})Root(Path.Combine(docs,name));
            if(environment.IncludeWindows)foreach(var path in new[]{@"C:\Y2Kable",@"C:\Y2Kable Client",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs/Y2Kable")})Root(path);
            if(environment.IncludeWindows)foreach(var p in Process.GetProcessesByName("Y2Kable.Client"))using(p)try{if(p.MainModule?.FileName is {} f)candidates.Add(f);}catch(Exception ex) when(Expected(ex)||ex is InvalidOperationException){Warning("Running Client",ex);}
            foreach(var path in environment.ShortcutFolders){
                try{foreach(var link in RemovalPlanner.Walk(path,warnings).Where(p=>p.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))){
                    try{var target=UninstallRegistration.Shortcut(link).Target;if(Path.GetFileName(target).Equals("Y2Kable.Client.exe",StringComparison.OrdinalIgnoreCase))candidates.Add(target);}catch(Exception ex) when(Expected(ex)){Warning(link,ex);}
                }}catch(Exception ex) when(Expected(ex)){Warning(path,ex);}
            }
            if(environment.IncludeWindows)foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})foreach(var branch in new[]{@"Software\Microsoft\Windows\CurrentVersion\Uninstall",@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"}){
                using var key=hive.OpenSubKey(branch);if(key is null)continue;
                foreach(var name in key.GetSubKeyNames().Where(n=>n.StartsWith("Y2Kable",StringComparison.OrdinalIgnoreCase)))try{using var entry=key.OpenSubKey(name);if(entry?.GetValue("InstallLocation") is string path){Root(path);if(name.StartsWith("Y2Kable.Host.",StringComparison.OrdinalIgnoreCase))hostRoots.Add(Full(path));}}catch(Exception ex) when(Expected(ex)){Warning(name,ex);}
            }
        }
        if(additionalCandidates is not null)candidates.UnionWith(additionalCandidates);
        foreach(var root in roots){Record(root);foreach(var relative in new[]{"Y2Kable.Client.exe","Programs/Client/Y2Kable.Client.exe"})if(File.Exists(Path.Combine(root,relative)))candidates.Add(Path.Combine(root,relative));}
        var found=new List<Installation>();
        foreach(var candidate in candidates.ToArray()){
            try{
                if(!Path.IsPathFullyQualified(candidate))continue;var exe=Full(candidate);NoLinks(exe);
                if(!File.Exists(exe)&&!known.Any(i=>InstallationOwnership.Same(i.Player,exe)&&i.PendingRemoval is not null))continue;
                var folder=Path.GetDirectoryName(exe)!;var root=folder;bool portable=false,excluded=false;
                for(var d=new DirectoryInfo(folder);d is not null;d=d.Parent){
                    Record(d.FullName);
                    if(File.Exists(Path.Combine(d.FullName,"release.json"))||File.Exists(Path.Combine(d.FullName,"server-config.json"))||File.Exists(Path.Combine(d.FullName,"Beta.ps1"))||File.Exists(Path.Combine(d.FullName,"Programs/Host/Y2Kable.exe"))||hostRoots.Contains(d.FullName)){excluded=true;break;}
                    if(!portable&&File.Exists(Path.Combine(d.FullName,".y2kable-beta"))){root=d.FullName;portable=true;}
                    else if(!portable&&File.Exists(Path.Combine(d.FullName,"y2kable-installation.json")))root=d.FullName;
                }
                if(excluded||known.Any(i=>i.Role=="Host"&&(Inside(exe,i.Root)||i.Components.Values.Any(c=>Inside(exe,c)))))continue;
                var saved=known.FirstOrDefault(i=>i.Role=="Client"&&InstallationOwnership.Same(i.Player,exe));if(saved?.State=="Removed")continue;
                Installation item;
                if(saved is not null)item=saved;
                else{
                    // Viewer-only removal must not depend on Settings/Station JSON.
                    if(!portable&&root==folder&&new DirectoryInfo(folder) is {Name:"Client",Parent.Name:"Programs"} dir)root=dir.Parent!.Parent!.FullName;
                    item=new(root,"Client","0.0.0",new(){{"Client",folder}},exe){Portable=portable};
                }
                item=Recognize(item);
                // Retain helper locations for the subsequent normal setup, even
                // when the old receipt/preferences could not describe them.
                var parts=new Dictionary<string,string>(item.Components);
                string? Preference(string file){try{if(!File.Exists(file))return null;using var json=JsonDocument.Parse(File.ReadAllText(file));return json.RootElement.ValueKind==JsonValueKind.String?json.RootElement.GetString():null;}catch(Exception ex) when(Expected(ex)){Warning(file,ex);return null;}}
                var data=InstallationOwnership.ViewerData(item);
                foreach(var helper in new[]{"Settings","Station"})if(!parts.ContainsKey(helper)){
                    var file=helper=="Settings"?"Y2Ksettings.exe":"Y2Kstation.exe";
                    var savedPath=Preference(Path.Combine(data,helper=="Settings"?"settings-path.json":"aux-settings.json"));
                    var conventional=new[]{Path.Combine(root,"Programs",helper,file),Path.Combine(root,helper=="Settings"?"Y2Ksettings":"Y2K Station",file),Path.Combine(folder,helper=="Settings"?"Settings":"Y2K Station",file),Path.Combine(folder,file)};
                    var selected=savedPath is not null&&Path.IsPathFullyQualified(savedPath)&&File.Exists(savedPath)&&Path.GetFileName(savedPath).Equals(file,StringComparison.OrdinalIgnoreCase)?savedPath:conventional.FirstOrDefault(File.Exists);
                    parts[helper]=selected is null?Path.Combine(root,"Programs",helper):Path.GetDirectoryName(selected)!;
                }
                item=item with{Components=parts};
                if(!found.Any(i=>InstallationOwnership.Same(i.Player,item.Player)))found.Add(item);
            }catch(Exception ex) when(Expected(ex)){Warning(candidate,ex);}
        }
        return new(found.ToArray(),known.ToArray(),warnings.Distinct().ToArray(),roots.Concat(found.Select(i=>i.Root)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }
    public static void RememberForReinstall(string index,IEnumerable<string> discovered,string recoveryFolder)
    {
        NoLinks(index);var exists=File.Exists(index);var before=exists?Hash(index):null;string[] previous=[];bool damaged=false;
        if(exists){
            // Reading first distinguishes unavailable storage from malformed JSON.
            var content=File.ReadAllText(index);
            try{previous=JsonSerializer.Deserialize<string[]>(content,Json)??throw new JsonException("Empty index");}
            catch(JsonException){damaged=true;}
        }
        var roots=previous.Where(p=>!string.IsNullOrWhiteSpace(p)).Concat(discovered.Where(Directory.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(exists&&Hash(index)!=before)throw new IOException("The installation index changed during removal. It was preserved.");
        if(damaged){NoLinks(recoveryFolder);Directory.CreateDirectory(recoveryFolder);File.Copy(index,Path.Combine(recoveryFolder,"installation-index-before-"+Guid.NewGuid().ToString("N")+".json"));}
        Write(index,roots);
    }
    internal static Installation Recognize(Installation i)
    {
        if(i.Files.Length>0)return i;
        using var stream=typeof(ClientRemovalDiscovery).Assembly.GetManifestResourceStream("Y2Kable.LegacyClientFiles.json")!;
        var catalog=JsonSerializer.Deserialize<PayloadFile[]>(stream,Json)!;var files=new List<OwnedFile>();
        foreach(var group in catalog.GroupBy(f=>f.Path,StringComparer.OrdinalIgnoreCase)){
            var file=Target(i,group.Key);NoLinks(file);if(!File.Exists(file))continue;var hash=Hash(file);
            if(group.FirstOrDefault(f=>f.Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase)) is {} match)files.Add(new(match.Path,file,hash,new FileInfo(file).Length));
        }
        if(!files.Any(f=>InstallationOwnership.Same(f.Target,i.Player))||!files.Any(f=>InstallationOwnership.Same(f.Target,Path.ChangeExtension(i.Player,".dll")))){
            if(!ClientIdentity.IsViewer(i.Player))throw new IOException("This application could not be identified as a Y2Kable Client and was kept: "+i.Player);
            foreach(var path in new[]{i.Player,Path.ChangeExtension(i.Player,".dll")})if(!files.Any(f=>InstallationOwnership.Same(f.Target,path)))files.Add(new("Programs/Client/"+Path.GetFileName(path),path,Hash(path),new FileInfo(path).Length));
        }
        return i with{Files=files.ToArray()};
    }
}
