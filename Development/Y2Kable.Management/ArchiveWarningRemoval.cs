using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record ArchiveRemoval(string Confirmation, Action Apply);

public sealed class ArchiveWarningRemoval(ChannelBrandingStore branding, CommercialLibraryStore commercials)
{
    public ArchiveRemoval Prepare(ArchiveWarning warning, IReadOnlyDictionary<string,string> channelNames)
    {
        if(warning.Local)throw new IOException("Manage local registrations in Program Manager or Filler Manager.");
        if(warning.Manual)(warning with{Manual=false,Outcome="Warning shown"}).Validate();
        else warning.Validate();
        if (warning.Kind == "commercial") return Filler(warning, channelNames);
        var id = warning.ChannelId;
        var before = branding.Load(id);
        if (before == null)
        {
            if (warning.Kind == "bumper") return LocalBumper(warning);
            throw new IOException("This channel is no longer in Y2Kable.");
        }
        var archive = before.Archive;
        bool Matches(ArchiveVideo v) => !v.IsLibrary && v.Id == warning.MediaId && v.Url == warning.Url;
        bool MatchesBumper(NetworkBumper? b) => b?.TunarrId == warning.MediaId && b.ArchiveSource?.Url == warning.Url;
        ArchiveVideo? removed=null;
        ChannelBranding next;
        string detail;
        if (warning.Kind == "program")
        {
            if(archive?.AtlasRarity!=null&&!archive.Videos.Any(Matches)
                && AtlasLinks.Expand(archive,branding).Videos.FirstOrDefault(Matches)?.ImportOrigin is {} owner)
            {
                var source=owner.ChannelId.ToString();
                var name=channelNames.GetValueOrDefault(source)??owner.Name;
                var removal=Prepare(warning with{ChannelId=source,Channel=name},channelNames);
                return new(removal.Confirmation+$" This source is linked to {warning.Channel}, which will refresh automatically.",removal.Apply);
            }
            var video = archive?.Videos.FirstOrDefault(Matches) ?? before.LibraryOnly.FirstOrDefault(Matches)
                ?? throw new IOException("This episode is no longer registered on this channel.");
            removed=video;
            var remaining = archive?.Videos.Where(v => !Matches(v)).Select(v =>
                v.Placement?.AnchorId == video.Id ? v with { Placement = null } : v).ToArray();
            next = before with { Archive = archive == null ? null : archive with { Videos = remaining! },
                LibraryOnly = before.LibraryOnly.Where(v => !Matches(v)).ToArray() };
            detail = $"Remove “{video.Title}” from “{video.Show}” on {warning.Channel}?";
        }
        else
        {
            var blocks = before.Scheduled.Where(n => MatchesBumper(n.OpeningBumper)).ToArray();
            var assigned = archive?.LinkedBumpers?.Values.Any(MatchesBumper)==true ? AtlasLinks.Expand(archive,branding) : archive;
            var shows = assigned?.Videos.Where(v=>v.PreShowBumpers.Any(b=>MatchesBumper(b.Video))).Select(v=>v.Show).Distinct().ToArray() ?? [];
            if (blocks.Length == 0 && shows.Length == 0)
                return LocalBumper(warning);
            next = before with { Scheduled = before.Scheduled.Select(n => MatchesBumper(n.OpeningBumper) ? n with { OpeningBumper = null } : n).ToArray(),
                Archive = archive == null ? null : archive with {
                    LinkedBumpers = archive.LinkedBumpers?.Where(x=>!MatchesBumper(x.Value)).ToDictionary(),
                    Videos = archive.Videos.Select(v=>v with {
                    PreShowBumpers = v.PreShowBumpers.Where(b=>!MatchesBumper(b.Video)).ToArray() }).ToArray() } };
            detail = $"Remove “{warning.Title}” from {warning.Channel}? Affected assignments: " +
                string.Join(", ", blocks.Select(n=>n.Name).Concat(shows));
        }
        return new(detail, () =>
        {
            if (next.Archive is {} source)
            {
                var rebuilt = ArchiveScheduling.Build(id, source, next, commercials.Load(), DateTimeOffset.Now);
                next = next with { Archive = rebuilt, Networks = new(rebuilt.Origin, rebuilt.Lineup.Sum(ClockScheduleStore.Duration), rebuilt.Networks ?? []) };
            }
            var choices=PreferredSources.Load(branding.Root);
            var committed=branding.Save(id, next, before.Revision);
            try{
                if(removed!=null && choices.IsChoice(id,removed) &&
                    !(next.Archive?.Videos??[]).Concat(next.LibraryOnly).Any(v=>choices.IsChoice(id,v))){
                    var name=PreferredSources.Name(removed);
                    choices.Set(id,warning.Channel,name,choices.Find(name)!.Key,null,false);
                }
            }catch{
                branding.Save(id,before,committed.Revision);
                throw;
            }
        });
    }

