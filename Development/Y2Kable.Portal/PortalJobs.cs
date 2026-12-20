using System.Text.Json;
namespace Y2Kable.Server;
public sealed record PortalJob(string Id,string Action,string State,string Message,DateTimeOffset StartedAt,DateTimeOffset? FinishedAt=null);
public sealed class PortalJobs
{
    private readonly object gate=new();
    private readonly string path;
    private PortalJob? current;
    public PortalJobs(string folder)
    {
        path=Path.Combine(folder,"portal-operation.json");
        if(File.Exists(path))
        {
            current=JsonSerializer.Deserialize<PortalJob>(File.ReadAllText(path));
            if(current?.State=="running") { current=current with {State="interrupted",Message="The portal restarted before this operation finished. Check status before retrying.",FinishedAt=DateTimeOffset.UtcNow}; Save(); }
        }
    }
    public PortalJob? Current { get {lock(gate)return current;} }
    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp=path+".tmp"; File.WriteAllText(tmp,JsonSerializer.Serialize(current)); File.Move(tmp,path,true);
    }
    public PortalJob Start(string action,Func<Action<string>,Task<PortalOperationResult>> run)
    {
        lock(gate)
        {
            if(current?.State=="running")throw new InvalidOperationException("A maintenance operation is already running.");
            current=new(Guid.NewGuid().ToString("N"),action,"running","Starting…",DateTimeOffset.UtcNow);Save();
            var started=current;
            _=Task.Run(async()=>
            {
                PortalOperationResult result;
                try {result=await run(message=>{lock(gate){current=current! with {Message=message};Save();}});}
                catch(Exception ex){result=new(false,ex.Message);}
                lock(gate){current=current! with {State=result.Success?"succeeded":"failed",Message=result.Message,FinishedAt=DateTimeOffset.UtcNow};Save();}
            });
            return started;
        }
    }
}
