using System.IO.Pipes;
using Y2Kable.AdminTools;
using Y2Kable.Core;
namespace Y2Kable.Server;
public sealed class HybridMaintenanceWorker(ILogger<HybridMaintenanceWorker> log):BackgroundService
{
 protected override async Task ExecuteAsync(CancellationToken stop){
   var store=new ChannelBrandingStore();
   while(!stop.IsCancellationRequested)try{
     using var pipe=new NamedPipeServerStream(HybridMaintenance.PipeName(store.Root),PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
     await pipe.WaitForConnectionAsync(stop);using var reader=new StreamReader(pipe,leaveOpen:true);using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
     using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);timeout.CancelAfter(TimeSpan.FromSeconds(5));
     var command=await reader.ReadLineAsync(timeout.Token);
     if(command!=HybridMaintenance.Command(true)&&command!=HybridMaintenance.Command(false))continue;
     var enabled=command==HybridMaintenance.Command(true);
     try {
        var count=await HybridMaintenance.ReconcileAsync(store,stop,enabled);
        await writer.WriteLineAsync($"OK Offline Mode is {(enabled?"on":"off")}. Updated {count} channel(s).");
     }
     catch(Exception ex)when(!stop.IsCancellationRequested){
        log.LogError(ex,"Offline Mode update failed");
        await writer.WriteLineAsync("Could not confirm Offline Mode. The Host will retry any saved schedule changes.");
     }
   }catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}catch(OperationCanceledException){}catch(IOException ex){log.LogWarning(ex,"Maintenance connection closed");}
 }
}
