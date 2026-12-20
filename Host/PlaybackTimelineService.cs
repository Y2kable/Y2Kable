using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO;
using Y2Kable.Core;
namespace Y2Kable;

public sealed class PlaybackTimelineService(Y2KableRuntimeConfig runtime):IDisposable
{
    private readonly HttpClient http=new(){Timeout=TimeSpan.FromSeconds(15)};
    private readonly SemaphoreSlim gate=new(1);
    private readonly Dictionary<string,(DateTime At,long Stamp,JsonElement Channel,JsonElement Programming)> cache=[];
    public async Task<PlaybackTimeline> GetAsync(string id,DateTimeOffset from,DateTimeOffset to,CancellationToken token=default)
    {
        if(!Guid.TryParse(id,out _)||to<=from||to-from>TimeSpan.FromHours(12))throw new ArgumentException("Invalid playback window.");
        var savedBranding=await Task.Run(()=>new ChannelBrandingStore().Load(id),token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(savedBranding?.Archive is {} archive)
        {
            var remote=archive.Timeline(id,from.ToUnixTimeMilliseconds(),to.ToUnixTimeMilliseconds());
            return remote with{Segments=remote.Segments.Select(s=>s.Path is not null&&!(Uri.TryCreate(s.Path,UriKind.Absolute,out var u)&&u.Scheme is "http" or "https")?s with{Path="/api/v1/archive/"+id+"/"+s.Id}:s).ToArray()};
        }
        var file=Path.Combine(runtime.TunarrRoot,"channel-lineups",id+".json");var stamp=File.Exists(file)?File.GetLastWriteTimeUtc(file).Ticks:0;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(!cache.TryGetValue(id,out var saved)||saved.Stamp!=stamp||DateTime.UtcNow-saved.At>TimeSpan.FromSeconds(15))
            {
                using var c=JsonDocument.Parse(await http.GetStringAsync(runtime.TunarrBaseUrl+"/api/channels/"+id,token).ConfigureAwait(false));
                using var p=JsonDocument.Parse(await http.GetStringAsync(runtime.TunarrBaseUrl+"/api/channels/"+id+"/programming",token).ConfigureAwait(false));
                cache[id]=saved=(DateTime.UtcNow,stamp,c.RootElement.Clone(),p.RootElement.Clone());
            }
            return await Task.Run(()=>{
                var branding=savedBranding;
                var library=new CommercialLibraryStore().Load();
                var ads=library.Items.Select(i=>i.TunarrId).OfType<string>().ToHashSet();
                var bumpers=(branding?.Scheduled.Select(n=>n.OpeningBumper?.TunarrId).OfType<string>()??[]).ToHashSet();
                var hash=ClockScheduleStore.Hash(JsonNode.Parse(saved.Programming.GetProperty("lineup").GetRawText())!.AsArray());
                var clock=ClockScheduleStore.Load(runtime.ProgramCatalogRoot,id);
                var timeline=PlaybackTimeline.Build(id,hash+":"+saved.Channel.GetProperty("startTime"),saved.Channel,saved.Programming,from.ToUnixTimeMilliseconds(),to.ToUnixTimeMilliseconds(),ads,bumpers,clock?.LineupHash==hash?clock.Networks:null);
                timeline=RemoteFillerSources.Apply(timeline,RemoteFillerSources.ForChannel(id,branding,library,runtime.ProgramCatalogRoot));
                var catalog=GuideMetadataCatalog.Load(runtime.ProgramCatalogRoot,runtime.MediaRoot);var raw=saved.Programming.GetProperty("programs");
                return timeline with{Programs=timeline.Programs.Select(parent=>{
                    if(!raw.TryGetProperty(parent.Id,out var item)||!item.TryGetProperty("program",out var info))return parent;
                    var titles=catalog.ResolveTitles(info,parent.ShowName,parent.Title);
                    return parent with{ShowName=titles.Show,Title=titles.Title,Description=catalog.ResolveSummary(info,titles.Show,parent.Description),CropTo43=catalog.ResolveCrop(info,titles.Show),UseItemTitle=catalog.UsesItemTitle(info,titles.Show)};
                }).ToArray()};
            },token).ConfigureAwait(false);
        }
        finally{gate.Release();}
    }
    public void Dispose(){http.Dispose();}
}
