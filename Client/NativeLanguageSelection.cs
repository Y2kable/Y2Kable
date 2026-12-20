using LibVLCSharp.Shared;
using Y2Kable.Core;
namespace Y2Kable;
internal static class NativeLanguageSelection
{
    // libVLC may return a display name ("English") instead of an ISO language code.
    internal static string NormalizeTrackLanguage(string? language)
    {
        var value = (language ?? "").Trim();
        var culture = System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures)
            .FirstOrDefault(c => string.Equals(c.EnglishName, value, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(c.NativeName, value, StringComparison.OrdinalIgnoreCase));
        return culture?.ThreeLetterISOLanguageName ?? LanguagePreferences.Normalize(value);
    }

    public static void Apply(MediaPlayer player,LanguagePreference preference)
    {
        if(!player.IsPlaying)return;
        using var media=player.Media;if(media is null)return;
        var tracks=media.Tracks.Where(t=>t.TrackType is TrackType.Audio or TrackType.Text)
            .Select(t=>new MediaLanguageTrack(t.Id,t.TrackType==TrackType.Audio?"audio":"subtitle",NormalizeTrackLanguage(t.Language),t.Description??"",false,false)).ToArray();
        var selected=LanguagePreferences.Select(tracks,preference);
        if(selected.Audio is {} audio && player.AudioTrack!=audio.Index)player.SetAudioTrack(audio.Index);
        var subtitle=selected.Subtitle?.Index ?? -1;if(player.Spu!=subtitle)player.SetSpu(subtitle);
    }
}
