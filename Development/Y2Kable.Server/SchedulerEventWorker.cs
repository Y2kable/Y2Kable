using Y2Kable.Core;
using Y2Kable.AdminTools;

namespace Y2Kable.Server;

// Read small local clock records; no playback/media polling and no encoder startup.
public sealed class SchedulerEventWorker(ILogger<SchedulerEventWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                var config = Y2KableRuntimeConfig.Load();
                var folder = ClockScheduleStore.Folder(config.ProgramCatalogRoot);
                var branding=new ChannelBrandingStore();
                try { await HybridMaintenance.ReconcileAsync(branding,stoppingToken); }
                catch(Exception ex) when(!stoppingToken.IsCancellationRequested) {
                    logger.LogError(ex,"Offline Mode schedule changes pending. Will retry.");
                }
                var offline=HybridMaintenance.Enabled(branding.Root);
                if(Directory.Exists(branding.Root))foreach(var file in Directory.EnumerateFiles(branding.Root,"*.json")){
                    if(!Guid.TryParse(Path.GetFileNameWithoutExtension(file),out var id))continue;
                    try{var archive=branding.Load(id.ToString())?.Archive;if(archive is null)continue;
                        var changed=archive.AtlasRarity!=null && archive.AtlasRevision!=AtlasLinks.Fingerprint(AtlasLinks.Expand(archive,branding));
                        if(archive.OfflineMode==offline&&!changed&&(archive.Lineup.Count==0&&offline||archive.Origin+archive.Lineup.Sum(ClockScheduleStore.Duration)>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+3600000))continue;
                        using var service=new ProgramImportService();await service.RebuildSavedSchedulesAsync(true,id.ToString(),stoppingToken);}
                    catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){return;}
                    catch(Exception ex){logger.LogError(ex,"Archive schedule refresh failed for {Channel}; saved programming retained.",id);}
                }
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder,"*.json"))
                {
                    var state = ClockScheduleStore.Load(config.ProgramCatalogRoot, Path.GetFileNameWithoutExtension(file));
                    if (state?.EventRefreshAfter is not long due || due > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) continue;
                    try
                    {
                        using var service = new ProgramImportService();
                        await service.RebuildSavedSchedulesAsync(true, state.ChannelId, stoppingToken);
                        logger.LogInformation("Refreshed dated events for channel {Channel}.",state.ChannelId);
                    }
                    catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { return; }
                    catch(Exception ex) { logger.LogError(ex,"Could not refresh dated channel {Channel}; other channels will still be checked.",state.ChannelId); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex,"Dated schedule refresh failed; previous programming retained. Will retry."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
