using Y2Kable.AdminTools;
namespace Y2Kable.Server;

// One startup attempt with bounded retries while the media engine starts. A receipt
// makes starter content user-owned after provisioning, including deliberate deletion.
public sealed class StarterChannelWorker(ILogger<StarterChannelWorker> log):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken);
        for(int attempt=0;attempt<12&&!stoppingToken.IsCancellationRequested;attempt++){
            try{
                using var manager=new ChannelManagerService();
                var seeds=Path.Combine(AppContext.BaseDirectory,"Starter Channels");
                await manager.ProvisionXtremeAsync(Path.Combine(seeds,"Xtreme"));
                await manager.ProvisionPixelAsync(Path.Combine(seeds,"PIXEL"));
                await manager.ProvisionCartoonClubhouseAsync(Path.Combine(seeds,"Cartoon Clubhouse"));
                return;
            }
            catch(Exception ex) when(ex is System.Text.Json.JsonException or ArgumentException){log.LogError("Starter channel package could not be read: {Reason}",ex.Message);return;}
            catch(Exception ex) when(ex is IOException or HttpRequestException or OperationCanceledException){log.LogWarning("Starter channel waiting for host: {Reason}",ex.Message);}
            await Task.Delay(TimeSpan.FromSeconds(10),stoppingToken);
        }
    }
}
