using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;
using Y2Kable.Library;

namespace Y2Kable.AdminTools;

public sealed record ChannelCloneTemplate(JsonObject Source, JsonObject NewChannel, ChannelBranding? Branding, bool KidMode);

public sealed partial class ChannelManagerService
{
    internal string CloneCatalog { get; set; } = Y2KableRuntimeConfig.Load().ProgramCatalogRoot;
    internal string CloneMedia { get; set; } = Y2KableRuntimeConfig.Load().MediaRoot;
    internal CommercialLibraryStore CloneCommercials { get; set; } = new();

    public async Task<ChannelChoice[]> CloneChoicesAsync() =>
        (await _http.GetFromJsonAsync<JsonArray>("/api/channels") ?? throw new IOException("Channels unavailable."))
        .Select(c => new ChannelChoice(c!["id"]!.ToString(), c["number"]!.GetValue<int>(), c["name"]!.ToString()))
        .OrderBy(c => c.Number).ToArray();

    internal static int NearestFreeNumber(int source, IEnumerable<int> used)
    {
        var occupied = used.ToHashSet();
        for (int distance = 1; distance < 10000; distance++)
        {
            if (source + distance <= 9999 && !occupied.Contains(source + distance)) return source + distance;
            if (source - distance >= 1 && !occupied.Contains(source - distance)) return source - distance;
        }
        throw new IOException("All channel numbers are in use.");
    }
    public async Task<ChannelCloneTemplate> PrepareCloneAsync(string sourceId)
    {
        _ = Guid.Parse(sourceId);
        var source = await GetAsync(sourceId) ?? throw new IOException("The selected channel is unavailable.");
        var channels = await CloneChoicesAsync();
        var next = Editable(source);
        next["id"] = Guid.NewGuid().ToString();
        var name = source["name"]!.ToString();
        next["name"] = name[..Math.Min(name.Length, 118)] + " 2";
        next["number"] = NearestFreeNumber(source["number"]!.GetValue<int>(), channels.Select(c => c.Number!.Value));
        return new(source, next, Branding.Load(sourceId), HideDuringKidMode(sourceId));
    }

