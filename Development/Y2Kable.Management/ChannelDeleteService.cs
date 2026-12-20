using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;
using Y2Kable.Library;

namespace Y2Kable.AdminTools;

public sealed partial class ChannelManagerService
{
    public async Task DeleteAsync(JsonObject original, string? expectedBrandingRevision, bool expectedKidMode, bool removeExclusive=false)
    {
        var id = Guid.Parse(original["id"]!.GetValue<string>()).ToString("D");
        await ProgramImportService.MutationGate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_root);
            using var channelLock = new FileStream(Path.Combine(_root, "settings.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var maintenanceLock = LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(CloneCatalog)!, "Maintenance"));
            Directory.CreateDirectory(CloneCommercials.Root);
            using var spotLock = new FileStream(Path.Combine(CloneCommercials.Root,"settings.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            Directory.CreateDirectory(Branding.Root);
            using var brandingLock = new FileStream(Path.Combine(Branding.Root, "settings.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var current = await GetAsync(id) ?? throw new IOException("The channel no longer exists. Close this window and refresh Channel Manager.");
            if (!JsonNode.DeepEquals(Editable(current), Editable(original)) ||
                Branding.Load(id)?.Revision != expectedBrandingRevision || HideDuringKidMode(id) != expectedKidMode)
                throw new IOException("This channel changed since you opened it. Reopen it before deleting.");
            if(ClubhouseMax.Required.Any(p=>p.Vin==AtlasLinks.Package(id,_root)) &&
                Directory.EnumerateFiles(_root,"*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                    .Any(key=>Guid.TryParse(key,out _)&&AtlasLinks.Package(key,_root)==ClubhouseMax.Vin&&Branding.Load(key)?.Archive?.ClubhouseLinks==true)
                && AtlasLinks.Resolve(Branding,_root,max:true).Contains(id))
                throw new IOException("Cartoon Clubhouse Max uses this channel. Remove Max first to delete this source.");
            if(KidsSources.Required.Any(p=>p.Vin==AtlasLinks.Package(id,_root)) &&
                Directory.EnumerateFiles(_root,"*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                    .Any(key=>Guid.TryParse(key,out _)&&AtlasLinks.Package(key,_root)==KidsSources.Vin&&Branding.Load(key)?.Archive?.KidsLinks==true)
                && AtlasLinks.Resolve(Branding,_root,kids:true).Contains(id))
                throw new IOException("Y2K Kids uses this channel. Remove Y2K Kids first if you want to delete this source.");
            if(AtlasLinks.Required.Any(p=>p.Vin==AtlasLinks.Package(id,_root)) &&
                Directory.EnumerateFiles(_root,"*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                    .Any(key=>Guid.TryParse(key,out _)&&AtlasLinks.Package(key,_root)==AtlasLinks.Vin&&Branding.Load(key)?.Archive?.AtlasRarity!=null)
                && AtlasLinks.Resolve(Branding,_root).Contains(id))
                throw new IOException("Atlas uses this channel. Remove Atlas first if you want to delete this source. No channels were deleted.");
            var programming = await _http.GetFromJsonAsync<JsonObject>($"/api/channels/{id}/programming")
                ?? throw new IOException("Could not back up the channel schedule. Nothing was deleted.");
            if (programming["lineup"] is not JsonArray lineup ||
                programming["totalPrograms"]?.GetValue<int>() is int total && total != lineup.Count)
                throw new IOException("The channel schedule backup is incomplete. Nothing was deleted.");
            var programs = ClonePrograms(id);
            var backup = Path.Combine(_root, "backups", "delete-" + id + "-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff"));
            Directory.CreateDirectory(backup);
            File.WriteAllText(Path.Combine(backup, "channel.json"), new JsonObject { ["channel"] = current.DeepClone(), ["programming"] = programming.DeepClone() }.ToJsonString());
            var journal = new CloneFileJournal(backup);
            try
            {
                // The journal contains registration metadata only. Never delete the media.
                void Remove(string path){
                    if(!File.Exists(path))return;
                    journal.Capture(path); File.Delete(path); journal.RecordWritten(path);
                }
                var preferences=PreferredSources.Load(Branding.Root);
                if(preferences.RemoveChannel(id))journal.Write(preferences.PathName,preferences.Encode());
                var source=Branding.Load(id);
                var vin=AtlasLinks.Package(id,_root);
                if(vin==Guid.Empty)vin=Guid.Parse(id);
                var library=CloneCommercials.Load();
                var detached=DetachChannelFiller(library,id,removeExclusive,deleting:true);
                if (JsonSerializer.Serialize(library)!=JsonSerializer.Serialize(detached))
                    journal.Write(CloneCommercials.FilePath,JsonSerializer.Serialize(detached with{Revision=Guid.NewGuid().ToString("N")}));
                if(File.Exists(SharingPlaybook)){
                    var bookStore=new SchedulerPlaybookStore(SharingPlaybook);
                    var book=bookStore.Load();
                    var next=WithoutChannelRules(book,id);
                    if(JsonSerializer.Serialize(book)!=JsonSerializer.Serialize(next)){
                        journal.Capture(SharingPlaybook);bookStore.Save(next,book.Revision);journal.RecordWritten(SharingPlaybook);
                    }
                }
                var unassigned=source?.LibraryOnly??[];
                var retained=(source?.Archive?.Videos??[]).Where(v=>!v.IsLibrary && (!removeExclusive || (v.ImportOrigin is {} origin && origin.ChannelId!=Guid.Parse(id)))).ToArray();
                if(retained.Length>0){
                    // An assignment from a different owner may still have a surviving registration.
                    var surviving=new HashSet<(Guid?,string,string)>();
                    foreach(var file in Directory.EnumerateFiles(Branding.Root,"*.json")){
                        var other=Path.GetFileNameWithoutExtension(file);
                        if(other==id||!Guid.TryParse(other,out _)||Branding.Load(other) is not {} b)continue;
                        foreach(var v in (b.Archive?.Videos??[]).Concat(b.LibraryOnly))
                            if(!string.IsNullOrEmpty(v.ProgramKey))surviving.Add((v.ImportOrigin?.ChannelId,v.ProgramKey,v.Id));
                    }
                    retained=retained.Where(v=>!surviving.Contains((v.ImportOrigin?.ChannelId,v.ProgramKey,v.Id))).ToArray();
                }
                var kept=unassigned.Concat(retained).DistinctBy(v=>(v.ProgramKey,v.Id)).ToArray();
                // A filler-only installation still needs its VIN so a later import can reclaim the spots.
                var keepSpots=!removeExclusive && source!=null && detached.Items.Any(i=>i.ImportOrigin?.ChannelId==Guid.Parse(id) && i.Rules.Length==0);
                if(kept.Length>0 || keepSpots){
                    var shelf=new ChannelBranding(Guid.NewGuid().ToString("N"),source!.TimeZoneId,null,[]){LibraryOnly=kept,RetainedPackage=vin};
                    shelf.Validate(); journal.Write(Branding.PathFor(id),JsonSerializer.Serialize(shelf));
                } else Remove(Branding.PathFor(id));
                foreach (var program in programs)
                {
                    var remaining = program.Manifest.EffectiveChannels.Where(c => c.ChannelId != id).ToArray();
                    if(removeExclusive && remaining.Length==0 && !program.Manifest.SuspendedChannels.Any(c=>c.ChannelId!=id)){
                        Remove(program.Local);Remove(program.Global);continue;
                    }
                    var first = remaining.FirstOrDefault();
                    var updated = program.Manifest with
                    {
                        Channels = remaining, ChannelId = first?.ChannelId, ChannelNumber = first?.Number,
                        ChannelName = first?.Name ?? "", UpdatedAt = DateTimeOffset.UtcNow,
                        SuspendedChannels = program.Manifest.SuspendedChannels.Where(c => c.ChannelId != id).ToList()
                    };
                    var json = JsonSerializer.Serialize(updated, ProgramImportService.MetadataJson);
                    journal.Write(program.Local, json);
                    journal.Write(program.Global, json);
                }
                foreach (var path in new[] { PolicyPath(id), ClockScheduleStore.FilePath(CloneCatalog, id) })
                {
                    Remove(path);
                }
                // A lost response can still mean that deletion succeeded. Verify the actual directory.
                Exception? requestError = null;
                try { using var response = await _http.DeleteAsync($"/api/channels/{id}"); response.EnsureSuccessStatusCode(); }
                catch (Exception ex) { requestError = ex; }
                JsonArray channels;
                try { channels = await _http.GetFromJsonAsync<JsonArray>("/api/channels") ?? throw new IOException(); }
                catch (Exception ex) { throw new IOException("Could not confirm whether the channel was deleted. Close this window and refresh Channel Manager before trying again.", ex); }
                if (channels.Any(c => c?["id"]?.GetValue<string>() == id))
                    throw new IOException("The channel was not deleted. Check the host connection and try again.", requestError);
            }
            catch
            {
                var failures = journal.Rollback();
                if (failures.Count > 0) throw new IOException("Channel deletion stopped and some saved settings could not be restored. Recovery records: " + backup);
                throw;
            }
        }
        finally { ProgramImportService.MutationGate.Release(); }
    }
}
