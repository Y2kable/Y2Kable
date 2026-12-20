namespace Y2Kable.Core;

// Library metadata stays in the channel store; playback URLs are resolved only when opened.
public static class ArchiveLibrary
{
    public static bool IsIdentity(string path)=>Uri.TryCreate(path,UriKind.Absolute,out var uri)&&uri.Scheme=="archive"&&Guid.TryParse(uri.Host,out _)&&uri.AbsolutePath.Length==65&&uri.AbsolutePath[1..].All(Uri.IsHexDigit);
    public static IEnumerable<(string Channel,ArchiveVideo Video)> Videos(string? root=null,IReadOnlySet<string>? allowedChannels=null)
    {
        var store=new ChannelBrandingStore(root);
        if(!Directory.Exists(store.Root))yield break;
        foreach(var file in Directory.EnumerateFiles(store.Root,"*.json").Order(StringComparer.Ordinal))
        {
            var id=Path.GetFileNameWithoutExtension(file);
            if(!Guid.TryParse(id,out _)||allowedChannels is not null&&!allowedChannels.Contains(id))continue;
            var branding=store.Load(id);
            foreach(var video in (branding?.Archive?.Videos??[]).Concat(branding?.LibraryOnly??[]))if(!video.IsLibrary)yield return(id,video);
        }
    }
}
