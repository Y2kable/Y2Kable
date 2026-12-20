namespace Y2Kable.Core;

// Snapshot taken at import. The local channel ID distinguishes repeated imports.
public sealed record ChannelImportOrigin(Guid ChannelId, string Name);

// Source identity shared with ordinary Archive programming. URLs are reconstructed,
// so equivalent details/download addresses do not create separate library entries.
public sealed record ArchiveMedia(string Item,string File)
{
    public string Url=>new ArchiveVideo(Item,File,"", "",0).Url;
    public string Id=>new ArchiveVideo(Item,File,"", "",0).Id;
    public void Validate(){var parsed=ArchiveCatalog.Address(Url);if(parsed.Item!=Item||parsed.File!=File||string.IsNullOrWhiteSpace(File))throw new ArgumentException("Choose an Archive video.");}
    public static ArchiveMedia From(string url){var (item,file)=ArchiveCatalog.Address(url);if(string.IsNullOrWhiteSpace(file))throw new ArgumentException("Choose a specific Archive video.");var value=new ArchiveMedia(item,file);value.Validate();return value;}
    public static bool TryFrom(string? url,out ArchiveMedia? source){try{source=From(url!);return true;}catch(ArgumentException){source=null;return false;}catch(UriFormatException){source=null;return false;}}
}
