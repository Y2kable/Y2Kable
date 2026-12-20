using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
namespace Y2Kable;

// Small, bounded background log. Callers supply IDs and measurements, never URLs
// or credentials. Failure to write diagnostics must not interrupt television.
internal static class PlaybackDiagnostics
{
    private static readonly Channel<string> queue=Channel.CreateBounded<string>(new BoundedChannelOptions(512){FullMode=BoundedChannelFullMode.DropOldest,SingleReader=true});
    private static readonly string run=Guid.NewGuid().ToString("N");
    private static readonly string version=Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion??Assembly.GetExecutingAssembly().GetName().Version?.ToString()??"unknown";
    private static readonly Task writer=Task.Run(WriteLoop);
    public static void Write(string name,object? detail=null)
    {try{queue.Writer.TryWrite(JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,run,version,name,detail}));}catch{}}
    private static async Task WriteLoop()
    {
        var product=Assembly.GetExecutingAssembly().GetName().Name=="Y2Kable.Client"?"Y2Kable Client":"Y2Kable";
        var folder=Path.Combine(PortableDataPaths.LocalData(),product,"Logs");
        var path=Path.Combine(folder,"playback.jsonl");
        await foreach(var line in queue.Reader.ReadAllAsync())try{
            Directory.CreateDirectory(folder);
            if(File.Exists(path)&&new FileInfo(path).Length>2*1024*1024){
                if(File.Exists(path+".1"))File.Move(path+".1",path+".2",true);File.Move(path,path+".1",true);
            }
            await File.AppendAllTextAsync(path,line+Environment.NewLine);
        }catch{ /* Disk full, unavailable or another instance rotating. */ }
    }
}
