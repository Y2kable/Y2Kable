using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class NetworkBumperService(ChannelBrandingStore store)
{
    public async Task<NetworkBumper> PrepareAsync(string source, CancellationToken token=default)
    {
        if(Uri.TryCreate(source,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https"){
            var videos=await ArchiveCatalog.Load(source,token);
            if(videos.Length!=1)throw new IOException("Choose an individual Archive video link for this bumper.");
            var scannedRemote=await new CommercialScanner(CommercialScanner.FindProbe()).ScanArchiveVideosAsync(new("",[],[]),videos,token:token);
            var remoteItem=scannedRemote.Items.Single();
            if(!remoteItem.Ready||remoteItem.DurationMs>3600000)throw new IOException("Choose a playable opening video no longer than one hour.");
            return await PrepareArchiveAsync(remoteItem.ArchiveSource!,remoteItem.Title,remoteItem.DurationMs,token);
        }
        var asset=await store.Bumpers.ImportAsync(source,token);
        var path=store.Bumpers.PathFor(asset);
        var scanned=await new CommercialScanner(CommercialScanner.FindProbe()).ScanAsync(new("",[],[]),Path.GetDirectoryName(path)!,token:token);
        var item=scanned.Items.SingleOrDefault(i=>i.Path.Equals(path,StringComparison.OrdinalIgnoreCase));
        if(item is not {Ready:true} || item.DurationMs>3600000)throw new IOException("Choose a readable opening video no longer than one hour.");
        if(new PlaybackSettingsStore().Load().DirectPlay && !item.CopyCandidate)
            throw new IOException("This opening video needs conversion for Direct Play. Choose an H.264/AAC copy.");
        using var http=new HttpClient{BaseAddress=new Uri(Y2KableRuntimeConfig.Load().TunarrBaseUrl),Timeout=TimeSpan.FromSeconds(20)};
        var sources=await http.GetFromJsonAsync<JsonArray>("/api/media-sources",token) ?? [];
        var existing=sources.FirstOrDefault(s=>s?["type"]?.ToString()=="local" && s["mediaType"]?.ToString()=="other_videos" &&
            (s["paths"] as JsonArray ?? []).Any(p=>string.Equals(p?.ToString(),store.Bumpers.Root,StringComparison.OrdinalIgnoreCase)));
        var sourceId=existing?["id"]?.ToString();
        if(sourceId is null)
        {
            using var created=await http.PostAsJsonAsync("/api/media-sources",new{type="local",name="Y2Kable Network Bumpers",mediaType="other_videos",paths=new[]{store.Bumpers.Root},pathReplacements=Array.Empty<object>()},token);
            created.EnsureSuccessStatusCode();sourceId=(await created.Content.ReadFromJsonAsync<JsonObject>(token))?["id"]?.ToString()
                ?? throw new IOException("Tunarr could not register the opening video.");
        }
        var triggered=new HashSet<string>();
        // Bounded indexing only when the user saves a newly selected video. No startup monitoring.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            while(true)
            {
                var current=await http.GetFromJsonAsync<JsonObject>("/api/media-sources/"+sourceId,timeout.Token);
                foreach(var lib in current?["libraries"] as JsonArray ?? [])
                {
                    var libId=lib!["id"]!.ToString();
                    var programs=await http.GetFromJsonAsync<JsonArray>($"/api/media-libraries/{libId}/programs",timeout.Token) ?? [];
                    var match=programs.FirstOrDefault(p=>p?["program"]?["state"]?.ToString()=="ok" &&
                        string.Equals(p["program"]?["externalId"]?.ToString(),path,StringComparison.OrdinalIgnoreCase));
                    if(match?["id"] is {} id && match["duration"]?.GetValue<double>() is >0 and <=3600000)
                        return new(asset,Path.GetFileNameWithoutExtension(source),id.ToString(),match["duration"]!.GetValue<double>());
                    if(triggered.Add(libId))
                    {
                        using var scan=await http.PostAsync($"/api/media-sources/{sourceId}/libraries/{libId}/scan?forceScan=true",null,timeout.Token);
                        scan.EnsureSuccessStatusCode();
                    }
                }
                await Task.Delay(1000,timeout.Token);
            }
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        { throw new IOException("Tunarr has not finished reading the opening video. The channel was not changed. Try saving again shortly."); }
    }
    internal async Task StageArchiveAsync(ArchiveMedia remote,string title,double duration,CancellationToken token=default)
    {
        var fallback=await ArchivePlaceholder(remote,title,duration,token);
        await store.Bumpers.ImportAsync(fallback,token);
    }
    public async Task<NetworkBumper> PrepareArchiveAsync(ArchiveMedia remote,string title,double duration,CancellationToken token=default)
    {
        var fallback=await ArchivePlaceholder(remote,title,duration,token);
        var registered=await PrepareAsync(fallback,token);
        return registered with{Title=title,DurationMs=duration,ArchiveSource=remote};
    }

    private async Task<string> ArchivePlaceholder(ArchiveMedia remote,string title,double duration,CancellationToken token)
    {
        remote.Validate();if(!double.IsFinite(duration)||duration<1000||duration>3600000)throw new IOException("Choose a playable opening video no longer than one hour.");
        var item=new CommercialItem(remote.Id,remote.Url,title,0,0,duration,"Archive","stream","Ready",[]){ArchiveSource=remote};
        return await ArchiveFillerRegistration.Prepare(item,Path.GetDirectoryName(store.Root)!,token);
    }
}