    static ArchiveRemoval LocalBumper(ArchiveWarning warning)
    {
        var runtime = Y2KableRuntimeConfig.Load();
        var catalog = runtime.ProgramCatalogRoot;
        bool Match(ProgramBumper b) => b.Video.TunarrId == warning.MediaId && b.Video.ArchiveSource?.Url == warning.Url;
        var records = Directory.Exists(catalog) ? Directory.EnumerateFiles(catalog,"*.json")
            .Select(path=>(Path:path, Manifest:ProgramImportService.ReadManifest(path)))
            .Where(x=>x.Manifest?.EffectiveChannels.Any(c=>c.ChannelId==warning.ChannelId && c.PreShowBumpers.Any(Match))==true).ToArray() : [];
        if (records.Length != 1) throw new IOException(records.Length == 0
            ? "This bumper is no longer assigned here." : "Several programs use this bumper. Choose the program in Program Manager to remove its assignment.");
        var (path, saved) = records[0];
        var manifest = saved!;
        var folder = manifest.ResolveFolder(runtime.MediaRoot);
        if (folder == null || !Directory.Exists(folder)) throw new IOException("Reconnect the program’s media folder before removing this bumper.");
        return new($"Remove “{warning.Title}” before “{manifest.Title}” on {warning.Channel}?", () =>
        {
            ProgramImportService.MutationGate.Wait();
            try
            {
                using var guard = Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(runtime.LibraryRoot,"Maintenance"));
                var local = ProgramImportService.ReadManifest(Path.Combine(folder,".y2kable-program.json"));
                if (ProgramImportService.ReadManifest(path)?.UpdatedAt != manifest.UpdatedAt ||
                    local != null && (local.ProgramId != manifest.ProgramId || local.UpdatedAt != manifest.UpdatedAt))
                    throw new IOException("This program changed. Review the bumper again.");
                var updated = manifest with { UpdatedAt=DateTimeOffset.UtcNow, Channels=manifest.EffectiveChannels.Select(c=>
                    c.ChannelId==warning.ChannelId ? c with { PreShowBumpers=c.PreShowBumpers.Where(b=>!Match(b)).ToArray() } : c).ToArray() };
                ProgramImportService.CommitManifestAsync(folder,updated,CancellationToken.None,catalog).GetAwaiter().GetResult();
            }
            finally { ProgramImportService.MutationGate.Release(); }
        });
    }

    ArchiveRemoval Filler(ArchiveWarning warning, IReadOnlyDictionary<string,string> names)
    {
        var lib = commercials.Load();
        var matches = lib.Items.Where(i=>i.TunarrId == warning.MediaId && i.ArchiveSource?.Url == warning.Url).ToArray();
        if (matches.Length != 1) throw new IOException(matches.Length == 0 ? "This filler is no longer in the library." : "More than one library entry matches this warning. Review it in Filler / Ads.");
        var item = matches[0];
        var id = item.Id;
        var uses = new List<string>();
        if (CommercialSelections.GeneralItems(lib).Contains(id)) uses.Add("General Filler");
        var channels = names.Keys.Concat(lib.Channels.Select(c=>c.ChannelId)).Concat(item.Rules.SelectMany(r=>r.Channels)).Append(warning.ChannelId).Distinct();
        foreach (var c in channels)
            if (CommercialSelections.Blocks.Any(block=>CommercialSelections.Resolve(lib,c,block).Contains(id)))
                uses.Add(names.GetValueOrDefault(c) ?? (c==warning.ChannelId ? warning.Channel : c));
        uses.AddRange(lib.Playlists.Where(p=>p.Items.Contains(id)).Select(p=>"Playlist: "+p.Name));
        CommercialSelection Clean(CommercialSelection s) => s with { Additions=s.Additions?.Where(v=>v!=id).ToArray(), Exclusions=s.Exclusions?.Where(v=>v!=id).ToArray() };
        ChannelCommercials CleanChannel(ChannelCommercials c) => c with { Overall=Clean(c.Overall),
            Blocks=c.Blocks.ToDictionary(k=>k.Key,k=>Clean(k.Value)), ExportFiller=c.ExportFiller.Where(v=>v!=id).ToArray(),
            GeneralFileExclusions=c.GeneralFileExclusions.Where(k=>k.Key!=id).ToDictionary() };
        return new($"Remove “{item.Title}” from the filler library?\n\nAssignments: "+(uses.Count==0?"None":string.Join(", ",uses)),
            ()=>commercials.Save(lib with { Items=lib.Items.Where(i=>i.Id!=id).ToArray(), General=CleanChannel(lib.General),
                Channels=lib.Channels.Select(CleanChannel).ToArray(), Playlists=lib.Playlists.Select(p=>p with { Items=p.Items.Where(v=>v!=id).ToArray() }).ToArray() },lib.Revision));
    }
}
