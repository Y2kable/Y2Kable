using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;
using Y2Kable.Library;

namespace Y2Kable.AdminTools;

// Called only when the server's civil UTC offset changes, or at server startup.
// It does not probe Tunarr or monitor playback while the clock is unchanged.
public static class ChannelClockService
{
    public static async Task AdjustAsync(HttpClient http,string catalog,TimeSpan offset,string zone,CancellationToken token=default)
    {
        var folder=ClockScheduleStore.Folder(catalog);
        if(!Directory.Exists(folder))return;
        await ProgramImportService.MutationGate.WaitAsync(token);
        try
        {
            using var gate=LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(catalog)!,"Maintenance"));
            foreach(var file in Directory.EnumerateFiles(folder,"*.json"))
            {
                var state=JsonSerializer.Deserialize<ClockScheduleState>(await File.ReadAllTextAsync(file,token)) ?? throw new IOException("Unreadable channel clock.");
                var minutes=(int)offset.TotalMinutes;
                if(state.OffsetMinutes==minutes && state.TimeZoneId==zone)continue;
                if(state.EventRefreshAfter is not null)
                {
                    // Dated reservations must keep their absolute instant. Ask the event worker
                    // to replan against the new civil clock rather than shifting the whole lineup.
                    ClockScheduleStore.Save(catalog,state.ChannelId,state with {EventRefreshAfter=0});
                    continue;
                }
                var path=$"/api/channels/{state.ChannelId}";
                var current=await http.GetFromJsonAsync<JsonObject>(path,token) ?? throw new IOException("Timed channel unavailable.");
                var programming=await http.GetFromJsonAsync<JsonObject>(path+"/programming",token) ?? throw new IOException("Timed lineup unavailable.");
                var reconciled=ClockScheduleStore.Reconcile(catalog,state.ChannelId,programming["lineup"]!.AsArray())!;
                var adjusted=state.StartTime-(minutes-state.OffsetMinutes)*60000L;
                var actual=current["startTime"]!.GetValue<long>();
                // Accept the completed PUT on retry after a disk-write interruption.
                if(actual!=state.StartTime && actual!=adjusted)adjusted=actual-(minutes-state.OffsetMinutes)*60000L;
                if(actual!=adjusted)
                {
                    var next=ChannelManagerService.Editable(current);next["startTime"]=adjusted;
                    using var response=await http.PutAsJsonAsync(path,next,token);response.EnsureSuccessStatusCode();
                    var verified=await http.GetFromJsonAsync<JsonObject>(path,token);
                    if(verified?["startTime"]?.GetValue<long>()!=adjusted)throw new IOException("Tunarr did not retain the adjusted channel clock.");
                }
                ClockScheduleStore.Save(catalog,state.ChannelId,reconciled with {StartTime=adjusted,OffsetMinutes=minutes,TimeZoneId=zone});
            }
        }
        finally { ProgramImportService.MutationGate.Release(); }
    }
}
