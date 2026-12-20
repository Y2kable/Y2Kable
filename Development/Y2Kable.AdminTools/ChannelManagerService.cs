using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record ChannelEditDraft(string Name, int Number, string Logo, bool Hidden, bool HideDuringKidMode,
    ChannelBranding? Branding = null, string? ExpectedBrandingRevision = null);
public sealed record ChannelProgramRow(string Name, string Frequency, string Detail, ProgramEditContext? Edit)
{
    public string? LinkedProgram {get;init;}
    public string DisplayName { get; init; } = Name;
}

public sealed partial class ChannelManagerService : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _root;
    public ChannelBrandingStore Branding { get; }
    internal Func<ProgramImportService> SchedulerFactory { get; set; } = () => new();
    public ChannelManagerService(HttpClient? http = null, string? root = null)
    {
        _http = http ?? new HttpClient { BaseAddress = new Uri(Y2KableRuntimeConfig.Load().TunarrBaseUrl), Timeout = TimeSpan.FromSeconds(15) };
        _root = root ?? Path.Combine(BetaPaths.LocalData(), "Y2Kable", "AdminTools", "channels");
        Branding = new(root is null ? null : Path.Combine(root, "branding"));
    }
    public Task<JsonObject?> GetAsync(string id) => _http.GetFromJsonAsync<JsonObject>($"/api/channels/{Uri.EscapeDataString(id)}");
    public bool HideDuringKidMode(string id) => ReadPolicy(id)?["hideDuringKidMode"]?.GetValue<bool>() ?? false;
    public bool IsImportedChannel(string id, ChannelBranding? branding) =>
        ReadPolicy(id)?["importedChannel"]?.GetValue<bool>() == true ||
        (Guid.TryParse(id, out var channel) && branding?.Archive?.Videos.Any(v => v.ImportOrigin?.ChannelId == channel) == true);

    private JsonObject? ReadPolicy(string id)
    {
        var file = PolicyPath(id);
        return File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new IOException("Invalid channel policy.") : null;
    }
    private string PolicyPath(string id)
    {
        if (!Guid.TryParse(id, out var parsed)) throw new ArgumentException("Invalid channel identity.");
        return Path.Combine(_root, parsed.ToString("D") + ".json");
    }
    internal static JsonObject Editable(JsonObject channel)
    {
        var result = (JsonObject)channel.DeepClone();
        foreach (var key in new[] { "sessions", "programCount", "fallback", "transcoding" }) result.Remove(key);
        return result;
    }
    public async Task<JsonObject> NewAsync()
    {
        var channels = await _http.GetFromJsonAsync<JsonArray>("/api/channels") ?? [];
        var templateId = channels.FirstOrDefault()?["id"]?.GetValue<string>();
        JsonObject template;
        if (templateId is null)
        {
            var profiles = await _http.GetFromJsonAsync<JsonArray>("/api/transcode_configs") ?? [];
            var profile = profiles.OfType<JsonObject>().FirstOrDefault(p => p["isDefault"]?.GetValue<bool>() == true)
                ?? profiles.OfType<JsonObject>().FirstOrDefault()
                ?? throw new IOException("The media engine has not created its initial playback profile yet. Try again after startup finishes.");
            template = new JsonObject { ["streamMode"] = "hls", ["transcodeConfigId"] = profile["id"]?.DeepClone() };
        }
        else template = await GetAsync(templateId) ?? throw new IOException("Streaming profile unavailable.");
        return new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["name"] = "", ["number"] = channels.Select(c => c?["number"]?.GetValue<int>() ?? 0).DefaultIfEmpty(0).Max() + 1,
            ["duration"] = 0, ["startTime"] = DateTimeOffset.Now.ToUnixTimeMilliseconds(), ["groupTitle"] = "Y2Kable",
            ["guideMinimumDuration"] = 0, ["stealth"] = false, ["disableFillerOverlay"] = false,
            ["icon"] = new JsonObject { ["path"] = "", ["width"] = 0, ["duration"] = 0, ["position"] = "bottom-right" },
            ["offline"] = new JsonObject { ["mode"] = "pic", ["picture"] = "", ["soundtrack"] = "" },
            ["onDemand"] = new JsonObject { ["enabled"] = false }, ["subtitlesEnabled"] = false,
            ["streamMode"] = template["streamMode"]?.DeepClone(), ["transcodeConfigId"] = template["transcodeConfigId"]?.DeepClone()
        };
    }
    public async Task SaveAsync(JsonObject original, ChannelEditDraft draft, bool isNew, bool expectedKidMode)
    {
        if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length > 120 || draft.Name.Any(char.IsControl)) throw new ArgumentException("Enter a channel name (1–120 characters).");
        if (draft.Number < 1 || draft.Number > 9999) throw new ArgumentException("Use a channel number from 1 to 9999.");
        var logo = draft.Logo.Trim();
        draft.Branding?.Validate();
        if(draft.Branding?.Archive is {} archive){var prior=Branding.Load(original["id"]!.ToString());if(archive.Lineup.Count==0 || JsonSerializer.Serialize(prior?.Archive?.Videos)!=JsonSerializer.Serialize(archive.Videos)||prior?.NetworkScheduleSignature!=draft.Branding.NetworkScheduleSignature){var planned=ArchiveScheduling.Build(original["id"]!.ToString(),archive,draft.Branding,new CommercialLibraryStore().Load(),DateTimeOffset.Now,preserveCurrent:archive.Lineup.Count>0);draft=draft with{Branding=draft.Branding with{Archive=planned,Networks=new NetworkTimeline(planned.Origin,planned.Lineup.Sum(ClockScheduleStore.Duration),planned.Networks??[])}};}}
        if (logo != original["icon"]?["path"]?.GetValue<string>() && logo.Length > 0 && !(Uri.TryCreate(logo, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") && !logo.StartsWith("/images/"))
            throw new ArgumentException("Use an HTTP/HTTPS logo URL or an existing Tunarr /images/ path. Local files must first be uploaded in Tunarr.");
        await ProgramImportService.MutationGate.WaitAsync();
        try
        {
            var id = original["id"]!.GetValue<string>();
            if (draft.Branding is not null && Branding.Load(id)?.Revision != draft.ExpectedBrandingRevision)
                throw new IOException("Channel bug settings changed elsewhere. Reopen this channel before saving.");
            Directory.CreateDirectory(_root);
            using var gate = new FileStream(Path.Combine(_root, "settings.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (HideDuringKidMode(id) != expectedKidMode) throw new IOException("This channel changed elsewhere. Reopen it before saving.");
            var channels = await _http.GetFromJsonAsync<JsonArray>("/api/channels") ?? throw new IOException("Could not check channel numbers.");
            if (channels.Any(c => c?["number"]?.GetValue<int>() == draft.Number && c?["id"]?.GetValue<string>() != id))
                throw new ArgumentException("That channel number is already in use.");
            var current = isNew ? original : await GetAsync(id) ?? throw new IOException("The channel no longer exists.");
            if (!isNew && !JsonNode.DeepEquals(Editable(current), Editable(original))) throw new IOException("This channel changed since you opened it. Reopen it to avoid overwriting newer settings.");
            var oldBranding=Branding.Load(id);
            var networkChanged=draft.Branding is not null && draft.Branding.Music is null && draft.Branding.Iptv is null && draft.Branding.Weather is null && draft.Branding.Archive is null &&
                (oldBranding?.NetworkScheduleSignature ?? "[]")!=draft.Branding.NetworkScheduleSignature;
            using var scheduler=SchedulerFactory();
            scheduler.ScheduleBrandingStore=Branding;
            scheduler.ScheduleBrandingChannel=id;
            scheduler.ScheduleBrandingOverride=draft.Branding;
            // Build the complete replacement first. Empty/new channels retain their settings until shows are added.
            IReadOnlyList<SavedChannelLineup> networkPlans=networkChanged && !isNew
                ? await scheduler.RebuildSavedSchedulesCoreAsync(channelId:id,skipUnmanaged:true) : [];
            if(networkChanged && !isNew && networkPlans.Count==0)
            {
                var programming=await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}/programming");
                if(programming?["lineup"] is not JsonArray entries || entries.Count>0)
                    throw new IOException("This channel has no saved Y2Kable program setup. Add or restore its programs in Program Manager before applying network blocks; its existing schedule was preserved.");
            }
            var next = Editable(current);
            next["name"] = draft.Name.Trim(); next["number"] = draft.Number; next["stealth"] = draft.Hidden;
            (next["icon"] as JsonObject ?? throw new IOException("Channel icon settings unavailable."))["path"] = logo;
            if (draft.Branding is not null && next["watermark"] is JsonObject watermark) watermark["enabled"] = false;
            // Back up configuration before changing Tunarr. Only network-block edits replan programming.
            var backup = Path.Combine(_root, "backups"); Directory.CreateDirectory(backup);
            File.WriteAllText(Path.Combine(backup, $"{id}-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}.json"), current.ToJsonString());
            var policy = ReadPolicy(id) ?? new JsonObject { ["id"] = id };
            if (!isNew && IsImportedChannel(id, oldBranding)) policy["importedChannel"] = true;
            policy["hideDuringKidMode"] = draft.HideDuringKidMode;
            var temp = PolicyPath(id) + ".tmp";
            File.WriteAllText(temp, policy.ToJsonString());
            using var response = isNew
                ? await _http.PostAsJsonAsync("/api/channels", new JsonObject { ["type"] = "new", ["channel"] = next })
                : await _http.PutAsJsonAsync($"/api/channels/{id}", next);
            if (!response.IsSuccessStatusCode) throw new IOException($"Tunarr rejected the channel settings ({(int)response.StatusCode}). Refresh before retrying.");
            var saved = await response.Content.ReadFromJsonAsync<JsonObject>();
            var savedId = saved?["id"]?.GetValue<string>() ?? id;
            if (draft.Branding is not null)
            {
                bool programmed=false;
                try
                {
                    if(networkPlans.Count>0){await scheduler.CommitNetworkPlansAsync(networkPlans);programmed=true;}
                    Branding.Save(savedId, draft.Branding, draft.ExpectedBrandingRevision);
                }
                catch
                {
                    if(programmed)await scheduler.CommitNetworkPlansAsync(networkPlans,undo:true);
                    // Do not leave a disabled embedded watermark after a failed local save.
                    if (!isNew)
                    {
                        using var restore = await _http.PutAsJsonAsync($"/api/channels/{id}", Editable(current));
                        if (!restore.IsSuccessStatusCode) throw new IOException("Bug settings could not be saved and channel settings could not be restored. The channel backup is in AdminTools/channels/backups.");
                    }
                    throw;
                }
            }
            policy["id"] = savedId;
            if(isNew){policy["channelVin"]=savedId;policy["fullVersion"]=0;policy["programmingVersion"]=0;}
            File.WriteAllText(temp, policy.ToJsonString());
            try { File.Move(temp, PolicyPath(savedId), true); }
            catch (Exception ex) { throw new IOException("Tunarr saved the channel, but its Kid Mode preference could not be saved. Refresh and retry that preference.", ex); }
        }
        finally { ProgramImportService.MutationGate.Release(); }
    }
    public async Task<IReadOnlyList<ChannelProgramRow>> ProgramsAsync(string id, IReadOnlyList<ProgramInventoryRow>? inventory = null)
    {
        if(Branding.Load(id)?.Music is {} music)return music.Tracks.Select(t=>new ChannelProgramRow(t.Title,"Music",t.Artist+" · "+t.Album+" · Change tracks in Edit Channel",null)).ToArray();
        inventory ??= ProgramInventory.Load();
        var data = await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}/programming") ?? throw new IOException("Channel programming unavailable.");
        if (data["lineup"] is not JsonArray full || (data["totalPrograms"]?.GetValue<int>() is int total && total != full.Count))
            throw new IOException("Tunarr returned an incomplete channel lineup. Refresh before editing its program list.");
        var programs = data["programs"] as JsonObject ?? new();
        var scheduled = (data["lineup"] as JsonArray ?? []).Select(p => p?["id"]?.GetValue<string>()).OfType<string>().ToHashSet();
        var isFiller=ArchiveFillerRegistration.ScheduledFillerMatcher(new CommercialLibraryStore());
        scheduled.RemoveWhere(id=>{
            var path=ProgramImportService.FindLocalPath(programs[id]);
            return isFiller(id,path) || path is not null && Branding.Bumpers.ContainsPath(path);
        });
        var paths = programs.Where(p => scheduled.Contains(p.Key)).Select(p => ProgramImportService.FindLocalPath(p.Value)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<ChannelProgramRow>();
        foreach (var row in inventory.Where(r => r.Edit.EffectiveChannels.Any(c => c.ChannelId == id) || r.Edit.OriginalPaths.Any(paths.Contains)))
        {
            var assignment = row.Edit.EffectiveChannels.FirstOrDefault(c => c.ChannelId == id);
            result.Add(new(row.Name, assignment is null || row.Edit.RecoveredFromTunarr ? "Existing rotation" : FrequencyChoice.All.FirstOrDefault(f => f.Value == assignment.Frequency)?.ToString() ?? $"{assignment.Frequency}%", row.Status, row.Edit));
            foreach (var path in row.Edit.OriginalPaths) paths.Remove(path);
        }
        // Missing/unregistered series still appear once per show, not once per episode.
        var unmatched = programs.Where(p => scheduled.Contains(p.Key) &&
            (ProgramImportService.FindLocalPath(p.Value) is not { } path || paths.Contains(path)));
        foreach (var group in unmatched.GroupBy(p =>
        {
            var item = p.Value?["program"] ?? p.Value;
            return item?["show"]?["title"]?.GetValue<string>() ?? item?["title"]?.GetValue<string>() ?? "Unregistered media";
        }, StringComparer.OrdinalIgnoreCase))
            result.Add(new(group.Key, "Existing rotation", "Not in Y2Kable library — restore/rescan to edit", null));
        if ((data["lineup"] as JsonArray ?? []).Any(n => n?["type"]?.GetValue<string>() != "content"))
            result.Add(new("Other channel entries", "", "Redirects / filler / other entries: manage in Tunarr", null));
        return result.OrderBy(r => r.Name).ToArray();
    }
    public void Dispose() => _http.Dispose();
}
