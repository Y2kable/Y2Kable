using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public sealed record LocalBreakJob(string Path, string Show, string Title, string Generation)
{
    public string State { get; init; } = "Queued";
    public string Progress { get; init; } = "";
    public DateTimeOffset RetryAfter { get; init; }
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.UtcNow;
    public int Attempts { get; init; }
}
public sealed class LocalBreakQueue
{
    public string Root { get; }
    public LocalBreakQueue(string? catalog = null) => Root = System.IO.Path.Combine(catalog ?? Y2KableRuntimeConfig.Load().ProgramCatalogRoot, "Local Breaks");
    string FileFor(string path) => System.IO.Path.Combine(Root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).ToUpperInvariant()))) + ".json");
    public LocalBreakJob? Load(string path) => Read(FileFor(path));
    static LocalBreakJob? Read(string file) {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<LocalBreakJob>(File.ReadAllText(file)) : null; }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public LocalBreakJob[] Jobs() => Directory.Exists(Root) ? Directory.EnumerateFiles(Root,"*.json").Select(Read).OfType<LocalBreakJob>().ToArray() : [];
    LocalBreakJob Change(string path, Func<LocalBreakJob?,LocalBreakJob> change) {
        Directory.CreateDirectory(Root);
        var file=FileFor(path);
        using var gate=new FileStream(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var next=change(Read(file)); var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(next));File.Move(temp,file,true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
        return next;
    }
    public void Enqueue(string path,string show,string title,bool retry=false) => Change(path,old=>
        old is not null && (!retry || old.State=="Scanning") ? old : new(System.IO.Path.GetFullPath(path),show,title,Guid.NewGuid().ToString("N")));
    public void Update(LocalBreakJob job,Func<LocalBreakJob,LocalBreakJob> change) => Change(job.Path,old=>old?.Generation==job.Generation ? change(old) with{Updated=DateTimeOffset.UtcNow} : old??job);
    public async Task<bool> ScanOneAsync(Func<string,IProgress<string>,CancellationToken,Task<NaturalBreakMetadata?>> analyze,CancellationToken stop) {
        var next=Jobs().Where(j=>(j.State!="Ready" || NaturalBreakMetadata.Load(j.Path) is null) && j.RetryAfter<=DateTimeOffset.UtcNow).OrderBy(j=>j.Attempts).ThenBy(j=>j.Updated).FirstOrDefault();
        if(next is null)return false;
        if(NaturalBreakMetadata.Load(next.Path) is not null){Update(next,j=>j with{State="Ready",Progress="Saved results available"});return true;}
        Update(next,j=>j with{State="Scanning",Attempts=j.Attempts+1,Progress="Starting"});
        var last=DateTimeOffset.MinValue;
        try {
            var result=await analyze(next.Path,new InlineProgress(message=>{
                if(DateTimeOffset.UtcNow-last<TimeSpan.FromSeconds(5))return;
                last=DateTimeOffset.UtcNow;Update(next,j=>j with{Progress=message});
            }),stop);
            stop.ThrowIfCancellationRequested();
            if(result is null)throw new IOException("Scan did not complete");
            Update(next,j=>j with{State="Ready",Progress="Ready for the next schedule rebuild",RetryAfter=default});
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){Update(next,j=>j with{State="Queued",Progress="Waiting for host to resume",RetryAfter=default});throw;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception){
            Update(next,j=>j with{State="Retrying",Progress="Scan could not finish. Host will retry; you can also retry below.",RetryAfter=DateTimeOffset.UtcNow.AddMinutes(Math.Min(60,Math.Pow(2,Math.Min(j.Attempts,6))))});
        }
        return true;
    }
    sealed class InlineProgress(Action<string> action):IProgress<string>{public void Report(string value)=>action(value);}
}
public static class BreakScanExplanation
{
    public const string Text="Your program is imported first so you can start watching. The Host service checks for natural commercial breaks afterward in the background and saves the results. You can close Admin Tools. See each program's progress under Filler / Ads > Natural Breaks. Completed results are used on the next schedule rebuild when natural-break ads are enabled. Keep the host PC and Host service running; unfinished scans resume when they start again.";
}
