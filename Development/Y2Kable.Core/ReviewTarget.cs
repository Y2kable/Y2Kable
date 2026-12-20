using System.Security.Cryptography;
using System.Text;

namespace Y2Kable.Core;

// The paired viewer sends only an opaque catalog identity or a scheduled slot.
// The Host resolves paths and metadata from its own catalog or playback timeline.
public sealed record ReviewTarget(string Channel,string Key,long At,string? CatalogId)
{
    public static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        path.StartsWith("archive://",StringComparison.Ordinal)?path:Path.GetFullPath(path).ToUpperInvariant()))).ToLowerInvariant();
    public static ArchiveWarning Current(ActivePlaybackState active,string channel)
    {
        var s=active.Segment;
        var title=s.Kind=="program"?string.Join(" – ",new[]{active.Parent?.ShowName,active.Parent?.Title}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct()):s.FillerTitle;
        return Mark(active.ChannelId,channel,s.Id,s.Kind,s.Path,title);
    }
    public static ArchiveWarning Demand(OnDemandCatalogItem item,ChannelBrandingStore branding)
    {
        if(item.IsArchive){
            var id=item.ArchiveChannelId!;
            var v=branding.Load(id)?.Archive?.Videos.FirstOrDefault(x=>x.Id==item.ArchiveMediaId && !x.IsLibrary && x.Enabled && x.IncludeOnDemand)
                ?? throw new IOException("Selection unavailable.");
            return Mark(id,v.ImportOrigin?.Name??"On Demand",v.Id,"program",v.Url,v.Show+" – "+v.Title);
        }
        return Mark(Guid.Empty.ToString(),"On Demand","","program",item.Path,item.Title);
    }
    static ArchiveWarning Mark(string id,string channel,string media,string kind,string? path,string? title)
    {
        if(string.IsNullOrEmpty(path)||kind is not ("program" or "commercial" or "bumper"))throw new ArgumentException("No current file.");
        bool local=!ArchiveMedia.TryFrom(path,out var source);
        if(local && !Path.IsPathFullyQualified(path))throw new ArgumentException("Not a local file.");
        return new ArchiveWarning(Guid.NewGuid(),id,channel,local?Hash(path):media,kind,
            string.IsNullOrWhiteSpace(title)?Path.GetFileName(path):title,local?path:source!.Url,DateTimeOffset.UtcNow,"Marked for review"){Manual=true,Local=local};
    }
}
