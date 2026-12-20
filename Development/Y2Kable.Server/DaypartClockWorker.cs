using Y2Kable.AdminTools;
using Y2Kable.Core;

namespace Y2Kable.Server;

public sealed class DaypartClockWorker(ILogger<DaypartClockWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? applied=null;
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            TimeZoneInfo.ClearCachedData();
            var zone=TimeZoneInfo.Local;
            var offset=zone.GetUtcOffset(DateTimeOffset.UtcNow);
            var signature=zone.Id+"|"+offset.TotalMinutes;
            if(signature==applied)continue;
            try
            {
                var config=Y2KableRuntimeConfig.Load();
                using var http=new HttpClient{BaseAddress=new Uri(config.TunarrBaseUrl),Timeout=TimeSpan.FromSeconds(15)};
                await ChannelClockService.AdjustAsync(http,config.ProgramCatalogRoot,offset,zone.Id,stoppingToken);
                applied=signature;
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { return; }
            catch(Exception ex) { logger.LogError(ex,"Time-of-day channel clocks could not be adjusted. Saved settings were preserved."); }
        } while(await timer.WaitForNextTickAsync(stoppingToken));
    }
}
