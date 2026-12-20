using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public static class HybridMaintenance
{
    // A pending change survives a Host restart. Only the Host worker writes this file.
    private sealed record Mode(bool Enabled, bool Pending);
    private static readonly SemaphoreSlim Gate = new(1,1);
    static string FilePath(string root) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root))!, "Scheduler", "offline-mode.json");
    private static Mode Read(string root)
    {
        var path=FilePath(root);
        if(!File.Exists(path))return new(false,false);
        try {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Mode>(file) ?? throw new IOException("Cannot read Offline Mode.");
        }
        catch (FileNotFoundException) { return new(false,false); }
        catch (DirectoryNotFoundException) { return new(false,false); }
    }
    public static bool Enabled(string root) => Read(root).Enabled;
    internal static void Save(string root, bool enabled, bool pending)
    {
        var path=FilePath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(tmp,JsonSerializer.Serialize(new Mode(enabled,pending))); File.Move(tmp,path,true); }
        finally { File.Delete(tmp); }
    }
    public static string Command(bool enabled) => enabled ? "offline-mode-on" : "offline-mode-off";
    public static string PipeName(string root)=>"Y2Kable.Hybrid."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())))[..24];
    public static async Task<string> RequestAsync(string root,bool enabled,CancellationToken token=default){
        using var pipe=new NamedPipeClientStream(".",PipeName(root),PipeDirection.InOut,PipeOptions.Asynchronous);
        try{await pipe.ConnectAsync(5000,token);}catch(TimeoutException){throw new IOException("Start the Y2Kable household server and try again.");}
        using var reader=new StreamReader(pipe,leaveOpen:true);using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
        await writer.WriteLineAsync(Command(enabled).AsMemory(),token);var reply=await reader.ReadLineAsync(token);
        if(reply?.StartsWith("OK ",StringComparison.Ordinal)!=true)throw new IOException(reply??"The server closed before confirming Offline Mode.");
        return reply[3..];
    }
    // Only filter scheduling inputs. Editors, exports and On Demand use the original records.
    internal static CommercialItem[] Spots(CommercialLibrary library,string channel,bool offline) =>
        CommercialSelections.ForChannel(library,channel).Where(i=>!offline || i.ArchiveSource is null).ToArray();

    internal static ChannelBranding? LocalBumpers(ChannelBranding? branding) => branding is null ? null :
        branding with { Scheduled=branding.Scheduled.Select(n=>n.OpeningBumper?.ArchiveSource is null ? n : n with{OpeningBumper=null}).ToArray() };

    internal static EventMedia[] LocalBumpers(EventMedia[] media) => media.Select(m=>
        m.Assignment.PreShowBumpers.Length==0 ? m : m with{Assignment=m.Assignment with{
            PreShowBumpers=m.Assignment.PreShowBumpers.Where(b=>b.Video.ArchiveSource is null).ToArray()}}).ToArray();

    internal static bool ContainsRemoteSpot(DatedSchedule dated,CommercialLibrary library,ChannelBranding? branding,IEnumerable<ProgramBumper> bumpers)
    {
        var ids=dated.Prefix.Select(n=>n?["id"]?.ToString()).OfType<string>().ToHashSet();
        return library.Items.Any(i=>i.ArchiveSource!=null && i.TunarrId!=null && ids.Contains(i.TunarrId)) ||
            branding?.Scheduled.Any(n=>n.OpeningBumper is {ArchiveSource:not null} b && ids.Contains(b.TunarrId))==true ||
            bumpers.Any(b=>b.Video.ArchiveSource!=null && ids.Contains(b.Video.TunarrId));
    }

    internal static bool HasArchiveFiller(CommercialLibrary library, string channel, ChannelBranding? branding, IEnumerable<ChannelAssignment> assignments) =>
        assignments.Any(a => a.PreShowBumpers.Any(b => b.Video.ArchiveSource != null)) ||
        branding?.Scheduled.Any(n => n.OpeningBumper?.ArchiveSource != null) == true ||
        CommercialSelections.ForChannel(library,channel,false).Any(i => i.ArchiveSource != null);

    public static async Task<int> ReconcileAsync(ChannelBrandingStore store,CancellationToken token,bool? requested=null)
    {
        await Gate.WaitAsync(token);
        try {
            var mode=Read(store.Root);
            if(requested is bool enabled && enabled!=mode.Enabled) {
                Save(store.Root,enabled,true);
                mode=new(enabled,true);
            }
            if(!mode.Pending)return 0;

            using var service=new ProgramImportService { RebuildForOfflineMode=true, ScheduleBrandingStore=store };
            var plans=await service.RebuildSavedSchedulesAsync(true,null,token,true);
            Save(store.Root,mode.Enabled,false);
            return plans.Count;
        }
        finally { Gate.Release(); }
    }
}
