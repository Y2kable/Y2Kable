using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record GeneralFillerSpot(string Url,string Title,double DurationMs,int Blocks,string[] SeasonalTags);
public static class GeneralFillerPackage
{
    const string General=CommercialSelections.GeneralId;
    public static GeneralFillerSpot[] Export(CommercialLibrary library) =>
        CommercialSelections.ForChannel(library,General)
        .Where(i=>i.ArchiveSource is not null)
        .GroupBy(i=>i.ArchiveSource!.Id)
        .Select(g=>new GeneralFillerSpot(g.First().Path,g.First().Title,g.First().DurationMs,
            g.Aggregate(0,(mask,i)=>mask|i.Rules[0].Blocks),g.First().SeasonalTags)).ToArray();

    public static CommercialLibrary Merge(CommercialLibrary original,GeneralFillerSpot[] spots)
    {
        var existing=original.Items.Where(i=>i.ArchiveSource!=null).ToLookup(i=>i.ArchiveSource!.Id);
        var additions=new List<CommercialItem>();
        var blocks=CommercialSelections.Blocks.ToDictionary(b=>b,b=>new HashSet<string>());
        var current=CommercialSelections.GeneralItems(original);
        var seen=new HashSet<string>();
        foreach(var spot in spots){
            var media=ArchiveMedia.From(spot.Url);
            if(!seen.Add(media.Id) || !double.IsFinite(spot.DurationMs) || spot.DurationMs<=0 ||
                spot.Blocks<=0 || (spot.Blocks&~31)!=0 || string.IsNullOrWhiteSpace(spot.Title) ||
                spot.SeasonalTags.Any(t=>!SeasonalCalendar.IsTag(t)||(t[9..]!="all"&&!Guid.TryParse(t[9..],out _))))
                throw new InvalidDataException("Invalid or repeated General Filler entry.");
            // Reuse known URLs and preserve personal edits and daypart choices.
            if(existing[media.Id].Any(i=>current.Contains(i.Id)))continue;
            var item=existing[media.Id].FirstOrDefault(i=>i.ImportOrigin==null)??existing[media.Id].FirstOrDefault();
            if(item==null){
                item=new(media.Id,media.Url,spot.Title,0,0,spot.DurationMs,"Archive","stream","Ready",[]){ArchiveSource=media,SeasonalTags=spot.SeasonalTags};
                additions.Add(item);
            }
            foreach(var block in blocks.Keys)if((block&spot.Blocks)!=0)blocks[block].Add(item.Id);
        }
        if(blocks.Values.All(s=>s.Count==0))return original;
        var updated=original with{Items=[..original.Items,..additions]};
        foreach(var (block,ids) in blocks)
            if(ids.Count>0)updated=CommercialSelections.Add(updated,General,block,ids);
        CommercialSelections.Validate(updated);
        return updated with{PendingChannels=original.PendingChannels.Union(CommercialSelections.Affected(original,updated)).ToArray()};
    }

    public static async Task InstallAsync(string folder)
    {
        var file=Path.Combine(folder,"general.json");
        if(new FileInfo(file).Length>16*1024*1024)throw new InvalidDataException("Invalid General Filler package.");
        var spots=JsonSerializer.Deserialize<GeneralFillerSpot[]>(File.ReadAllBytes(file))??throw new InvalidDataException();
        using var service=new CommercialService();
        var original=service.Store.Load();
        var merged=Merge(original,spots);
        if(ReferenceEquals(merged,original))return;
        var ready=await service.PrepareAsync(merged,null,CancellationToken.None,new HashSet<string>{General});
        service.Store.Save(ready,original.Revision);
    }
}
