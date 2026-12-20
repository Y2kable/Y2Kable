using System.IO.Pipes;
using System.Text.Json;
using Y2Kable.AdminTools;
namespace Y2Kable.Server;

public sealed class FamilyAdminPipe(string pipeName,FamilySettingsStore store,HouseholdServerIdentity identity,
    ClientConnections connections):BackgroundService
{
    FamilyDeviceStatus[] Devices()
    {
        var clients=JsonSerializer.Deserialize<FamilyDeviceStatus[]>(JsonSerializer.Serialize(connections.PublicStatus()),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
        var receipt=FamilyPolicyReceipt.ReadLive(store.FilePath);
        bool online=receipt!=null;
        if(!online){
            try{receipt=JsonSerializer.Deserialize<FamilyPolicyReceipt>(File.ReadAllText(FamilyPolicyReceipt.FilePath(store.FilePath)));}
            catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){return clients;}
        }
        if(receipt?.ProfileId!=identity.ProfileId)return clients;
        return clients.Concat(new[]{new FamilyDeviceStatus("host",identity.ProfileId,Environment.MachineName,Environment.MachineName,online,receipt.SeenAt,
            receipt.Revision==store.Load().Revision && receipt.Error is null && (!store.Load().Clients.Any(c=>c.Id==identity.ProfileId && c.LocalPlayback) || receipt.PlaybackMode=="Local"),"live","host",receipt.WebRoute,receipt.AppliedWebOverride)}).ToArray();
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while(!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var pipe=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stoppingToken);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);timeout.CancelAfter(TimeSpan.FromSeconds(5));
                FamilyPipeResponse response;
                try
                {
                    var request=await FamilyPipeProtocol.Read<FamilyPipeRequest>(pipe,timeout.Token);
                    if(request.Operation=="save")
                    {
                        var settings=request.Settings??throw new ArgumentException("Missing family settings.");
                        var devices=Devices();
                        if(devices.Any(d=>!settings.Clients.Any(c=>c.Id==d.ProfileId)))
                            throw new InvalidOperationException("Disconnect a paired PC in the web portal before removing its profile.");
                        // Hostnames come from registration, never an old profile snapshot.
                        settings=settings with{Clients=settings.Clients.Select(c=>devices.FirstOrDefault(d=>d.ProfileId==c.Id) is { } d
                            ? c with{ComputerName=d.ComputerName}:c).ToList()};
                        store.Save(settings,request.Revision??"");
                    }
                    else if(request.Operation=="player")
                    {
                        var report=request.Player??throw new ArgumentException("Missing player status.");
                        using var process=System.Diagnostics.Process.GetProcessById(report.ProcessId);
                        if(Math.Abs((process.StartTime.ToUniversalTime()-report.ProcessStartedAt.UtcDateTime).TotalSeconds)>1)throw new ArgumentException("Player changed.");
                        var receipt=new FamilyPolicyReceipt(report.ProcessId,report.ProcessStartedAt,DateTimeOffset.UtcNow,identity.ProfileId,
                            report.Revision,report.KidMode,report.BedtimeBlocked){DirectPlay=report.DirectPlay,PlaybackMode=report.PlaybackMode,Aux3=report.Aux3,WebRoute=report.WebRoute,AppliedWebOverride=report.AppliedWebOverride};
                        var path=FamilyPolicyReceipt.FilePath(store.FilePath);var temp=path+".tmp";
                        File.WriteAllText(temp,JsonSerializer.Serialize(receipt));File.Move(temp,path,true);
                    }
                    else if(request.Operation!="get")throw new ArgumentException("Unknown family settings action.");
                    response=new(new(store.Load(),identity,Devices()));
                }
                catch(Exception ex) when(ex is IOException or ArgumentException or InvalidOperationException or JsonException)
                {response=new(Error:ex.Message);}
                await FamilyPipeProtocol.Write(pipe,response,timeout.Token);
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception ex) when(ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {try{await Task.Delay(250,stoppingToken);}catch(OperationCanceledException){break;}}
        }
    }
}
