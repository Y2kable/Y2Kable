using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Y2Kable.AdminTools;
using Y2Kable.Core;
using Y2Kable.Library;
namespace Y2Kable.Server;

public interface IPortalOperations
{
    Task<AdminSnapshot> DashboardAsync(CancellationToken token);
    Task<PortalOperationResult> RunAsync(string action, Action<string>? progress=null);
    Task<IReadOnlyList<RetainedMedia>> InspectAsync();
    Task ForgetAsync(string[] paths);
}
public sealed record PortalOperationResult(bool Success,string Message);
public sealed record RegisteredFile(string Path,string Folder,string Show,string Title,int? Season,int? Episode,string MediaType);
public sealed record ScanTarget(string SourceId,string LibraryId,string Folder);

public sealed class PortalOperations(NetworkConfig network) : IPortalOperations
{
    private Y2KableRuntimeConfig Runtime=>Y2KableRuntimeConfig.Load(network.RuntimeConfigPath);
    private HttpClient Http()=>new(new SocketsHttpHandler {UseProxy=false}) {BaseAddress=new Uri(network.TunarrBaseUrl),Timeout=TimeSpan.FromSeconds(20)};
    public static bool Inside(string path,string root)=>Path.GetFullPath(path).Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase) ||
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<RegisteredFile> Registered()
    {
        if(!Directory.Exists(network.ProgramCatalogRoot))throw new IOException("The saved Y2Kable catalog is unavailable.");
        var rows=new List<RegisteredFile>();
        // Read the registered catalog, never recursively discover unrelated downloads.
        foreach(var file in Directory.EnumerateFiles(network.ProgramCatalogRoot,"*.json"))
        {
            var m=JsonNode.Parse(File.ReadAllText(file));
            if(m?["Items"] is not JsonArray items || m["Enabled"]?.GetValue<bool>()==false)continue;
            var folder=ProgramMediaLocation.Resolve(network.MediaRoot,m["LibraryRelativePath"]?.GetValue<string>(),m["LibraryFolder"]?.GetValue<string>());
            if(folder is null)throw new IOException("A saved program has an invalid folder location.");
            foreach(var item in items.OfType<JsonObject>())
            {
                if(item["Enabled"]?.GetValue<bool>()==false || item["RelativePath"]?.GetValue<string>() is not {} relative)continue;
                var path=Path.GetFullPath(Path.Combine(folder,relative));
                if(!Inside(path,folder))throw new IOException("A saved file points outside its program folder.");
                var kind=item["Kind"]?.GetValue<int>()??0;
                var season=item["Season"]?.GetValue<int>();var episode=item["Episode"]?.GetValue<int>();
                rows.Add(new(path,folder,m["Title"]?.GetValue<string>()??"Program",item["Title"]?.GetValue<string>()??Path.GetFileNameWithoutExtension(path),
                    season,episode,kind==1?"movies":kind==0&&season.HasValue&&episode.HasValue?"shows":"other_videos"));
            }
        }
        return rows.DistinctBy(r=>r.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public string[] DashboardWarnings {get;private set;}=[];
    public async Task<AdminSnapshot> DashboardAsync(CancellationToken token)
    {
        using var http=Http();
        var channels=await http.GetFromJsonAsync<JsonArray>("/api/channels",token)??throw new IOException("Tunarr returned no channel data.");
        var version="Unknown";
        try {version=(await http.GetFromJsonAsync<JsonObject>("/api/version",token))?["tunarr"]?.GetValue<string>()??version;}catch(HttpRequestException){}
        IReadOnlyList<RegisteredFile> files=[];DashboardWarnings=[];
        try{files=Registered();}catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException){DashboardWarnings=["Library count unavailable: "+ex.Message];}
        var online=files.Any(r=>Directory.Exists(r.Folder));
        var available=files.Count(r=>File.Exists(r.Path));
        var rows=channels.OfType<JsonObject>().OrderBy(c=>c["number"]?.GetValue<int>()??0).Select(c=>
        {
            var sessions=(c["sessions"] as JsonArray)?.OfType<JsonObject>().Sum(s=>s["numConnections"]?.GetValue<int>()??0)??0;
            var count=c["programCount"]?.GetValue<int>()??0;
            var status=sessions>0?"STREAMING":count>0?"SCHEDULED":"EMPTY";
            return new ChannelHealthRow((c["number"]?.GetValue<int>()??0).ToString(),c["name"]?.GetValue<string>()??"Channel",count,sessions,status,"#31C06B") {Id=c["id"]?.GetValue<string>()??""};
        }).ToArray();
        return new(true,version,rows.Length,available,files.Count(r=>Directory.Exists(r.Folder)&&!File.Exists(r.Path)),rows,[],DateTimeOffset.Now);
    }
    public async Task<PortalOperationResult> RunAsync(string action,Action<string>? progress=null)
    {
        progress??=_=>{};
        using var service=new TunarrAdminService();
        (bool Success,string Message) result;
        switch(action)
        {
            case "rearm": case "repair":
                progress("Checking startup and recovering services…"); result=await StartupHelperClient.RepairAsync(Runtime);break;
            case "server": result=await service.StartHouseholdServerAsync();break;
            case "rescan": return await RescanAsync(progress);
            case "playback": return await ResetPlaybackAsync();
            case "player":
                if(FamilyPolicyReceipt.ReadLive(network.FamilyPath) is not null)return new(true,"Y2Kable is already running on this PC.");
                progress("Opening Y2Kable and waiting for the player to respond…");service.StartY2Kable();
                for(var i=0;i<45;i++){await Task.Delay(1000);if(FamilyPolicyReceipt.ReadLive(network.FamilyPath) is not null)return new(true,"Y2Kable is running and receiving Family Controls.");}
                return new(false,"The launch was requested, but the player has not responded. Check Y2Kable on the server PC.");
            default:throw new ArgumentException("Unknown maintenance action.");
        }
        return new(result.Success,result.Message);
    }
    public async Task<PortalOperationResult> ResetPlaybackAsync()
    {
        using var http=Http();
        var sessions=await http.GetFromJsonAsync<JsonObject>("/api/sessions")??throw new IOException("Tunarr did not return stream status.");
        var active=sessions.Where(p=>p.Value is JsonArray a&&a.Count>0).Select(p=>p.Key).ToArray();
        if(active.Length==0)return new(true,"There are no active Tunarr playback sessions to reset.");
        var reset=0;var failures=new List<string>();
        foreach(var id in active)
        {
            using var response=await http.DeleteAsync($"/api/channels/{Uri.EscapeDataString(id)}/sessions");
            if(response.IsSuccessStatusCode){reset++;continue;}
            if(response.StatusCode==HttpStatusCode.NotFound)
            {
                var now=await http.GetFromJsonAsync<JsonObject>("/api/sessions");
                if(now?[id] is not JsonArray a||a.Count==0)continue; // Closed naturally since the snapshot.
            }
            failures.Add($"{id} (HTTP {(int)response.StatusCode})");
        }
        return new(failures.Count==0,$"Reset playback on {reset} channel(s)."+(failures.Count>0?" Could not reset: "+string.Join(", ",failures):" Viewers can reconnect; saved schedules were not changed."));
    }
    public static IReadOnlyList<ScanTarget> PlanScans(IEnumerable<RegisteredFile> files,JsonArray sources)
    {
        var targets=new List<ScanTarget>();
        foreach(var f in files)
        {
            var matches=from s in sources.OfType<JsonObject>()
                        where s["type"]?.GetValue<string>()=="local" && s["mediaType"]?.GetValue<string>()==f.MediaType
                        from l in (s["libraries"] as JsonArray??[]).OfType<JsonObject>()
                        where l["enabled"]?.GetValue<bool>()!=false && l["externalKey"]?.GetValue<string>() is {} root && Inside(f.Path,root)
                        orderby l["externalKey"]!.GetValue<string>().Length descending
                        select new {Source=s,Library=l};
            var match=matches.FirstOrDefault()??throw new IOException($"No matching Tunarr library exists for {f.Show}. Open that program in Admin Tools before rescanning.");
            var libraryRoot=match.Library["externalKey"]!.GetValue<string>();
            // Never widen a request above this registered show's root.
            var folder=Inside(f.Folder,libraryRoot)?f.Folder:libraryRoot;
            targets.Add(new(match.Source["id"]!.GetValue<string>(),match.Library["id"]!.GetValue<string>(),folder));
        }
        return targets.Distinct().ToArray();
    }
    public async Task<PortalOperationResult> RescanAsync(Action<string> progress)
    {
        using var http=Http();
        var files=Registered();
        var sources=await http.GetFromJsonAsync<JsonArray>("/api/media-sources")??throw new IOException("Tunarr libraries are unavailable.");
        var targets=PlanScans(files.Where(f=>Directory.Exists(f.Folder)),sources);
        if(!string.IsNullOrWhiteSpace(network.MediaRoot) && targets.Any(t=>Path.GetFullPath(t.Folder).Equals(Path.GetFullPath(network.MediaRoot),StringComparison.OrdinalIgnoreCase)))
            return new(false,"A registered program uses the entire media root. Put its files in a program folder before rescanning; no broad scan was requested.");
        var done=0;
        foreach(var target in targets)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(30));var token=deadline.Token;
            var basePath=$"/api/media-sources/{target.SourceId}";
            async Task<JsonObject> State()=>await http.GetFromJsonAsync<JsonObject>(basePath+"/all/status",token)??throw new IOException("Scan status unavailable.");
            long previous=0;
            while(true)
            {
                var state=await State();
                if(state["state"]?.GetValue<string>() is "queued" or "in_progress")
                {progress($"{done}/{targets.Count} folders complete. Waiting for Tunarr's current scan…");await Task.Delay(1500,token);continue;}
                var before=await http.GetFromJsonAsync<JsonObject>(basePath,token);
                previous=(before?["libraries"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(l=>l["id"]?.GetValue<string>()==target.LibraryId)?["lastScannedAt"]?.GetValue<long>()??0;
                using var response=await http.PostAsJsonAsync(basePath+$"/libraries/{target.LibraryId}/scan-folder",new{folder=target.Folder},token);
                if(response.StatusCode==HttpStatusCode.Conflict){await Task.Delay(1500,token);continue;}
                response.EnsureSuccessStatusCode();break;
            }
            // Completion is verified from the library scan timestamp, including scans too short to observe running.
            var idleChecks=0;
            while(true)
            {
                await Task.Delay(1500,token);var state=await State();
                progress($"{done}/{targets.Count} folders complete. Scanning {Path.GetFileName(target.Folder)} · {state["percentComplete"]?.GetValue<double>()??0:0}%");
                if(state["state"]?.GetValue<string>() is "queued" or "in_progress")continue;
                var source=await http.GetFromJsonAsync<JsonObject>(basePath,token);
                var timestamp=(source?["libraries"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(l=>l["id"]?.GetValue<string>()==target.LibraryId)?["lastScannedAt"]?.GetValue<long>()??0;
                if(timestamp<=previous && ++idleChecks<6)continue;
                if(timestamp<=previous)throw new IOException($"Tunarr stopped scanning {Path.GetFileName(target.Folder)} without confirming completion. Check Tunarr's scan errors; no broad fallback scan was requested.");
                // Keep the latest timestamp for another folder using this same library.
                var saved=sources.OfType<JsonObject>().Single(s=>s["id"]!.GetValue<string>()==target.SourceId)["libraries"]!.AsArray().OfType<JsonObject>().Single(l=>l["id"]!.GetValue<string>()==target.LibraryId);
                saved["lastScannedAt"]=timestamp;break;
            }
            done++;
        }
        progress("Updating availability for registered content…");
        using var maintenance=Maintenance();var availability=await maintenance.ReconcileAsync(true);
        return new(true,$"Scanned {done} registered folder(s). {availability}");
    }
    private LibraryMaintenance Maintenance()=>new(http:Http(),media:network.MediaRoot,catalog:network.ProgramCatalogRoot,stateRoot:network.LibraryStateRoot);
    public Task<IReadOnlyList<RetainedMedia>> InspectAsync()
    {
        using var maintenance=Maintenance();
        var registered=Registered();var registeredPaths=registered.Select(f=>f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var state=maintenance.Load();var forgotten=state.Forgotten.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing=maintenance.Missing().Where(f=>!forgotten.Contains(f.Path))
            .Concat(registered.Where(f=>Directory.Exists(f.Folder)&&!File.Exists(f.Path)&&!forgotten.Contains(f.Path)).Select(f=>new RetainedMedia(f.Path,f.Show,f.Title,f.Season,f.Episode,[])))
            .DistinctBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).OrderBy(f=>f.Show).ThenBy(f=>f.Season).ThenBy(f=>f.Episode).ToArray();
        return Task.FromResult<IReadOnlyList<RetainedMedia>>(missing);
    }
    public async Task ForgetAsync(string[] paths)
    {
        var selected=paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing=(await InspectAsync()).Where(f=>selected.Contains(f.Path)).ToArray();
        if(selected.Count==0||selected.Count!=missing.Length)throw new ArgumentException("The missing-file selection changed. Inspect again.");
        using var maintenance=Maintenance();await maintenance.ForgetAsync(missing);
    }
}
