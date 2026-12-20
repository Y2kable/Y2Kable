using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public interface IRemovalRuntime
{
    Task Stop(RemovalPlan plan,CancellationToken token);
    void RemoveIntegration(RemovalPlan plan);
}
public sealed record RemovalMove(string Path,string Staged,string Hash);
public sealed class RemovalJournal
{
    public string State {get;set;}="Preparing";
    public string Operation {get;set;}=Guid.NewGuid().ToString("N");
    public RemovalPlan Plan {get;set;}=null!;
    public List<RemovalMove> Moves {get;set;}=[];
    public string? Error {get;set;}
}
public sealed class RemovalEngine(IRemovalRuntime runtime)
{
    public Action<int>? AfterStaged {get;set;}
    public async Task<string> Execute(RemovalPlan plan,string journalFile,IProgress<string> progress,CancellationToken token)
    {
        if(File.Exists(journalFile))throw new IOException("Use recovery for the existing removal record.");
        // No irreversible work until every source has been inspected again.
        foreach(var f in plan.Files){NoLinks(f.Path);if(File.Exists(f.Path)&&Hash(f.Path)!=f.Sha256)throw new IOException("A file changed since review: "+f.Path);}
        var journal=new RemovalJournal{Plan=plan};Write(journalFile,journal);
        try{
            // Keep the original record byte-for-byte, including malformed legacy
            // records recovered by tester discovery, before writing a receipt.
            var originalRecord=Path.Combine(plan.Installation.Root,"y2kable-installation.json");
            if(File.Exists(originalRecord)){NoLinks(originalRecord);File.Copy(originalRecord,Path.Combine(Path.GetDirectoryName(journalFile)!,"installation-before.json"));}
            Write(Path.Combine(plan.Installation.Root,"y2kable-installation.json"),plan.Installation with{State="Removing",PendingRemoval=Full(journalFile)});
            progress.Report("Closing this installation's applications…");await runtime.Stop(plan,token);
            foreach(var f in plan.Files){
                // Leave the installed recovery entry point launchable until
                // every other file and Windows entry has been handled.
                if(Path.GetFileName(f.Path)==InstallationOwnership.UninstallerName(plan.Installation.Role))continue;
                token.ThrowIfCancellationRequested();NoLinks(f.Path);if(!File.Exists(f.Path))continue;
                if(Hash(f.Path)!=f.Sha256)throw new IOException("A file changed during removal: "+f.Path);
                var move=new RemovalMove(f.Path,f.Path+".y2kable-remove-"+journal.Operation,f.Sha256);
                NoLinks(move.Staged);if(File.Exists(move.Staged))throw new IOException("A removal recovery file already exists.");
                journal.Moves.Add(move);Write(journalFile,journal);File.Move(move.Path,move.Staged);
                progress.Report($"Preparing removal: {journal.Moves.Count} of {plan.Files.Length}");AfterStaged?.Invoke(journal.Moves.Count);
            }
            token.ThrowIfCancellationRequested();journal.State="Committing";Write(journalFile,journal);
        }catch(Exception ex){
            journal.Error=ex.Message;try{Rollback(journal,journalFile);}catch(Exception restore){journal.State="RecoveryNeeded";journal.Error=ex.Message+" / "+restore.Message;Write(journalFile,journal);}throw;
        }
        Finish(journal,journalFile,progress);return journalFile;
    }
    public void Recover(string journalFile,IProgress<string> progress)
    {
        var journal=Read<RemovalJournal>(journalFile);Validate(journal);
        if(journal.State is "Complete" or "RolledBack")return;
        if(journal.State is "Committing" or "CleanupNeeded")Finish(journal,journalFile,progress);
        else Rollback(journal,journalFile);
    }
    static void Validate(RemovalJournal j)
    {
        if(!Guid.TryParseExact(j.Operation,"N",out _))throw new IOException("Invalid removal recovery identity.");
        foreach(var m in j.Moves){
            if(m.Staged!=m.Path+".y2kable-remove-"+j.Operation||!j.Plan.Files.Any(f=>f.Path==m.Path&&f.Sha256==m.Hash))throw new IOException("Invalid removal recovery path.");
            var i=j.Plan.Installation;
            bool application=i.Files.Any(f=>f.Target==m.Path&&f.Sha256==m.Hash&&Allowed(f.LogicalPath,i.Role)&&!Mutable(f.LogicalPath)&&InstallationOwnership.Same(Target(i,f.LogicalPath),m.Path));
            bool data=j.Plan.Mode==RemovalMode.RemoveData&&j.Plan.Data.Any(d=>RemovalPlanner.CanonicalData(i,d,m.Path));
            var name=Path.GetFileName(m.Path);var connectionNames=new[]{"connection.json","client-identity.json","connection-preferences.json","enrollment.json"};
            bool connection=j.Plan.Mode==RemovalMode.TestClient&&i.Role=="Client"&&InstallationOwnership.Same(Path.GetDirectoryName(m.Path)!,InstallationOwnership.ViewerData(i))&&connectionNames.Any(n=>name==n||name==n+".bak"||name==n+".previous"||name.StartsWith(n+".",StringComparison.Ordinal)&&name.EndsWith(".tmp",StringComparison.Ordinal));
            if(!application&&!data&&!connection)throw new IOException("A recovery target is outside this installation's owned files and data.");
            NoLinks(m.Path);NoLinks(m.Staged);
        }
    }
    static void Rollback(RemovalJournal j,string file)
    {
        Validate(j);
        foreach(var m in j.Moves.AsEnumerable().Reverse()){
            if(!File.Exists(m.Staged))continue;
            if(File.Exists(m.Path)||Hash(m.Staged)!=m.Hash)throw new IOException("A changed file was preserved. Recovery needs attention: "+m.Path);
            File.Move(m.Staged,m.Path);
        }
        Write(Path.Combine(j.Plan.Installation.Root,"y2kable-installation.json"),j.Plan.Installation);
        j.State="RolledBack";Write(file,j);
    }
    void Finish(RemovalJournal j,string file,IProgress<string> progress)
    {
        try{
            Validate(j);
            progress.Report("Removing selected files and Windows shortcuts…");
            // Metadata is retained as an explicit reinstall receipt, including
            // after data removal. It contains no connection credentials or PINs.
            var i=j.Plan.Installation;var receipt=i with{InstallationId=InstallationOwnership.Id(i),State=j.Plan.Mode==RemovalMode.TestClient?"TestReset":"Removed",PendingRemoval=null,RetainedData=j.Plan.Mode!=RemovalMode.RemoveData,DataLocations=j.Plan.Data};
            runtime.RemoveIntegration(j.Plan);
            foreach(var m in j.Moves){NoLinks(m.Staged);if(!File.Exists(m.Staged))continue;if(Hash(m.Staged)!=m.Hash)throw new IOException("A recovery file changed and was kept: "+m.Staged);File.Delete(m.Staged);}
            Write(Path.Combine(i.Root,"y2kable-installation.json"),receipt);
            foreach(var f in j.Plan.Files.Where(f=>Path.GetFileName(f.Path)==InstallationOwnership.UninstallerName(i.Role))){NoLinks(f.Path);if(!File.Exists(f.Path))continue;if(Hash(f.Path)!=f.Sha256)throw new IOException("The uninstaller changed and was kept.");File.Delete(f.Path);}
            j.State="Complete";j.Error=null;Write(file,j);
            // Never recursively delete a selected root. Empty application
            // directories may be removed; retained data/unknown files win.
            foreach(var dir in j.Moves.Select(m=>Path.GetDirectoryName(m.Path)!).Distinct().OrderByDescending(p=>p.Length)){
                try{NoLinks(dir);if(Inside(dir,i.Root)&&Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir,false);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }catch(Exception ex){j.State="CleanupNeeded";j.Error=ex.Message;Write(file,j);throw new IOException("Removal needs another attempt. Recovery record: "+file+". "+ex.Message,ex);}
    }
}