    // A clone is a one-time copy. Only media identities and explicitly global file settings are shared.
    public async Task<string> CloneAsync(ChannelCloneTemplate template, ChannelEditDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length > 120 || draft.Name.Any(char.IsControl))
            throw new ArgumentException("Enter a channel name (1–120 characters).");
        if (draft.Number is < 1 or > 9999) throw new ArgumentException("Use a channel number from 1 to 9999.");
        var branding = draft.Branding;
        branding?.Validate();
        if (branding?.Scheduled.Any(n => n.OpeningBumper is {} b && !File.Exists(Branding.Bumpers.PathFor(b.Asset))) == true)
            throw new IOException("A selected opening bumper is missing. Choose it again.");
        await ProgramImportService.MutationGate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_root);
            using var channelLock = new FileStream(Path.Combine(_root,"settings.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var maintenanceLock = LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(CloneCatalog)!, "Maintenance"));
            Directory.CreateDirectory(CloneCommercials.Root);
            using var commercialLock = new FileStream(Path.Combine(CloneCommercials.Root,"settings.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var sourceId = template.Source["id"]!.ToString();
            var source = await GetAsync(sourceId) ?? throw new IOException("The source channel no longer exists.");
            if (!JsonNode.DeepEquals(Editable(source), Editable(template.Source)) ||
                Branding.Load(sourceId)?.Revision != template.Branding?.Revision || HideDuringKidMode(sourceId) != template.KidMode)
                throw new IOException("The source channel changed while this window was open. Select it again before cloning.");
            if ((await CloneChoicesAsync()).Any(c => c.Number == draft.Number)) throw new ArgumentException("That channel number is already in use. Choose another number.");
            var programming = await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{sourceId}/programming") ?? throw new IOException("Source programming unavailable.");
            if (programming["lineup"] is not JsonArray lineup ||
                programming["totalPrograms"]?.GetValue<int>() is int count && count != lineup.Count)
                throw new IOException("Tunarr returned an incomplete lineup. No channel was created.");
            if (programming["schedule"] is not null || programming["dynamicContentConfig"] is not null ||
                lineup.Any(n => n?["type"]?.ToString() is not ("content" or "flex")))
                throw new IOException("This channel uses custom Tunarr scheduling or redirects that cannot be copied by this editor yet. No channel was created.");
            var clock = ClockScheduleStore.Reconcile(CloneCatalog, sourceId, lineup, source["startTime"]!.GetValue<long>());
            var programs = ClonePrograms(sourceId);
            var commercials = CloneCommercials.Load();
            var networkChanged = (template.Branding?.NetworkScheduleSignature ?? "[]") != (branding?.NetworkScheduleSignature ?? "[]");
            if (networkChanged && lineup.Count > 0 && !programs.Any(p => p.Manifest.Enabled))
                throw new IOException("This channel needs saved program assignments before its network blocks can be changed. Clone with its existing blocks first.");

            var backup = Path.Combine(_root,"backups","clone-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(backup);
            File.WriteAllText(Path.Combine(backup,"source.json"), new JsonObject{["channel"]=source.DeepClone(),["programming"]=programming.DeepClone()}.ToJsonString());
            var journal = new CloneFileJournal(backup);
            string? createdId = null;
            try
            {
                var next = Editable(source);
                next["id"] = template.NewChannel["id"]!.ToString();
                next["name"] = draft.Name.Trim(); next["number"] = draft.Number;
                // Tunarr's channel editor persists whole-minute anchors. Use that same precision
                // from creation onward so publishing never shifts an already planned timeline.
                var cloneStart=source["startTime"]!.GetValue<long>()/60000*60000;
                next["startTime"]=cloneStart;
                next["duration"] = 0; next["stealth"] = true; // Publish only once programming and local rules are complete.
                (next["icon"] as JsonObject ?? throw new IOException("Channel icon settings unavailable."))["path"] = draft.Logo.Trim();
                if (branding is not null && next["watermark"] is JsonObject mark) mark["enabled"] = false;
                using var created = await _http.PostAsJsonAsync("/api/channels", new {type="new",channel=next});
                created.EnsureSuccessStatusCode();
                var channel = await created.Content.ReadFromJsonAsync<JsonObject>() ?? throw new IOException("Tunarr did not confirm the new channel.");
                createdId = channel["id"]!.ToString();
                _ = Guid.Parse(createdId);
                if (createdId == sourceId) { createdId=null; throw new IOException("Tunarr returned the source channel instead of a new channel."); }
                File.WriteAllText(Path.Combine(backup,"created-channel.txt"), createdId);
                foreach (var program in programs)
                {
                    var assignment = program.Manifest.EffectiveChannels.Single(c => c.ChannelId == sourceId);
                    var updated = program.Manifest with {
                        SchemaVersion=Math.Max(4,program.Manifest.SchemaVersion), UpdatedAt=DateTimeOffset.UtcNow,
                        Channels=program.Manifest.EffectiveChannels.Append(assignment with{ChannelId=createdId, Number=draft.Number, Name=draft.Name.Trim()}).ToArray()
                    };
                    var json = JsonSerializer.Serialize(updated, ProgramImportService.MetadataJson);
                    journal.Write(program.Local, json);
                    journal.Write(program.Global, json);
                }
                var items = commercials.Items.Select(i => i with {Rules=i.Rules.Concat(i.Rules
                    .Where(r => !r.AllChannels && r.Channels.Contains(sourceId))
                    .Select(r => new CommercialRule(false,[createdId],r.Blocks))).ToArray()}).ToArray();
                var sourceCommercials=commercials.Channels.FirstOrDefault(c=>c.ChannelId==sourceId);
                if (sourceCommercials is not null || items.Where((i,index)=>i.Rules.Length != commercials.Items[index].Rules.Length).Any())
                {
                    foreach(var item in items)foreach(var rule in item.Rules)rule.Validate();
                    journal.Write(CloneCommercials.FilePath, JsonSerializer.Serialize(commercials with{Revision=Guid.NewGuid().ToString("N"),Items=items,Channels=sourceCommercials is null ? commercials.Channels : commercials.Channels.Append(sourceCommercials with{ChannelId=createdId}).ToArray()},new JsonSerializerOptions{WriteIndented=true}));
                }
                if (branding is not null)
                {
                    journal.Capture(Branding.PathFor(createdId));
                    Branding.Save(createdId, branding with{Revision="",Commercials=null,Networks=null}, null);
                    journal.RecordWritten(Branding.PathFor(createdId));
                }
                journal.Write(PolicyPath(createdId), new JsonObject{["id"]=createdId,["channelVin"]=createdId,["fullVersion"]=0,["programmingVersion"]=0,["hideDuringKidMode"]=draft.HideDuringKidMode}.ToJsonString());
                using(var copied = await _http.PostAsJsonAsync($"/api/channels/{createdId}/programming", new{type="manual",lineup,append=false}))copied.EnsureSuccessStatusCode();
                var copiedData = await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{createdId}/programming");
                if (copiedData?["lineup"] is not JsonArray actual || ClockScheduleStore.Hash(actual)!=ClockScheduleStore.Hash(lineup) || actual.Count!=lineup.Count)
                    throw new IOException("The copied lineup could not be verified.");
                var clockPath = ClockScheduleStore.FilePath(CloneCatalog,createdId);
                journal.Capture(clockPath);
                if(clock is not null)
                {
                    ClockScheduleStore.Save(CloneCatalog,createdId,clock with{ChannelId=createdId,StartTime=cloneStart});
                    journal.RecordWritten(clockPath);
                }
                if(networkChanged && programs.Any(p=>p.Manifest.Enabled))
                {
                    using var scheduler=SchedulerFactory();
                    scheduler.ScheduleBrandingStore=Branding; scheduler.ScheduleCommercialStore=CloneCommercials;
                    try { await scheduler.RebuildSavedSchedulesCoreAsync(true,createdId,skipUnmanaged:true,maintenanceLocked:true); }
                    finally { journal.RecordWritten(clockPath); }
                }
                // Refresh server-owned duration before publishing.
                var final=Editable(await GetAsync(createdId) ?? throw new IOException("The new channel disappeared."));
                final["stealth"]=draft.Hidden;
                using(var visible=await _http.PutAsJsonAsync($"/api/channels/{createdId}",final))visible.EnsureSuccessStatusCode();
                var published=await GetAsync(createdId) ?? throw new IOException("Could not verify the new channel.");
                if(published["startTime"]!.GetValue<long>()!=cloneStart)
                    throw new IOException("Tunarr changed the copied channel clock. The clone was rolled back.");
                if(published["number"]!.GetValue<int>()!=draft.Number || published["name"]!.ToString()!=draft.Name.Trim() || published["stealth"]!.GetValue<bool>()!=draft.Hidden)
                    throw new IOException("The new channel settings could not be verified.");
                File.WriteAllText(Path.Combine(backup,"complete.txt"),createdId);
                return createdId;
            }
            catch(Exception error)
            {
                var failures = journal.Rollback();
                if(createdId is not null)
                {
                    try {using var deleted=await _http.DeleteAsync($"/api/channels/{createdId}");deleted.EnsureSuccessStatusCode();}
                    catch(Exception ex){failures.Add(ex.Message);}
                }
                if(failures.Count>0)throw new IOException("Cloning stopped, but cleanup needs attention. Recovery records: "+backup+". "+string.Join("; ",failures),error);
                throw new IOException("Channel was not added; copied settings were rolled back. "+error.Message,error);
            }
        }
        finally { ProgramImportService.MutationGate.Release(); }
    }

    private List<(string Local,string Global,ProgramImportService.ProgramManifest Manifest)> ClonePrograms(string source)
    {
        var result = new List<(string,string,ProgramImportService.ProgramManifest)>();
        if(!Directory.Exists(CloneCatalog))return result;
        foreach(var global in Directory.EnumerateFiles(CloneCatalog,"*.json"))
        {
            var manifest=ProgramImportService.ReadManifest(global);
            if(manifest is null)continue;
            var folder=manifest.ResolveFolder(CloneMedia);
            if(folder is null)continue;
            var local=Path.Combine(folder,".y2kable-program.json");
            var portable=ProgramImportService.ReadManifest(local);
            if(portable?.UpdatedAt>manifest.UpdatedAt)manifest=portable;
            if(!manifest.EffectiveChannels.Any(c=>c.ChannelId==source))continue;
            if(!Directory.Exists(folder) || (File.Exists(local)&&portable is null))throw new IOException("A program's saved settings are unavailable: "+manifest.Title);
            if(result.Any(p=>p.Item3.ProgramId==manifest.ProgramId))continue;
            result.Add((local,global,manifest));
        }
        return result;
    }

    private sealed class CloneFileJournal(string backup)
    {
        private readonly Dictionary<string,(string? Before,string? Written)> entries = new(StringComparer.OrdinalIgnoreCase);
        public void Capture(string path)
        {
            if(entries.ContainsKey(path))return;
            var before=File.Exists(path)?File.ReadAllText(path):null;
            var key=entries.Count.ToString("D4");
            File.WriteAllText(Path.Combine(backup,key+".path.txt"),path);
            if(before is not null)File.WriteAllText(Path.Combine(backup,key+".before.json"),before);
            entries[path]=(before,before);
        }
        public void RecordWritten(string path) => entries[path]=(entries[path].Before,File.Exists(path)?File.ReadAllText(path):null);
        public void Write(string path,string text){Capture(path);Atomic(path,text);RecordWritten(path);}
        private static void Atomic(string path,string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {File.WriteAllText(temp,text);File.Move(temp,path,true);}
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
        public List<string> Rollback()
        {
            var failures=new List<string>();
            foreach(var (path,value) in entries.Reverse())try
            {
                if((File.Exists(path)?File.ReadAllText(path):null)!=value.Written)throw new IOException("Newer settings preserved: "+path);
                if(value.Before==value.Written)continue;
                if(value.Before is null){if(File.Exists(path))File.Delete(path);}else Atomic(path,value.Before);
            }
            catch(Exception ex){failures.Add(ex.Message);}
            return failures;
        }
    }
}
