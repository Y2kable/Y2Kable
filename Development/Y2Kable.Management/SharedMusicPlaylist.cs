using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed record SharedSong(string Item,string File,string Title,string Artist,string Album,long DurationMs,bool Enabled);
public sealed record SharedMusicPlaylist(SharedSong[] Songs,bool AutoShuffle,string Description,MusicAppearance Appearance)
{
    internal static SharedMusicPlaylist? Export(MusicBroadcast? broadcast)
    {
        if(broadcast is null)return null;
        var songs=broadcast.Tracks.Where(t=>t.Archive is not null).Select(t=>new SharedSong(t.Archive!.Item,t.Archive.File,t.Title,t.Artist,t.Album,t.DurationMs,t.Enabled)).ToArray();
        return new(songs,broadcast.AutoShuffle,broadcast.Description,broadcast.Appearance);
    }
    internal MusicBroadcast Import()
    {
        if(Songs is null||Songs.Length>50000)throw new IOException("Invalid music track list.");
        var tracks=Songs.Select(song=>{
            if(song is null||string.IsNullOrWhiteSpace(song.Item)||string.IsNullOrWhiteSpace(song.File))throw new IOException("Missing Archive song reference.");
            var media=new ArchiveMedia(song.Item,song.File);media.Validate();
            return new MusicTrack(media.Id,song.Title,song.Artist,song.Album,song.DurationMs){Archive=media,Enabled=song.Enabled,FromPackage=true};
        }).ToArray();
        var result=new MusicBroadcast(0,tracks){AutoShuffle=AutoShuffle,Description=Description,Appearance=Appearance};
        result.Validate();return result;
    }
    internal static MusicBroadcast Merge(MusicBroadcast current,MusicBroadcast incoming)
    {
        // Personal songs keep their relative positions among the author's slots.
        // A matching manually added reference already belongs to the recipient.
        var personal=current.Tracks.Where(t=>!t.FromPackage).Select(t=>t.Id).ToHashSet();
        var replacements=new Queue<MusicTrack>(incoming.Tracks.Where(t=>!personal.Contains(t.Id)));
        var tracks=new List<MusicTrack>();
        foreach(var song in current.Tracks){
            if(!song.FromPackage)tracks.Add(song);
            else if(replacements.TryDequeue(out var replacement))tracks.Add(replacement);
        }
        tracks.AddRange(replacements);
        return current with{Tracks=tracks.ToArray()};
    }
}
