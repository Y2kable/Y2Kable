using LibVLCSharp.Shared;

namespace Y2Kable;

internal static class DirectPlayAudio
{
    // A new HLS program can replace the elementary-stream IDs and leave VLC
    // at audio track -1. Mute/volume are separate and must remain untouched.
    public static void RestoreSelection(MediaPlayer player)
    {
        if (!player.IsPlaying) return;
        var current = player.AudioTrack;
        var tracks = player.AudioTrackDescription.Where(t => t.Id >= 0).ToArray();
        if (tracks.Length == 0) return;
        var english = tracks.Where(t =>
            t.Name.Contains("English", StringComparison.OrdinalIgnoreCase) ||
            t.Name.Contains("[eng]", StringComparison.OrdinalIgnoreCase))
            .Select(t => (int?)t.Id).FirstOrDefault();
        // Streams may be announced separately: prefer English when it arrives
        // even if the only track available a moment earlier was Japanese.
        if (english is int preferred && current != preferred)
            player.SetAudioTrack(preferred);
        else if (current < 0)
            player.SetAudioTrack(tracks[0].Id);
    }
}
