using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.Library;

public sealed record RetainedMedia(string Path, string Show, string Title, int? Season, int? Episode, string[] Channels);
public sealed class RetainedChannel
{
    public JsonArray Original { get; set; } = [];
    public JsonArray Active { get; set; } = [];
    public JsonObject Programs { get; set; } = new();
    public bool NeedsReview { get; set; }
}
public sealed class MaintenanceState
{
    public int Version { get; set; } = 1;
    public DateTimeOffset CheckedAt { get; set; }
    public Dictionary<string, RetainedChannel> Channels { get; set; } = [];
    public List<RetainedMedia> Retained { get; set; } = [];
    public List<string> Forgotten { get; set; } = [];
}
public sealed class LibraryMaintenance : IDisposable
{
    public static string DefaultMediaRoot => Y2Kable.Core.Y2KableRuntimeConfig.Load().MediaRoot;
    public static string DefaultCatalog => Y2Kable.Core.Y2KableRuntimeConfig.Load().ProgramCatalogRoot;
    public static string DefaultStateRoot => Path.Combine(Path.GetDirectoryName(DefaultCatalog)!, "Maintenance");
    private readonly HttpClient _http;
    private readonly string _media, _catalog, _root;
    private string StatePath => Path.Combine(_root, "retained.json");
    public LibraryMaintenance(HttpClient? http = null, string? media = null, string? catalog = null, string? stateRoot = null)
    {
        var config = Y2KableRuntimeConfig.Load();
        media ??= config.MediaRoot;
        catalog ??= config.ProgramCatalogRoot;
        _http = http ?? new() { BaseAddress = new Uri(config.TunarrBaseUrl), Timeout = TimeSpan.FromSeconds(15) };
        _media = string.IsNullOrWhiteSpace(media) ? "" : Path.GetFullPath(media); _catalog = catalog;
        _root = stateRoot ?? Path.Combine(Path.GetDirectoryName(catalog)!, "Maintenance");
    }
    public static FileStream Lock(string root)
    { Directory.CreateDirectory(root); return new(Path.Combine(root, "library.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
    public MaintenanceState Load()
    {
        var state = File.Exists(StatePath) ? JsonSerializer.Deserialize<MaintenanceState>(File.ReadAllText(StatePath)) ?? throw new IOException("Unreadable retained-library record.") : new();
        if (state.Version != 1) throw new IOException("Unsupported retained-library record. Nothing changed.");
        return state;
    }
    private void Save(MaintenanceState state)
    {
        Directory.CreateDirectory(_root);
        var temp = StatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(StatePath)) File.Replace(temp, StatePath, StatePath + ".bak"); else File.Move(temp, StatePath);
    }
    public static bool Under(string path, string root) => !string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(root) && Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private string? LegacyPath(JsonNode? item) => item?["fullPath"]?.GetValue<string>() is { Length: > 0 } full ? full
        : !string.IsNullOrWhiteSpace(_media) && item?["relativePath"]?.GetValue<string>() is { Length: > 0 } relative ? Path.GetFullPath(Path.Combine(_media, relative)) : null;
    public static bool ExistsChecked(string path)
    {
        try { return !File.GetAttributes(path).HasFlag(FileAttributes.Directory); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        // Access-denied and I/O failures are NOT proof of deletion.
    }
    public static string? MediaPath(JsonNode? node)
    {
        var p = node?["program"] ?? node;
        return p?["externalId"] is JsonValue v && v.TryGetValue<string>(out var path) && Path.IsPathRooted(path) ? Path.GetFullPath(path) : null;
    }
    private string[]? _sources;
    private readonly Dictionary<string, bool> _sourceAvailability = new(StringComparer.OrdinalIgnoreCase);
    private string[] SourceFolders => _sources ??= Manifests().Select(m => m.Folder).Append(_media).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(p => p.Length).ToArray();
    private string? SourceFor(string path) => SourceFolders.FirstOrDefault(folder => Under(path, folder));
    private bool SourceOnline(string path, bool recheck = false)
    {
        var folder = SourceFor(path);
        if (folder is null) return false;
        if (!recheck && _sourceAvailability.TryGetValue(folder, out var available)) return available;
        if (!Directory.Exists(folder)) return _sourceAvailability[folder] = false;
        _ = Directory.GetFileSystemEntries(folder); // Permission/I/O failures must abort a destructive availability decision.
        return _sourceAvailability[folder] = true;
    }
    private void RequireDrive()
    {
        _sources = null;
        _sourceAvailability.Clear();
        // No configured primary folder is needed. Readable registered sources are checked per file.
        _ = SourceFolders;
        if (!SourceFolders.Any(Directory.Exists) && (Manifests().Any() || File.Exists(StatePath)))
            throw new IOException("Registered media folders are offline. Saved library and schedules were left untouched.");
    }
    public static bool Same(JsonArray a, JsonArray b)
    {
        static JsonArray Normal(JsonArray a) { var copy = (JsonArray)a.DeepClone(); foreach (var n in copy.OfType<JsonObject>()) { if(n["duration"] is null && n["durationMs"] is not null) n["duration"] = n["durationMs"]!.DeepClone(); n.Remove("durationMs"); } return copy; }
        return JsonNode.DeepEquals(Normal(a), Normal(b));
    }
    private static void Complete(JsonObject data)
    {
        if (data["lineup"] is not JsonArray lineup || data["totalPrograms"]?.GetValue<int>() is int total && total != lineup.Count)
            throw new IOException("Tunarr returned a partial lineup; no changes were made to that channel.");
        if (data["schedule"] is not null || data["dynamicContentConfig"] is not null)
            throw new IOException("Automatic Tunarr schedules need manual review; their programming was not rewritten.");
    }
    private IEnumerable<(string File, string Folder, JsonObject Manifest)> Manifests()
    {
        var files = Directory.Exists(_catalog) ? Directory.EnumerateFiles(_catalog, "*.json").ToList() : [];
        if (Directory.Exists(_media)) files.AddRange(Directory.EnumerateFiles(_media, ".y2kable-program.json", SearchOption.AllDirectories));
        // Include portable mirrors at registered external locations as well, so explicit
        // cleanup cannot leave an older local manifest that restores forgotten entries.
        foreach (var file in files.ToArray())
        {
            var record = JsonNode.Parse(File.ReadAllText(file));
            var folder = ProgramMediaLocation.Resolve(_media, record?["LibraryRelativePath"]?.GetValue<string>(), record?["LibraryFolder"]?.GetValue<string>());
            if (folder is not null && File.Exists(Path.Combine(folder, ".y2kable-program.json"))) files.Add(Path.Combine(folder, ".y2kable-program.json"));
        }
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var m = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
            if (m?["Items"] is not JsonArray) continue;
            var folder = Path.GetFileName(file) == ".y2kable-program.json" ? Path.GetDirectoryName(file)! : ProgramMediaLocation.Resolve(_media, m["LibraryRelativePath"]?.GetValue<string>(), m["LibraryFolder"]?.GetValue<string>());
            if (folder is null) continue;
            yield return (file, folder, m);
        }
    }
    public HashSet<string> Excluded(bool includeOutOfRotation=false)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Manifests().OrderByDescending(e => e.Manifest["UpdatedAt"]?.GetValue<string>()).DistinctBy(e => e.Manifest["ProgramId"]?.GetValue<string>()))
        foreach (var item in entry.Manifest["Items"]!.AsArray())
        {
            if (item?["RelativePath"]?.GetValue<string>() is not { } relative) continue;
            var path = Path.GetFullPath(Path.Combine(entry.Folder, relative));
            if (Under(path, entry.Folder) && (entry.Manifest["Enabled"]?.GetValue<bool>() == false || !includeOutOfRotation && item["Enabled"]?.GetValue<bool>() == false)) result.Add(path);
        }
        return result;
    }
    public async Task<string> ReconcileAsync(bool force = false)
    {
        RequireDrive();
        using var gate = Lock(_root);
        var state = Load();
        if (!force && DateTimeOffset.UtcNow - state.CheckedAt < TimeSpan.FromSeconds(30)) return "Availability checked recently.";
        var excluded = Excluded(); var forgotten = state.Forgotten.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var channels = await _http.GetFromJsonAsync<JsonArray>("/api/channels") ?? throw new IOException("Tunarr unavailable.");
        var changed = 0;
        foreach (var channel in channels.OfType<JsonObject>())
        {
            var id = channel["id"]!.GetValue<string>();
            var current = await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}/programming") ?? throw new IOException("Channel unavailable."); Complete(current);
            var live = current["lineup"]!.AsArray();
            var clock = ClockScheduleStore.Reconcile(_catalog,id,live,channel["startTime"]?.GetValue<long>());
            if (!state.Channels.TryGetValue(id, out var archive)) state.Channels[id] = archive = new() { Original = (JsonArray)live.DeepClone(), Active = (JsonArray)live.DeepClone() };
            else if (!Same(live, archive.Active) && !Same(live, archive.Original))
            {
                // Do not resurrect entries deliberately removed by a later channel/program edit.
                archive.NeedsReview = true; archive.Original = (JsonArray)live.DeepClone(); archive.Active = (JsonArray)live.DeepClone();
            }
            foreach (var pair in current["programs"]?.AsObject() ?? new())
                if (MediaPath(pair.Value) is not { } rememberedPath || !forgotten.Contains(rememberedPath)) archive.Programs[pair.Key] = pair.Value?.DeepClone();
            var next = new JsonArray();
            var checkedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sourceOffline = false;
            foreach (var slot in archive.Original)
            {
                var pid = slot?["id"]?.GetValue<string>();
                var program = pid is null ? null : archive.Programs[pid];
                var path = MediaPath(program);
                if (slot?["type"]?.GetValue<string>() != "content" || path is null || SourceFor(path) is null) { next.Add(slot?.DeepClone()); continue; }
                if (forgotten.Contains(path) || excluded.Contains(path)) { if(clock is not null)next.Add(ClockScheduleStore.Gap(slot)); continue; }
                if (!SourceOnline(path)) { sourceOffline = true; next.Add(slot?.DeepClone()); continue; }
                if (ExistsChecked(path)) { next.Add(slot?.DeepClone()); continue; }
                checkedSources.Add(path);
                var p = program?["program"] ?? program;
                var old = state.Retained.FirstOrDefault(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (old is not null) state.Retained.Remove(old);
                state.Retained.Add(new(path, p?["show"]?["title"]?.GetValue<string>() ?? p?["title"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path),
                    p?["title"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path), p?["season"]?["index"]?.GetValue<int>(), p?["episodeNumber"]?.GetValue<int>(), (old?.Channels ?? []).Append(id).Distinct().ToArray()));
                if(clock is not null)next.Add(ClockScheduleStore.Gap(slot));
            }
            if (sourceOffline) continue; // Do not restore old slots or prune a channel while one of its sources is offline.
            if (Same(live, next))
            {
                var savedClock=clock is null ? null : ClockScheduleStore.Load(_catalog,id);
                if(clock is not null && (clock.LineupHash!=savedClock?.LineupHash || clock.StartTime!=savedClock?.StartTime))ClockScheduleStore.Save(_catalog,id,clock);
                continue;
            }
            if (checkedSources.DistinctBy(SourceFor).Any(path => !SourceOnline(path, recheck: true))) throw new IOException("A source folder disconnected during the availability check. Its schedule was left untouched.");
            var verify = await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}/programming") ?? throw new IOException("Channel unavailable."); Complete(verify);
            if (!Same(verify["lineup"]!.AsArray(), live)) throw new IOException("Channel changed while checking availability. Refresh to retry safely.");
            var backup = Path.Combine(_root,"Backups"); Directory.CreateDirectory(backup);
            File.WriteAllText(Path.Combine(backup,$"{id}-{Guid.NewGuid():N}.json"), current.ToJsonString());
            archive.Active = (JsonArray)next.DeepClone(); Save(state); // write-ahead: original survives timeout/crash
            using var response = await _http.PostAsJsonAsync($"/api/channels/{id}/programming", new { type = "manual", lineup = next, append = false });
            response.EnsureSuccessStatusCode();
            if(clock is not null)ClockScheduleStore.Save(_catalog,id,clock with {LineupHash=ClockScheduleStore.Hash(next)});
            changed++;
        }
        // Also retain library-only missing files so cleanup is not limited to channel content.
        foreach (var entry in Manifests()) foreach (var item in entry.Manifest["Items"]!.AsArray())
        {
            var path = Path.GetFullPath(Path.Combine(entry.Folder, item!["RelativePath"]!.GetValue<string>()));
            if (!Under(path,entry.Folder) || !SourceOnline(path) || forgotten.Contains(path) || excluded.Contains(path) || ExistsChecked(path) || state.Retained.Any(r => r.Path.Equals(path,StringComparison.OrdinalIgnoreCase))) continue;
            state.Retained.Add(new(path, entry.Manifest["Title"]?.GetValue<string>() ?? "Program", item["Title"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path), item["Season"]?.GetValue<int>(), item["Episode"]?.GetValue<int>(), []));
        }
        var legacyPath=Path.Combine(Path.GetDirectoryName(_catalog)!,"media-library.json");
        if(File.Exists(legacyPath) && JsonNode.Parse(File.ReadAllText(legacyPath))?["items"] is JsonArray legacyItems)
        foreach(var item in legacyItems)
        {
            var path=LegacyPath(item);
            if(path is null||SourceFor(path) is null||!SourceOnline(path)||forgotten.Contains(path)||excluded.Contains(path)||ExistsChecked(path)||state.Retained.Any(r=>r.Path.Equals(path,StringComparison.OrdinalIgnoreCase)))continue;
            state.Retained.Add(new(path,item?["showFolder"]?.GetValue<string>()??"Program",item?["metadata"]?["displayTitle"]?.GetValue<string>()??Path.GetFileNameWithoutExtension(path),null,null,[]));
        }
        state.CheckedAt = DateTimeOffset.UtcNow; Save(state);
        return $"Availability updated: {changed} channel(s) adjusted. Missing content is kept for later, not scheduled.";
    }
    public IReadOnlyList<RetainedMedia> Missing()
    {
        RequireDrive(); var excluded = Excluded();
        return Load().Retained.Where(r => SourceOnline(r.Path) && !excluded.Contains(r.Path) && !ExistsChecked(r.Path)).OrderBy(r => r.Show).ThenBy(r => r.Season).ThenBy(r => r.Episode).ToArray();
    }
    // Caller holds library.lock during an explicit successful import.
    public void AllowExplicitImport(IEnumerable<string> paths)
    {
        var state=Load(); var selected=paths.Where(ExistsChecked).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(state.Forgotten.RemoveAll(selected.Contains)==0)return;
        Save(state);
    }
    public async Task ForgetAsync(IReadOnlyList<RetainedMedia> selection)
    {
        RequireDrive();
        if (selection.Count == 0) throw new ArgumentException("Select missing content first.");
        await ReconcileAsync(true);
        using var gate = Lock(_root);
        var state = Load(); var paths = selection.Select(r => Path.GetFullPath(r.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var excluded = Excluded();
        if (paths.Any(p => !SourceOnline(p) || ExistsChecked(p) || excluded.Contains(p) || !state.Retained.Any(r => r.Path.Equals(p,StringComparison.OrdinalIgnoreCase))))
            throw new IOException("The selection changed or contains an existing/excluded file. Reinspect before forgetting.");
        var backup = Path.Combine(_root,"Forgotten Backups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup,"retained.json"),JsonSerializer.Serialize(state));
        // Commit a suppression record first. A failed catalog update cannot make forgotten entries reappear.
        state.Forgotten = state.Forgotten.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        state.Retained.RemoveAll(r => paths.Contains(r.Path));
        foreach(var channel in state.Channels)
        {
            var a=channel.Value;
            var timed=ClockScheduleStore.Load(_catalog,channel.Key) is not null;
            var ids = a.Programs.Where(p => MediaPath(p.Value) is { } path && paths.Contains(path)).Select(p => p.Key).ToHashSet();
            a.Original = FilterForgotten(a.Original,ids,timed);
            foreach(var id in ids) a.Programs.Remove(id);
        }
        Save(state);
        var manifests=Manifests().ToArray();
        var forgottenItemIds=manifests.SelectMany(entry=>entry.Manifest["Items"]!.AsArray()
            .Where(i=>paths.Contains(Path.GetFullPath(Path.Combine(entry.Folder,i!["RelativePath"]!.GetValue<string>()))))
            .Select(i=>i?["Id"]?.GetValue<string>())).OfType<string>().ToHashSet();
        foreach(var entry in manifests)
        {
            var items = entry.Manifest["Items"]!.AsArray();
            var keep = items.Where(i => !paths.Contains(Path.GetFullPath(Path.Combine(entry.Folder,i!["RelativePath"]!.GetValue<string>())))).ToArray();
            var changed=keep.Length!=items.Count;
            foreach(var item in keep.OfType<JsonObject>())
                if(item["Placement"]?["AnchorId"]?.GetValue<string>() is { } anchor && forgottenItemIds.Contains(anchor)) {item["Placement"]=null; changed=true;}
            foreach(var suspended in entry.Manifest["SuspendedChannels"]?.AsArray().OfType<JsonObject>() ?? [])
            {
                var programPaths=suspended["ProgramPaths"] as JsonObject;
                var ids=programPaths?.Where(p=>p.Value?.GetValue<string>() is { } path && paths.Contains(Path.GetFullPath(path))).Select(p=>p.Key).ToHashSet() ?? [];
                if(ids.Count==0)continue;
                changed=true;
                foreach(var key in new[]{"Before","After"})
                    if(suspended[key]?.GetValue<string>() is { } text && JsonNode.Parse(text) is JsonArray saved)
                    {
                        var filtered=FilterForgotten(saved,ids,suspended["ClockTracked"]?.GetValue<bool>()==true);
                        suspended[key]=filtered.ToJsonString();
                        if(suspended["Clock"+key] is JsonObject stamp)stamp["LineupHash"]=ClockScheduleStore.Hash(filtered);
                    }
                foreach(var id in ids)programPaths!.Remove(id);
            }
            if(!changed) continue;
            File.Copy(entry.File,Path.Combine(backup,Guid.NewGuid().ToString("N")+".json"));
            if(keep.Length==0) { File.Delete(entry.File); continue; } // Only the selected program manifest, never media.
            entry.Manifest["Items"] = new JsonArray(keep.Select(n=>n?.DeepClone()).ToArray());
            entry.Manifest["UpdatedAt"] = DateTimeOffset.UtcNow.ToString("O");
            AtomicJson(entry.File,entry.Manifest);
        }
        var legacy = Path.Combine(Path.GetDirectoryName(_catalog)!,"media-library.json");
        if(File.Exists(legacy) && JsonNode.Parse(File.ReadAllText(legacy)) is JsonObject library && library["items"] is JsonArray oldItems)
        {
            File.Copy(legacy,Path.Combine(backup,"media-library.json"));
            library["items"] = new JsonArray(oldItems.Where(n => LegacyPath(n) is not { } path || !paths.Contains(path)).Select(n=>n?.DeepClone()).ToArray());
            AtomicJson(legacy,library);
        }
    }
    private static JsonArray FilterForgotten(JsonArray source,HashSet<string> ids,bool timed)
    {
        var result=new JsonArray();
        foreach(var node in source)
            if(node?["id"]?.GetValue<string>() is not { } id || !ids.Contains(id))result.Add(node?.DeepClone());
            else if(timed)result.Add(ClockScheduleStore.Gap(node));
        return result;
    }
    private static void AtomicJson(string path,JsonObject json) { File.WriteAllText(path+".cleanup.tmp",json.ToJsonString()); File.Move(path+".cleanup.tmp",path,true); }
    public void Dispose()=>_http.Dispose();
}
