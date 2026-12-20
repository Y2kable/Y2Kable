namespace Y2Kable.Core;

public sealed record CommercialPlaylist(string Id, string Name, string[] Items);

// Absent channel settings preserve the original per-file rules. Block inheritance is
// resolved at read time, including its own additions/exclusions; never materialized.
public sealed record CommercialSelection(string Source = "legacy", string? PlaylistId = null,
    string[]? Additions = null, string[]? Exclusions = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string[] Added => Additions ?? [];
    [System.Text.Json.Serialization.JsonIgnore] public string[] Excluded => Exclusions ?? [];
}
public sealed record CommercialPlacement(bool BetweenShows=false,bool Halfway=false,bool Detected=false)
{
    public string Label=>string.Join(" + ",new[]{BetweenShows?"Between shows":null,Halfway?"Halfway":null,Detected?"Detected breaks":null}.OfType<string>()) is {Length:>0} label ? label : "None";
}
public sealed record ChannelCommercials(string ChannelId, CommercialSelection Overall,
    Dictionary<int, CommercialSelection> Blocks)
{
    public string[] ExportFiller { get; init; } = [];
    public int GeneralExcludedBlocks { get; init; }
    public Dictionary<string,int> GeneralFileExclusions { get; init; } = [];
    public string Placement { get; init; } = "between";
    public CommercialPlacement? Placements { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public CommercialPlacement EffectivePlacement=>Placements??new(Placement=="between",Placement=="midroll",false);
    // Null inherits the General count; older libraries therefore retain one-ad breaks.
    public int? CommercialsPerBreak { get; init; }
    public TimedCommercialBreaks TimedBreaks { get; init; } = new();
}

public static class CommercialSelections
{
    public const string GeneralId = "$general";
    public static readonly int[] Blocks = [1,2,4,8,16];
    public static ChannelCommercials Channel(CommercialLibrary library, string channel) =>
        channel==GeneralId ? library.General : library.Channels.FirstOrDefault(c=>c.ChannelId==channel) ?? new(channel,new(),[]);
    public static CommercialSelection Selection(ChannelCommercials channel, int block) =>
        block==0 ? channel.Overall : channel.Blocks.GetValueOrDefault(block) ?? new("inherit");
    public static CommercialLibrary Set(CommercialLibrary library, string channel, int block, CommercialSelection selection)
    {
        var old=Channel(library,channel);
        var next=block==0 ? old with{Overall=selection} : old with{Blocks=new(old.Blocks){[block]=selection}};
        return Put(library,next);
    }
    static CommercialLibrary Put(CommercialLibrary library,ChannelCommercials next) => next.ChannelId==GeneralId
        ? library with{General=next} : library with{Channels=library.Channels.Where(c=>c.ChannelId!=next.ChannelId).Append(next).ToArray()};
    public static CommercialLibrary SetExportFiller(CommercialLibrary library,string channel,string file,bool include)
    {
        var settings=Channel(library,channel);
        var ids=include?settings.ExportFiller.Append(file).Distinct():settings.ExportFiller.Where(id=>id!=file);
        return Put(library,settings with{ExportFiller=ids.ToArray()});
    }

    public static CommercialLibrary ExcludeGeneral(CommercialLibrary library,string channel,int mask)
    {
        if(channel==GeneralId || mask<0 || (mask&~31)!=0)throw new ArgumentException("Invalid General exclusion.");
        return Put(library,Channel(library,channel) with{GeneralExcludedBlocks=mask});
    }
    public static CommercialLibrary ExcludeGeneralFiles(CommercialLibrary library,string channel,IEnumerable<string> ids,int mask)
    {
        if(channel==GeneralId || mask<0 || (mask&~31)!=0)throw new ArgumentException("Invalid General exclusion.");
        var settings=Channel(library,channel);var exclusions=new Dictionary<string,int>(settings.GeneralFileExclusions);
        foreach(var id in ids){if(mask==0)exclusions.Remove(id);else exclusions[id]=mask;}
        return Put(library,settings with{GeneralFileExclusions=exclusions});
    }
    public static HashSet<string> GeneralItems(CommercialLibrary library) => Blocks.SelectMany(b=>Resolve(library,GeneralId,b)).ToHashSet();
    public static CommercialLibrary SetPlacement(CommercialLibrary library,string channel,string placement)
    {
        if(placement is not ("between" or "midroll"))throw new ArgumentException("Choose a commercial placement.");
        var next=Channel(library,channel) with{Placement=placement,Placements=null};
        return Put(library,next);
    }
    public static CommercialLibrary SetPlacements(CommercialLibrary library,string channel,CommercialPlacement placement)=>Put(library,Channel(library,channel) with{Placements=placement});
    public const int MaxCommercialsPerBreak = 10;
    public static int BreakCount(CommercialLibrary library,string channel) =>
        Channel(library,channel).CommercialsPerBreak ?? library.General.CommercialsPerBreak ?? 1;
    public static CommercialLibrary SetBreakCount(CommercialLibrary library,string channel,int? count)
    {
        if(count is <1 or >MaxCommercialsPerBreak)throw new ArgumentException("Choose 1–10 commercials per break.");
        return Put(library,Channel(library,channel) with{CommercialsPerBreak=count});
    }
    public static CommercialLibrary SetTimedBreaks(CommercialLibrary library,string channel,TimedCommercialBreaks value)
    {
        if(channel==GeneralId)throw new ArgumentException("Timed breaks belong to an individual channel.");
        value.Validate();return Put(library,Channel(library,channel) with{TimedBreaks=value});
    }
    public static HashSet<string> Resolve(CommercialLibrary library,string channel,int block) => Resolve(library,channel,block,true);
    public static HashSet<string> Resolve(CommercialLibrary library, string channel, int block, bool includeGeneral)
    {
        var settings=Channel(library,channel);
        HashSet<string> Get(CommercialSelection selection, bool overall)
        {
            if(selection.Source=="disabled")return [];
            HashSet<string> items=selection.Source switch
            {
                "playlist" => (library.Playlists.FirstOrDefault(p=>p.Id==selection.PlaylistId)?.Items ?? []).ToHashSet(),
                "inherit" when !overall => Get(settings.Overall,true),
                "legacy" when channel!=GeneralId => library.Items.Where(i=>i.Rules.Any(r=>(r.AllChannels||r.Channels.Contains(channel))&&(r.Blocks&block)!=0)).Select(i=>i.Id).ToHashSet(),
                _ => []
            };
            items.UnionWith(selection.Added);items.ExceptWith(selection.Excluded);return items;
        }
        var selected=Selection(settings,block);var result=Get(selected,false);
        if(channel==GeneralId || !includeGeneral)return result;
        if((settings.GeneralExcludedBlocks&block)==0 && selected.Source!="disabled" && !(selected.Source=="inherit"&&settings.Overall.Source=="disabled"))
        {
            var general=Resolve(library,GeneralId,block);
            general.ExceptWith(settings.GeneralFileExclusions.Where(p=>(p.Value&block)!=0).Select(p=>p.Key));
            if(selected.Source=="inherit")general.ExceptWith(settings.Overall.Excluded.Except(selected.Added));
            general.ExceptWith(selected.Excluded);
            result.UnionWith(general);
        }
        result.ExceptWith(settings.GeneralFileExclusions.Where(p=>(p.Value&block)!=0).Select(p=>p.Key));
        return result;
    }
    public static CommercialLibrary Add(CommercialLibrary library,string channel,int block,IEnumerable<string> ids)
    {
        var selection=Selection(Channel(library,channel),block);
        var added=ids.ToHashSet();
        if(channel!=GeneralId)
        {
            var general=GeneralItems(library);var inherited=added.Intersect(general).ToArray();
            foreach(var id in inherited)library=ExcludeGeneralFiles(library,channel,[id],Channel(library,channel).GeneralFileExclusions.GetValueOrDefault(id)&~block);
            // Keep shared references shared; applying times must not freeze a copy.
            added.ExceptWith(inherited);
            selection=selection with{Exclusions=selection.Excluded.Except(inherited).ToArray()};
        }
        return Set(library,channel,block,selection with{Additions=selection.Added.Union(added).ToArray(),Exclusions=selection.Excluded.Except(added).ToArray()});
    }
    public static CommercialLibrary Remove(CommercialLibrary library,string channel,int block,IEnumerable<string> ids)
    {
        var selection=Selection(Channel(library,channel),block);var removed=ids.ToHashSet();
        if(channel!=GeneralId)
        {
            foreach(var id in removed.Intersect(GeneralItems(library)))
                library=ExcludeGeneralFiles(library,channel,[id],Channel(library,channel).GeneralFileExclusions.GetValueOrDefault(id)|block);
        }
        return Set(library,channel,block,selection with{Additions=selection.Added.Except(removed).ToArray(),Exclusions=selection.Excluded.Union(channel==GeneralId?removed:removed.Except(GeneralItems(library))).ToArray()});
    }
    // The picker applies the compiled rules across the full duration of each ad.
    public static CommercialItem[] ForChannel(CommercialLibrary library,string channel,bool availableOnly=true)
    {
        var masks=new Dictionary<string,int>();
        foreach(var block in Blocks)foreach(var id in Resolve(library,channel,block))masks[id]=masks.GetValueOrDefault(id)|block;
        return library.Items.Where(i=>masks.ContainsKey(i.Id)&&(!availableOnly||Available(i)))
            .Select(i=>i with{Rules=[new(false,[channel],masks[i.Id])],SeasonalTags=i.ChannelSeasons.GetValueOrDefault(channel,i.SeasonalTags)}).ToArray();
    }
    public static bool Available(CommercialItem item)
    {
        if(item.ArchiveSource is not null)return item.Ready;
        try{var file=new FileInfo(item.Path);return item.Ready && file.Exists && file.Length==item.Size && file.LastWriteTimeUtc.Ticks==item.ModifiedTicks;}catch{return false;}
    }
    public static HashSet<string> Referenced(CommercialLibrary library)
    {
        var channels=library.Channels.Select(c=>c.ChannelId).Concat(library.Items.SelectMany(i=>i.Rules.SelectMany(r=>r.Channels))).Append("*").Distinct();
        return channels.SelectMany(c=>Blocks.SelectMany(b=>Resolve(library,c,b))).ToHashSet();
    }
    public static string[] Affected(CommercialLibrary before,CommercialLibrary after)
    {
        var channels=before.Channels.Concat(after.Channels).Select(c=>c.ChannelId)
            .Concat(before.Items.Concat(after.Items).SelectMany(i=>i.Rules.SelectMany(r=>r.Channels))).Append("*").Distinct();
        string Fingerprint(CommercialLibrary library,string channel)=>System.Text.Json.JsonSerializer.Serialize(Channel(library,channel).TimedBreaks)+":"+BreakCount(library,channel)+":"+System.Text.Json.JsonSerializer.Serialize(Channel(library,channel).EffectivePlacement)+":"+((Channel(library,channel).EffectivePlacement.Halfway||Channel(library,channel).EffectivePlacement.Detected)?library.MidrollFillerId:"")+":"+string.Join("|",ForChannel(library,channel,false).OrderBy(i=>i.Id)
            .Select(i=>$"{i.Id}:{i.Rules[0].Blocks}:{i.Size}:{i.ModifiedTicks}:{i.DurationMs}:{i.Status}:{i.TunarrId}:{string.Join(",",i.SeasonalTags.Order())}"));
        return channels.Where(c=>Fingerprint(before,c)!=Fingerprint(after,c)).ToArray();
    }
    public static void Validate(CommercialLibrary library)
    {
        if(library.Playlists.Select(p=>p.Id).Distinct().Count()!=library.Playlists.Length ||
            library.Playlists.Select(p=>p.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=library.Playlists.Length)
            throw new ArgumentException("Each playlist needs a unique name and identity.");
        var items=library.Items.Select(i=>i.Id).ToHashSet();var playlists=library.Playlists.Select(p=>p.Id).ToHashSet();
        foreach(var p in library.Playlists)
            if(!Guid.TryParse(p.Id,out _)||string.IsNullOrWhiteSpace(p.Name)||p.Name.Length>120||p.Items.Distinct().Count()!=p.Items.Length||p.Items.Any(id=>!items.Contains(id)))
                throw new ArgumentException("Check the playlist name and file references.");
        if(library.General.ChannelId!=GeneralId || library.Channels.Any(c=>c.ChannelId==GeneralId))throw new ArgumentException("Invalid General collection identity.");
        if(library.Channels.Select(c=>c.ChannelId).Distinct().Count()!=library.Channels.Length)throw new ArgumentException("Duplicate channel settings.");
        foreach(var c in library.Channels.Append(library.General))
        {
            c.TimedBreaks.Validate();
            if(c.ChannelId==GeneralId && c.TimedBreaks.Enabled)throw new ArgumentException("Timed breaks are configured per channel.");
            if(c.Placement is not ("between" or "midroll"))throw new ArgumentException("Choose a commercial placement.");
            if(c.CommercialsPerBreak is <1 or >MaxCommercialsPerBreak)throw new ArgumentException("Choose 1–10 commercials per break.");
            if((c.ChannelId!=GeneralId&&!Guid.TryParse(c.ChannelId,out _))||c.Blocks.Keys.Any(b=>!Blocks.Contains(b)))throw new ArgumentException("Invalid channel or time block.");
            if(c.GeneralExcludedBlocks<0||(c.GeneralExcludedBlocks&~31)!=0||c.GeneralFileExclusions.Any(p=>!items.Contains(p.Key)||p.Value<0||(p.Value&~31)!=0))throw new ArgumentException("Invalid General commercial exclusions.");
            foreach(var pair in c.Blocks.Append(new(0,c.Overall)))
            {
                var s=pair.Value;
                if(s.Source is not ("legacy" or "inherit" or "manual" or "disabled" or "playlist") || pair.Key==0&&s.Source=="inherit" ||
                    s.Source=="playlist"&&!playlists.Contains(s.PlaylistId??"") || s.Added.Concat(s.Excluded).Any(id=>!items.Contains(id)))
                    throw new ArgumentException("A commercial selection references unavailable settings. Reload and review it.");
            }
        }
    }
}
