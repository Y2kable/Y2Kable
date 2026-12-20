using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Y2Kable.Core;

public static class ArchiveMusic
{
    static readonly string[] Audio = [".mp3", ".m4a", ".ogg", ".opus", ".flac", ".wav", ".aac", ".aiff", ".wma", ".alac"];
    public static bool IsAudio(string name) => Audio.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    public sealed record Selection(MusicTrack[] Tracks, int Skipped);
    sealed record FileEntry(MusicTrack Track, string Original, string SortKey);

    public static async Task<Selection> Load(string address, Func<string,CancellationToken,Task<double>> probe,
        CancellationToken token, Func<string,CancellationToken,Task<string>>? read=null)
    {
        read ??= (url, ct) => InternetSource.Read(url, ct);
        var (item,file) = ArchiveCatalog.Address(address);
        var items = new Dictionary<string,Dictionary<string,FileEntry>>(StringComparer.Ordinal);
        async Task<Dictionary<string,FileEntry>> Catalog(string id)
        {
            if (!items.TryGetValue(id,out var entries))
            {
                if (items.Count >= 100) throw new IOException("This playlist references more than 100 Archive items.");
                entries = Parse(id,await read("https://archive.org/metadata/"+Uri.EscapeDataString(id),token));
                items.Add(id,entries);
            }
            return entries;
        }
        var candidates = new List<FileEntry>();
        int skipped=0;
        if (file is null)
        {
            var entries=await Catalog(item);
            // Archive's generated audio playlist, when present, supplies the item author's playback order.
            // Some items omit tracks there, so append the remainder in disc/track order.
            var listUri=new Uri(new ArchiveMedia(item,item+"_vbr.m3u").Url);
            try{
                var listing=await read(listUri.AbsoluteUri,token);
                foreach(var line in listing.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
                    if(line.StartsWith('#')||!Uri.TryCreate(listUri,line,out var uri)||!ArchiveMedia.TryFrom(uri.AbsoluteUri,out var media))continue;
                    if(media!.Item==item&&entries.TryGetValue(media.File,out var listed))candidates.Add(listed);
                }
            }catch(Exception ex) when(!token.IsCancellationRequested && ex is IOException or HttpRequestException or OperationCanceledException){ }
            candidates.AddRange(entries.Values.GroupBy(e=>e.Original).Select(g=>g.OrderBy(e=>Array.IndexOf(Audio,Path.GetExtension(e.Track.Archive!.File).ToLowerInvariant())).First())
                .OrderBy(e=>e.SortKey,StringComparer.OrdinalIgnoreCase));
        }
        else if (IsAudio(file))
        {
            if ((await Catalog(item)).TryGetValue(file,out var entry)) candidates.Add(entry);
        }
        else if (Path.GetExtension(file).ToLowerInvariant() is ".m3u" or ".m3u8")
        {
            var source=new Uri(new ArchiveMedia(item,file).Url);
            var listing=await read(source.AbsoluteUri,token);
            if(listing.Contains("#EXT-X-",StringComparison.OrdinalIgnoreCase))throw new IOException("Choose a song playlist rather than a streaming manifest.");
            var lines=listing.TrimStart('\uFEFF').Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Where(line=>!line.StartsWith('#')).Take(5001).ToArray();
            if(lines.Length>5000)throw new IOException("Choose a playlist with up to 5,000 entries.");
            foreach(var line in lines)
            {
                if(!Uri.TryCreate(source,line,out var url)||!ArchiveMedia.TryFrom(url.AbsoluteUri,out var media)||!IsAudio(media!.File)){skipped++;continue;}
                try{
                    if((await Catalog(media.Item)).TryGetValue(media.File,out var entry))candidates.Add(entry);else skipped++;
                }catch(Exception ex) when(!token.IsCancellationRequested && ex is HttpRequestException or IOException or JsonException){skipped++;}
            }
        }
        else throw new IOException("Choose an Internet Archive song, album or M3U track list.");
        var tracks=new List<MusicTrack>();
        var known=new HashSet<(string,string)>();
        foreach(var entry in candidates)
        {
            token.ThrowIfCancellationRequested();
            var t=entry.Track;
            if(!known.Add((t.Archive!.Item,entry.Original)))continue;
            if(t.DurationMs<1000){
                try { var duration=await probe(t.Archive.Url,token);if(double.IsFinite(duration)&&duration<=86400000)t=t with{DurationMs=(long)Math.Round(duration)}; }
                catch(Exception ex) when(!token.IsCancellationRequested && ex is IOException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception){ }
            }
            if(t.DurationMs is >=1000 and <=86400000)tracks.Add(t);else skipped++;
        }
        if(tracks.Count==0)throw new IOException("No accessible songs with usable durations were found.");
        return new(tracks.ToArray(),skipped);
    }

    static Dictionary<string,FileEntry> Parse(string item,string json)
    {
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        static string Field(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)?
            v.ValueKind==JsonValueKind.Array?string.Join(", ",v.EnumerateArray().Select(x=>x.ToString())):v.ToString():"";
        static string First(params string[] values)=>values.FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v))??"";
        static string Natural(string text)=>Regex.Replace(text,@"\d+",m=>m.Value.PadLeft(12,'0'));
        if(!root.TryGetProperty("files",out var files)||files.ValueKind!=JsonValueKind.Array||Field(root,"is_dark").Equals("true",StringComparison.OrdinalIgnoreCase))
            throw new IOException("This Archive item has no public track list.");
        root.TryGetProperty("metadata",out var album);
        if(Field(album,"access-restricted-item").Equals("true",StringComparison.OrdinalIgnoreCase))throw new IOException("This Archive item is restricted.");
        var byName=files.EnumerateArray().Where(f=>IsAudio(Field(f,"name"))&&Field(f,"private").ToLowerInvariant() is not ("true" or "1")).DistinctBy(f=>Field(f,"name")).ToDictionary(f=>Field(f,"name"));
        var entries=new Dictionary<string,FileEntry>(StringComparer.Ordinal);
        foreach(var (name,f) in byName)
        {
            var original=name;var seen=new HashSet<string>();var tags=f;
            while(byName.TryGetValue(original,out var parent)&&seen.Add(original)){
                tags=parent;var next=Field(parent,"original");if(!IsAudio(next))break;original=next;
            }
            string Tag(string key)=>First(Field(f,key),Field(tags,key));
            var source=new ArchiveMedia(item,name);
            var length=First(Tag("length"),Tag("duration"));double seconds=0;
            foreach(var part in length.Split(':')){if(!double.TryParse(part,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)||!double.IsFinite(value)||value<0){seconds=0;break;}seconds=seconds*60+value;}
            var t=new MusicTrack(source.Id,First(Tag("title"),Path.GetFileNameWithoutExtension(original)),First(Tag("artist"),Tag("creator"),Field(album,"creator")),
                First(Tag("album"),Field(album,"title")),seconds<=86400?(long)Math.Round(seconds*1000):0){Archive=source};
            var number=Tag("track");var disc=First(Tag("disc"),Tag("discnumber"),"1");
            entries[name]=new(t,original,Natural(disc)+"/"+(number.Length==0?"~":Natural(number))+"/"+Natural(original));
        }
        return entries;
    }
}
