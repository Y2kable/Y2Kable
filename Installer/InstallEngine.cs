using System.Diagnostics;
using System.Text.Json;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public interface IInstallationRuntime
{
    void CheckCanStop(Installation installation) { }
    Task Stop(Installation installation,CancellationToken token);
    Task ConfigureFresh(Installation installation,CancellationToken token);
    Task ConfigureAdditions(Installation installation,CancellationToken token) => Task.CompletedTask;
    Task StartAndVerify(Installation installation,CancellationToken token);
    Task RestartPrevious(Installation installation);
    void Register(Installation installation);
}
public sealed record JournalEntry(string Target,string? BeforeHash,string? Backup,string? AfterHash);
public sealed record UpdateJournal(string Root,string Role,string Version,Installation Original)
{
    public string State {get;set;}="Preparing";
    public List<JournalEntry> Entries {get;set;}=[];
    public long BackupBytes {get;set;}
    public long CopiedBytes {get;set;}
    public int IdenticalFiles {get;set;}
}
public sealed record InstallResult(Installation Installation,string Journal,int Changed,int Identical,long BackupBytes,long CopiedBytes);
public sealed class InstallEngine(IInstallationRuntime runtime)
{
    internal Action<Installation>? SaveFreshHostPreferences {get;init;}
    public static (PayloadFile File,string Target)[] ResolveTargets(Installation installation,ReleasePackage package)
    {
        var mapped=package.Files.Where(f=>OptionalPrograms.Includes(installation,f.Path)&&OptionalPrograms.InScope(installation,f.Path)).Where(f=>installation.Fresh||f.Path!=".y2kable-beta"||installation.Portable)
            // Preserve both the contents and absence of existing portable markers.
            .Where(f=>installation.Fresh||installation.CompanionOnly||installation.OptionalAdditions.Any(c=>!OptionalPrograms.Present(installation,c)&&f.Path.StartsWith("Programs/"+c+"/",StringComparison.Ordinal))||!f.Path.EndsWith("/portable.txt",StringComparison.OrdinalIgnoreCase)||installation.State!="Installed"&&installation.Files.Any(o=>o.LogicalPath==f.Path))
            .Where(f=>installation.SelectedComponents is null || !f.Path.EndsWith("/portable.txt",StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Target(installation,f.Path)) || !ExistingCompanion(installation,f.Path))
            .Select(f=>(File:f,Target:Target(installation,f.Path)));
        return mapped.GroupBy(t=>Full(t.Target),StringComparer.OrdinalIgnoreCase).Select(group=>{
            var first=group.First();
            // A legacy viewer can live at the installation root. Shared docs (or
            // identical dependencies) then legitimately resolve to one physical file.
            if(group.Any(t=>t.File.Bytes!=first.File.Bytes||!t.File.Sha256.Equals(first.File.Sha256,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Different package files would overwrite the same destination: "+first.Target+" ("+string.Join(", ",group.Select(t=>t.File.Path))+"). No files were changed. Check these component locations.");
            return first;
        }).ToArray();
    }
    static bool ExistingCompanion(Installation i,string path){
        var parts=path.Split('/');
        return parts.Length>=3 && parts[1] is "Settings" or "Station" or "Sender" && OptionalPrograms.Present(i,parts[1]);
    }
    public Action<int>? AfterFileChanged {get;set;} // deterministic failure injection in isolated tests
    public static string Journals(string root)=>Path.Combine(root,"Data/Installer recovery");
    public static string[] Pending(string root)=>Directory.Exists(Journals(root))?Directory.GetFiles(Journals(root),"journal.json",SearchOption.AllDirectories)
        .Where(p=>Read<UpdateJournal>(p).State is not("Complete" or "RolledBack")).ToArray():[];
    static string Blob(string source,PayloadFile file)=>Child(source,"Payload/"+file.Sha256.ToLowerInvariant());
    public static async Task VerifyPackage(string source,ReleasePackage package,IProgress<InstallProgress> progress,CancellationToken token)
    {
        var groups=package.Files.GroupBy(f=>f.Sha256).ToArray();int count=0;foreach(var group in groups){
            token.ThrowIfCancellationRequested();var file=group.First();var path=Blob(source,file);
            if(!File.Exists(path)||new FileInfo(path).Length!=file.Bytes)throw new IOException("Missing package content. Extract the complete ZIP again.");
            await using var input=File.OpenRead(path);var hash=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input,token)).ToLowerInvariant();
            if(hash!=file.Sha256.ToLowerInvariant()||group.Any(f=>f.Bytes!=file.Bytes))throw new IOException("Damaged package content. Extract the complete ZIP again.");
            progress.Report(new("Checking offline package",++count,groups.Length));
        }
    }
    internal static void RetainBundledChannels(string source,Installation installation,ReleasePackage package,CancellationToken token)
    {
        const string prefix="Programs/Server/Starter Channels/";
        foreach(var group in package.Files.Where(f=>f.Path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                    .GroupBy(f=>f.Path[prefix.Length..].Split('/')[0])){
            var parts=group.Select(f=>new Y2Kable.Sharing.ChannelPackageFiles.Part(f.Path[(prefix.Length+group.Key.Length+1)..],Blob(source,f),f.Sha256)).ToArray();
            if(group.Key=="Internet Archive General Filler" && parts.Length==1 && parts[0].Relative=="general.json")continue;
            Y2Kable.Sharing.ChannelPackageFiles.Retain(installation.Root,parts,token);
        }
    }
    public async Task<InstallResult> Install(string source,Installation installation,IProgress<InstallProgress> progress,CancellationToken token)
    {
        source=Full(source);var package=Load(source);installation=OptionalPrograms.Plan(installation);Discovery.Validate(installation,package.Role);
        if(installation.SelectedComponents is { Length:0 })throw new IOException("Select at least one component.");
        bool core=OptionalPrograms.Selected(installation,installation.Role);
        if(core && Number(installation.Version)>Number(package.Version))throw new IOException("This package is older than the installed version. Downgrades are blocked.");
        foreach(var component in package.ComponentVersions){
            if(!OptionalPrograms.Selected(installation,component.Key))continue;
            var executable=component.Key switch{"Host"=>"Y2Kable.exe","Client"=>"Y2Kable.Client.exe","Sender"=>"Y2Kable.StreamSender.exe","Admin"=>"Y2Kable.AdminTools.exe","Settings"=>"Y2Ksettings.exe","Station"=>"Y2Kstation.exe","Server" or "Portal"=>Path.GetFileName(ServiceNames.Installed(installation,component.Key)),_=>throw new IOException("Unknown package component.")};
            if(installation.Components.TryGetValue(component.Key,out var componentFolder)&&File.Exists(Path.Combine(componentFolder,executable))&&Number(AppVersion(Path.Combine(componentFolder,executable)))>Number(component.Value))
                throw new IOException(component.Key+" is newer than this package. It was preserved; use a package with an equal or newer component.");
        }
        if(Full(installation.Root)==source||Inside(source,installation.Root)||Inside(installation.Root,source))throw new IOException("Keep the extracted package separate from the existing installation.");
        foreach(var component in installation.Components.Values)if(Inside(component,source)||Full(component)==source||Inside(source,component))throw new IOException("An application location overlaps the extracted package.");
        if(installation.Fresh&&Directory.Exists(installation.Root)&&Directory.EnumerateFileSystemEntries(installation.Root).Any()&&
            !(Directory.Exists(Journals(installation.Root))&&Directory.GetFiles(Journals(installation.Root),"journal.json",SearchOption.AllDirectories)
                .Select(Read<UpdateJournal>).Any(j=>j.State=="RolledBack"&&j.Original.Fresh&&Full(j.Root)==Full(installation.Root)&&j.Role==installation.Role)))
            throw new IOException("The fresh installation folder is no longer empty.");
        if(Pending(installation.Root).Length>0)throw new IOException("An interrupted update needs recovery first. Choose Restore previous version.");
        var selectedPayload=installation.SelectedComponents is null?package:package with{Files=package.Files.Where(f=>OptionalPrograms.InScope(installation,f.Path)).ToArray()};
        await VerifyPackage(source,selectedPayload,progress,token);
        runtime.CheckCanStop(installation);
        if(OptionalPrograms.Selected(installation,"Sender") && installation.Components.ContainsKey("Sender") && installation.Role!="Sender"){
            var sender=Full(installation.Components["Sender"]);
            // Legacy viewers can occupy the installation root. A distinct Sender
            // child folder is valid; exact file collisions are checked below.
            if(installation.Components.Any(c=>c.Key is not("Sender" or "TunarrExe") && (Full(c.Value).Equals(sender,StringComparison.OrdinalIgnoreCase)||Inside(c.Value,sender))))throw new IOException("Choose a separate Stream Sender application folder.");
        }
        var owned=PriorOwnership(installation,package);
        var targets=ResolveTargets(installation,package);
        var changes=new List<(PayloadFile File,string Target)>();int identical=0;
        foreach(var entry in targets){
            token.ThrowIfCancellationRequested();NoLinks(entry.Target);
            if(File.Exists(entry.Target)){
                var hash=Hash(entry.Target);if(hash==entry.File.Sha256.ToLowerInvariant()){identical++;continue;}
                // Upgrade only recognized program files. A modified/unknown personal file wins.
                if(!owned.Any(f=>Full(f.Target).Equals(Full(entry.Target),StringComparison.OrdinalIgnoreCase)&&f.Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("An unrecognized or modified file would be replaced: "+entry.Target+". It was preserved.");
            }
            changes.Add(entry);
        }
        var targetPaths=targets.Select(t=>Full(t.Target)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept=installation.Files.Where(f=>!OptionalPrograms.InScope(installation,f.LogicalPath)).ToArray();
        var untouched=kept.Select(f=>Full(f.Target)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Legacy applications sometimes share a directory before an ownership receipt exists.
        if(installation.SelectedComponents!=null){
            var activeFolders=installation.Components.Where(c=>OptionalPrograms.Selected(installation,c.Key)).Select(c=>c.Value).ToArray();
            var unselected=installation.Components.Where(c=>!OptionalPrograms.Selected(installation,c.Key)&&
                activeFolders.Any(path=>InstallationOwnership.Overlap(path,c.Value))).Select(c=>c.Key).ToHashSet();
            if(unselected.Count>0)foreach(var file in package.Files.Concat(package.LegacyFiles)){
                var parts=file.Path.Split('/');
                if(parts.Length>=3&&parts[0]=="Programs"&&unselected.Contains(parts[1]))
                    untouched.Add(Full(Target(installation,file.Path)));
            }
        }
        if(changes.Any(c=>untouched.Contains(Full(c.Target))))throw new IOException("A selected file is shared with an unchecked component. Choose separate component folders.");
        var obsolete=owned.Where(f=>!untouched.Contains(Full(f.Target))&&OptionalPrograms.InScope(installation,f.LogicalPath)&&!targetPaths.Contains(Full(f.Target))&&!Mutable(f.LogicalPath)&&
            !f.LogicalPath.EndsWith("portable.txt",StringComparison.OrdinalIgnoreCase)&&
            !(installation.Role=="Host"&&f.LogicalPath.Replace('\\','/').StartsWith("Programs/Client/"))&&
            File.Exists(f.Target)&&Hash(f.Target).Equals(f.Sha256,StringComparison.OrdinalIgnoreCase)).DistinctBy(f=>Full(f.Target),StringComparer.OrdinalIgnoreCase).ToArray();
        var required=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        void Reserve(string path,long bytes){var volume=Path.GetPathRoot(Full(path))!;required[volume]=required.GetValueOrDefault(volume)+bytes;}
        foreach(var change in changes)Reserve(change.Target,change.File.Bytes);
        Reserve(installation.Root,changes.Where(x=>File.Exists(x.Target)).Sum(x=>new FileInfo(x.Target).Length)+obsolete.Sum(x=>new FileInfo(x.Target).Length));
        foreach(var space in required){var drive=new DriveInfo(space.Key);if(drive.IsReady&&drive.AvailableFreeSpace<space.Value+128L*1024*1024)throw new IOException("There is not enough free space on "+space.Key+" for a safe update and recovery.");}
        var locks=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kable/Installer locks");Directory.CreateDirectory(locks);
        var lockName=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Full(installation.Root).ToUpperInvariant())));
        using var gate=new FileStream(Path.Combine(locks,lockName+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var folder=Child(Journals(installation.Root),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var journalFile=Path.Combine(folder,"journal.json");var journal=new UpdateJournal(installation.Root,package.Role,package.Version,installation){IdenticalFiles=identical};Write(journalFile,journal);
        bool stopped=false;
        try{
            if(installation.Role=="Host" && (core || !installation.Fresh && !installation.CompanionOnly)){
                if(core && installation.Components.TryGetValue("Server",out var server))
                    Y2Kable.Sharing.ChannelPackageFiles.RetainInstalled(installation.Root,server,token);
                RetainBundledChannels(source,installation,package,token);
            }
            progress.Report(new("Closing this installation's applications"));stopped=true;await runtime.Stop(installation,token);
            journal.State="Applying";Write(journalFile,journal);
            foreach(var entry in changes){
                token.ThrowIfCancellationRequested();NoLinks(entry.Target);
                // Recheck after stopping apps, closing the inspection-to-copy race.
                if(File.Exists(entry.Target)&&!owned.Any(f=>Full(f.Target).Equals(Full(entry.Target),StringComparison.OrdinalIgnoreCase)&&Hash(entry.Target).Equals(f.Sha256,StringComparison.OrdinalIgnoreCase)))throw new IOException("An application file changed during update inspection.");
                await Replace(entry.Target,Blob(source,entry.File),entry.File.Sha256,journal,journalFile,token);
                progress.Report(new("Updating application files",journal.Entries.Count,changes.Count+obsolete.Length));AfterFileChanged?.Invoke(journal.Entries.Count);
            }
            // Update only links that still point at this installation's old manual.
            // Store the change in the same rollback journal as the two PDF copies.
            if(!installation.Fresh && targets.Any(e=>e.File.Path==ManualName))
                await UpdateManualLinks(installation.Root,folder,journal,journalFile,token);
            foreach(var file in obsolete){token.ThrowIfCancellationRequested();if(Hash(file.Target)!=file.Sha256.ToLowerInvariant())continue;await Remember(file.Target,null,journal,journalFile,token);File.Delete(file.Target);}
            if(core&&(installation.Fresh||installation.CompanionOnly)){progress.Report(new("Preparing this "+package.Role+" PC"));await runtime.ConfigureFresh(installation,token);
                if(installation.Role=="Host")SaveFreshHostPreferences?.Invoke(installation);
            }
            else {
                if(installation.OptionalAdditions.Contains("Station")&&(core||File.Exists(installation.Player))){
                    var stationExe=Path.Combine(installation.Components["Station"],"Y2Kstation.exe");
                    var stationPrepared=Path.Combine(folder,"station.new.json");
                    Write(stationPrepared,new{Mode=Full(installation.Components["Station"])==Full(Path.Combine(installation.Root,"Programs/Station"))?"bundled":"existing",Exe=stationExe});
                    await Replace(Path.Combine(installation.Root,"station-location.json"),stationPrepared,Hash(stationPrepared),journal,journalFile,token);
                    // External/legacy viewer settings are intentionally left to
                    // the existing app settings; do not claim shared user data.
                    var viewerData=InstallationOwnership.ViewerData(installation);
                    if(Inside(viewerData,installation.Root)){
                        var auxPrepared=Path.Combine(folder,"aux.new.json");Write(auxPrepared,stationExe);
                        await Replace(Path.Combine(viewerData,"aux-settings.json"),auxPrepared,Hash(auxPrepared),journal,journalFile,token);
                    }
                }
                await runtime.ConfigureAdditions(installation,token);
            }
            if(!(core&&(installation.Fresh||installation.CompanionOnly)) && installation.OptionalAdditions.Contains("Settings") && File.Exists(installation.Player)){
                var data=InstallationOwnership.ViewerData(installation);
                var settingsPrepared=Path.Combine(folder,"settings-path.new.json");
                Write(settingsPrepared,Path.Combine(installation.Components["Settings"],"Y2Ksettings.exe"));
                await Replace(Path.Combine(data,"settings-path.json"),settingsPrepared,Hash(settingsPrepared),journal,journalFile,token);
            }
            foreach(var change in core?ServiceNames.ConfigurationChanges(installation,package):[]) {
                var configPrepared=Path.Combine(folder,Path.GetFileName(change.Path)+".service-names.json");
                File.WriteAllText(configPrepared,change.Text);
                await Replace(change.Path,configPrepared,Hash(configPrepared),journal,journalFile,token);
            }
            foreach(var entry in targets){token.ThrowIfCancellationRequested();if(!File.Exists(entry.Target)||Hash(entry.Target)!=entry.File.Sha256.ToLowerInvariant())throw new IOException("Installed file verification failed: "+entry.File.Path);}
            var updated=InstallationOwnership.Prepare(installation with{Version=core?package.Version:installation.Version,CompanionOnly=!core&&(installation.Fresh||installation.CompanionOnly),SelectedComponents=null,OptionalAdditions=[],Fresh=false,Files=kept.Concat(targets.Select(t=>new OwnedFile(t.File.Path,t.Target,t.File.Sha256,t.File.Bytes))).ToArray()});
            var recordPath=Path.Combine(installation.Root,"y2kable-installation.json");var prepared=Path.Combine(folder,"installation.new.json");Write(prepared,updated);
            await Replace(recordPath,prepared,Hash(prepared),journal,journalFile,token);
            if(OptionalPrograms.Selected(installation,"Sender") && installation.SenderInstallationRoot is {} senderRoot && package.ComponentVersions.TryGetValue("Sender",out var senderVersion)){
                var senderRecord=Path.Combine(senderRoot,"y2kable-installation.json");
                var prior=Read<Installation>(senderRecord);
                var senderUpdated=prior with{Version=senderVersion,ManagedByRoot=installation.Root,Files=prior.Files.Where(f=>!f.LogicalPath.StartsWith("Programs/Sender/",StringComparison.Ordinal)).Concat(updated.Files.Where(f=>f.LogicalPath.StartsWith("Programs/Sender/",StringComparison.Ordinal))).ToArray()};
                var senderPrepared=Path.Combine(folder,"sender.new.json");Write(senderPrepared,senderUpdated);
                await Replace(senderRecord,senderPrepared,Hash(senderPrepared),journal,journalFile,token);
            }
            journal.State="Verifying";Write(journalFile,journal);
            progress.Report(new("Restarting and checking the installed applications"));var operation=updated with{SelectedComponents=installation.SelectedComponents};await runtime.StartAndVerify(operation,token);
            runtime.Register(operation);journal.State="Complete";Write(journalFile,journal);
            // Only changed program files were backed up. Verified success releases them.
            try {
                CleanupBackups(journalFile,journal);
                foreach(var old in Directory.GetFiles(Journals(installation.Root),"journal.json",SearchOption.AllDirectories)){
                    var previous=Read<UpdateJournal>(old);if(previous.State=="RolledBack")CleanupBackups(old,previous);
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
                // Cleanup must never roll back a healthy, verified installation.
                File.WriteAllText(Path.Combine(folder,"cleanup-deferred.txt"),ex.Message);
                progress.Report(new("Update verified; a locked recovery file will be cleaned up on a later update."));
            }
            progress.Report(new("Installation verified",1,1));return new(updated,journalFile,changes.Count+obsolete.Length,identical,journal.BackupBytes,journal.CopiedBytes);
        }catch{
            if(stopped){try{if(journal.Entries.Count>0)await runtime.Stop(installation,CancellationToken.None);await RestoreFiles(journal,journalFile);await runtime.RestartPrevious(installation);}catch(Exception ex){journal.State="RecoveryNeeded";Write(journalFile,journal);File.WriteAllText(Path.Combine(folder,"recovery-error.txt"),ex.ToString());}}
            else {journal.State="RolledBack";Write(journalFile,journal);}
            throw;
        }
    }
    static async Task UpdateManualLinks(string root,string folder,UpdateJournal journal,string journalFile,CancellationToken token)
    {
        var shortcuts=Path.Combine(root,"Shortcuts");
        if(!Directory.Exists(shortcuts))return;
        NoLinks(shortcuts);
        var previous=Path.Combine(root,PreviousManualName);
        var current=Path.Combine(root,ManualName);
        foreach(var path in Directory.EnumerateFiles(shortcuts,"Y2Kable User Manual*.lnk")){
            NoLinks(path);
            if(!Discovery.ShortcutMatches(path,previous,""))continue;
            var before=Hash(path);
            var staged=Path.Combine(folder,Guid.NewGuid().ToString("N")+".lnk");
            try{
                await CopyVerified(path,staged,before,token);
                Discovery.RetargetManual(staged,previous,current);
                if(Hash(path)!=before || !Discovery.ShortcutMatches(staged,current,""))
                    throw new IOException("The manual shortcut changed during setup. Please retry.");
                await Replace(path,staged,Hash(staged),journal,journalFile,token);
            }finally{File.Delete(staged);}
        }
    }
    static List<OwnedFile> PriorOwnership(Installation install,ReleasePackage package)
    {
        var result=new List<OwnedFile>();
        if(OptionalPrograms.Selected(install,"Sender") && install.SenderInstallationRoot is {} senderRoot){
            var prior=Read<Installation>(Path.Combine(senderRoot,"y2kable-installation.json"));
            Discovery.Validate(prior,"Sender");
            if(prior.ManagedByRoot is not null && !Full(prior.ManagedByRoot).Equals(Full(install.Root),StringComparison.OrdinalIgnoreCase))throw new IOException("Stream Sender belongs to another installation.");
            if(!Full(prior.Components["Sender"]).Equals(Full(install.Components["Sender"]),StringComparison.OrdinalIgnoreCase))throw new IOException("Stream Sender's saved location changed.");
            foreach(var file in prior.Files.Where(f=>f.LogicalPath.StartsWith("Programs/Sender/",StringComparison.Ordinal))){
                if(Mutable(file.LogicalPath)||!Full(Target(install,file.LogicalPath)).Equals(Full(file.Target),StringComparison.OrdinalIgnoreCase))throw new IOException("Invalid Sender ownership record.");
                result.Add(file);
            }
        }
        foreach(var file in install.Files){
            if(Mutable(file.LogicalPath)||!(Allowed(file.LogicalPath,"Host")||Allowed(file.LogicalPath,"Client")||Allowed(file.LogicalPath,"Sender"))||
                !Full(Target(install,file.LogicalPath)).Equals(Full(file.Target),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Invalid ownership record. Existing files were preserved.");
            result.Add(file);
        }
        foreach(var group in package.LegacyFiles.Where(f=>OptionalPrograms.InScope(install,f.Path)&&OptionalPrograms.Includes(install,f.Path)&&!Mutable(f.Path)).GroupBy(f=>Target(install,f.Path),StringComparer.OrdinalIgnoreCase)){
            var path=group.Key;if(!File.Exists(path))continue;var hash=Hash(path);
            var match=group.FirstOrDefault(f=>hash.Equals(f.Sha256,StringComparison.OrdinalIgnoreCase));
            if(match is not null)result.Add(new(match.Path,path,match.Sha256,match.Bytes));
        }
        // Old Client-only packages sometimes carried Host tools. Only their own
        // previous manifest and an unchanged hash authorize retiring those files.
        if(install.LegacyManifest is {} legacy){
            using var doc=JsonDocument.Parse(File.ReadAllText(legacy));foreach(var e in doc.RootElement.EnumerateArray()){
                var path=e.GetProperty("Path").GetString()!;if(!OptionalPrograms.InScope(install,path)||!OptionalPrograms.Includes(install,path)||Mutable(path)||!(Allowed(path,"Host")||Allowed(path,"Client")))continue;
                var target=Child(install.Root,path);var hash=e.GetProperty("Sha256").GetString()!;
                if(File.Exists(target)&&Hash(target).Equals(hash,StringComparison.OrdinalIgnoreCase))result.Add(new(path,target,hash,new FileInfo(target).Length));
            }
        }
        return result;
    }
    static async Task Remember(string target,string? after,UpdateJournal journal,string journalFile,CancellationToken token)
    {
        var before=File.Exists(target)?Hash(target):null;string? backup=null;
        if(before is not null){backup=Child(Path.GetDirectoryName(journalFile)!,"Files/"+journal.Entries.Count);Directory.CreateDirectory(Path.GetDirectoryName(backup)!);await CopyVerified(target,backup,before,token);journal.BackupBytes+=new FileInfo(backup).Length;}
        journal.Entries.Add(new(target,before,backup,after));Write(journalFile,journal);
    }
    static async Task Replace(string target,string source,string hash,UpdateJournal journal,string journalFile,CancellationToken token)
    {
        NoLinks(target);Directory.CreateDirectory(Path.GetDirectoryName(target)!);var staged=target+".y2k-update-"+Guid.NewGuid().ToString("N");
        try{await CopyVerified(source,staged,hash,token);await Remember(target,hash,journal,journalFile,token);token.ThrowIfCancellationRequested();File.Move(staged,target,true);journal.CopiedBytes+=new FileInfo(target).Length;}
        finally{if(File.Exists(staged))File.Delete(staged);}
    }
    static async Task CopyVerified(string source,string target,string hash,CancellationToken token)
    {
        NoLinks(source);NoLinks(target);await using(var input=File.OpenRead(source))await using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))await input.CopyToAsync(output,token);
        if(Hash(target)!=hash.ToLowerInvariant())throw new IOException("File verification failed while preparing the update.");
    }
    public async Task Recover(string journalFile,IProgress<InstallProgress> progress)
    {
        var journal=Read<UpdateJournal>(journalFile);ValidateJournal(journal,journalFile);
        if(journal.State=="Complete")throw new IOException("This update already completed.");
        progress.Report(new("Restoring the previous installed version"));await runtime.Stop(journal.Original,CancellationToken.None);await RestoreFiles(journal,journalFile);await runtime.RestartPrevious(journal.Original);
    }
    static void ValidateJournal(UpdateJournal journal,string path)
    {
        NoLinks(path);if(!Inside(path,Journals(journal.Root)))throw new IOException("Recovery record is outside this installation.");
        var allowed=journal.Original.Components.Where(p=>p.Key!="TunarrExe").Select(p=>p.Value).Append(journal.Root).ToArray();
        foreach(var e in journal.Entries){
            NoLinks(e.Target);if(!(journal.Original.OptionalAdditions.Contains("Settings") && InstallationOwnership.Same(e.Target,Path.Combine(InstallationOwnership.ViewerData(journal.Original),"settings-path.json"))) && !allowed.Any(root=>Inside(e.Target,root))&&e.Target!=journal.Original.Components.GetValueOrDefault("TunarrExe")&&!(journal.Original.SenderInstallationRoot is {} senderRoot && Full(e.Target).Equals(Full(Path.Combine(senderRoot,"y2kable-installation.json")),StringComparison.OrdinalIgnoreCase)))throw new IOException("Recovery target is outside its application folders.");
            if(e.Backup is not null&&!Inside(e.Backup,Path.GetDirectoryName(path)!))throw new IOException("Invalid recovery backup.");
        }
    }
    static async Task RestoreFiles(UpdateJournal journal,string path)
    {
        ValidateJournal(journal,path);
        foreach(var e in journal.Entries.AsEnumerable().Reverse()){
            if(File.Exists(e.Target)&&Hash(e.Target)==e.BeforeHash)continue;
            if(File.Exists(e.Target)&&Hash(e.Target)!=e.AfterHash)throw new IOException("A changed file was preserved during recovery: "+e.Target);
            if(e.BeforeHash is null){if(File.Exists(e.Target))File.Delete(e.Target);continue;}
            if(e.Backup is null||!File.Exists(e.Backup)||Hash(e.Backup)!=e.BeforeHash)throw new IOException("A recovery file is missing. Keep this recovery folder.");
            var temp=e.Target+".restore-"+Guid.NewGuid().ToString("N");await CopyVerified(e.Backup,temp,e.BeforeHash,CancellationToken.None);File.Move(temp,e.Target,true);
        }
        journal.State="RolledBack";Write(path,journal);
    }
    static void CleanupBackups(string path,UpdateJournal journal)
    {
        ValidateJournal(journal,path);
        foreach(var e in journal.Entries)if(e.Backup is not null&&File.Exists(e.Backup)&&Hash(e.Backup)==e.BeforeHash)File.Delete(e.Backup);
        var files=Path.Combine(Path.GetDirectoryName(path)!,"Files");if(Directory.Exists(files)&&!Directory.EnumerateFileSystemEntries(files).Any())Directory.Delete(files);
        var prepared=Path.Combine(Path.GetDirectoryName(path)!,"installation.new.json");if(File.Exists(prepared))File.Delete(prepared);
    }
}
