using Y2Kable.AdminTools;
namespace Y2Kable.Server;
public sealed class LocalBreakWorker(ILogger<LocalBreakWorker> log):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop) {
        var queue=new LocalBreakQueue();
        while(!stop.IsCancellationRequested) {
            try {
                Directory.CreateDirectory(queue.Root);
                using var owner=new FileStream(Path.Combine(queue.Root,"worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                var probe=CommercialScanner.FindProbe();
                var detector=new NaturalBreakDetector(probe,Path.Combine(Path.GetDirectoryName(probe)!,"ffmpeg.exe")){TimeLimit=TimeSpan.FromMinutes(30)};
                while(!stop.IsCancellationRequested) {
                    var worked=await queue.ScanOneAsync((path,progress,token)=>detector.AnalyzeAsync(path,progress,token),stop);
                    await Task.Delay(worked?TimeSpan.FromSeconds(1):TimeSpan.FromSeconds(15),stop);
                }
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException){log.LogWarning("Local gap worker will retry ({FailureType}).",ex.GetType().Name);}
            try{await Task.Delay(TimeSpan.FromSeconds(20),stop);}catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}
        }
    }
}
