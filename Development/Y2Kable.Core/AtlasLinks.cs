using System.Security.Cryptography;
using System.Text.Json;

namespace Y2Kable.Core;

// The dependency list belongs to the application. A portable file cannot name
// arbitrary channels, local paths or machine-specific GUIDs to read.
public static class AtlasLinks
{
    public static readonly Guid Vin = new("a65b6e5f-c8bf-588e-b1d4-1cb1dcbfa1d2");
    public static readonly (string Name, Guid Vin)[] Required = [
        ("Untamed", new("a474df9f-13cc-53fc-8c77-952c55286707")),
        ("Frontier", new("60ea4d74-fcfc-5b78-be96-3a165ba144c0")),
        ("Historia", new("52244fdd-23c1-5c76-bffc-ba554db1836e"))
    ];
    public static string Policies => Path.Combine(BetaPaths.LocalData(),"Y2Kable","AdminTools","channels");
    public static Guid Package(string id,string? folder=null)
    {
        var path=Path.Combine(folder??Policies,Guid.Parse(id)+".json");
        if(!File.Exists(path))return Guid.Empty;
        using var json=JsonDocument.Parse(File.ReadAllBytes(path));
        return json.RootElement.TryGetProperty("channelVin",out var value)&&Guid.TryParse(value.GetString(),out var vin)?vin:Guid.Empty;
    }

    public static string[] Resolve(ChannelBrandingStore store,string? folder=null,bool kids=false,bool max=false)
    {
        folder??=Policies;
        var installed=Directory.EnumerateFiles(folder,"*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Where(id=>Guid.TryParse(id,out _)&&File.Exists(store.PathFor(id)))
            .Order(StringComparer.Ordinal).ToLookup(id=>Package(id,folder));
        return (max?ClubhouseMax.Required:kids?KidsSources.Required:Required).Select(p=>installed[p.Vin].FirstOrDefault()??
            throw new IOException($"{(max?"Cartoon Clubhouse Max":kids?"Y2K Kids":"Atlas")} requires {p.Name}. Restore it through the Host updater.")).ToArray();
    }

    // Two known series span Frontier and Historia. Other programs retain their
    // author keys, including unrelated shows that happen to share a title.
    static string Key(string key)=>key switch {
        "4abeef0e85b2aaeb7b29af8125c3c6df23a7c0c521fb94d6771ba670586db331"=>"682aa23dacb1bfa27bab61f12f752fa64d950655fd0bfa4269890f89569bfbce",
        "57f89f07d9f4c0bdd9033758f89dae935b49a57e96cc0eea49907b625f3156cd"=>"5d21a0fd619aa2077bec8ee6d2bd6707a77d19ee0cdd3368b0e663f56e774188",
        _=>key
    };
    public static ArchiveChannel Expand(ArchiveChannel channel,ChannelBrandingStore store,string? folder=null)
    {
        if(channel.AtlasRarity is not {} weights)return channel;
        var rows=channel.Videos.ToList();
        var ids=rows.Select(v=>v.Id).ToHashSet();
        var own=channel.KidsLinks?rows.ToLookup(v=>v.ProgramKey):null;
        var sources=Resolve(store,folder,channel.KidsLinks,channel.ClubhouseLinks);
        for(int index=0;index<sources.Length;index++)
        {
            var id=sources[index];
            var owner=Guid.Parse(id);
            if(store.Load(id)?.Archive is not {AtlasRarity:null} source)
                throw new IOException("A linked source is no longer an Internet Archive channel.");
            foreach(var v in source.Videos)
            {
                if(v.IsLibrary||!v.Enabled||v.ImportOrigin?.ChannelId!=owner||!ids.Add(v.Id))continue;
                if(channel.ClubhouseLinks){
                    if(ClubhouseMax.Eligible(v))
                        rows.Add(KidsSources.Project(channel,v,null) with{Mode=v.Mode});
                    continue;
                }
                if(channel.KidsLinks){
                    if(KidsSources.Eligible(KidsSources.Required[index].Vin,v))
                        rows.Add(KidsSources.Project(channel,v,own![v.ProgramKey].FirstOrDefault()));
                    continue;
                }
                var key=Key(v.ProgramKey);
                rows.Add(v with{ProgramKey=key,Frequency=weights.GetValueOrDefault(key,50),Blocks=0,DaypartWeights=null,
                    Mode=key=="5d21a0fd619aa2077bec8ee6d2bd6707a77d19ee0cdd3368b0e663f56e774188"?"sequential":v.Mode,
                    OutOfRotation=false,IncludeOnDemand=false,Placement=null,PreShowBumpers=[]});
            }
        }
        return channel with{Videos=rows.ToArray()};
    }
    public static string Fingerprint(ArchiveChannel expanded) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(expanded.Videos)));

    public static ChannelBranding? Playback(this ChannelBrandingStore store,string id)
    {
        var value=store.Load(id);
        return value?.Archive?.AtlasRarity is null?value:value with{Archive=Expand(value.Archive,store)};
    }

    // Invoked only after visibility, family and On Demand filters. Retain a
    // permitted alternative when the preferred origin isn't visible.
    public static IEnumerable<(string Channel,ArchiveVideo Video)> Catalog(IEnumerable<(string Channel,ArchiveVideo Video)> permitted)
    {
        const string common="eece12514089492036b4f0a3cb04cc97ab87a6cfca0e180abbe0ded0b0eef47f";
        var items=permitted.ToArray();
        bool Owned((string Channel,ArchiveVideo Video) x,Guid vin)=>x.Video.Id==common&&x.Video.ImportOrigin?.ChannelId.ToString()==x.Channel&&Package(x.Channel)==vin;
        if(!items.Any(x=>Owned(x,Required[1].Vin)) || !Directory.EnumerateFiles(Policies,"*.json")
            .Select(Path.GetFileNameWithoutExtension).OfType<string>().Any(id=>Guid.TryParse(id,out _)&&Package(id)==Vin))return items;
        return items.Where(x=>!Owned(x,Required[2].Vin));
    }
}
