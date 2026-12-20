using System.Globalization;

namespace Y2Kable.Core;

public sealed record MediaLanguageTrack(int Index, string Kind, string Language, string Title, bool Default, bool Forced)
{
    public string Label => $"{LanguagePreferences.Name(Language)}{(Title.Length == 0 ? "" : " — " + Title)} (track {Index})";
    public bool Partial => Forced || new[] { "signs", "songs", "commentary" }.Any(s => Title.Contains(s, StringComparison.OrdinalIgnoreCase));
}
public sealed record LanguagePreference(string Audio = "eng", string Subtitles = "auto", string SubtitleLanguage = "eng", int? AudioTrack = null, int? SubtitleTrack = null);
public sealed record LanguageSelection(MediaLanguageTrack? Audio, MediaLanguageTrack? Subtitle, string Description);

public static class LanguagePreferences
{
    // Local live playback reads the same per-file/show preferences as the server.
    public static LanguagePreference ForMediaFile(string mediaPath)
    {
        var full = Path.GetFullPath(mediaPath);
        var folder = Path.GetDirectoryName(full);
        for (var depth = 0; folder is not null && depth < 20; depth++, folder = Path.GetDirectoryName(folder))
        {
            var manifest = Path.Combine(folder, ".y2kable-program.json");
            if (!File.Exists(manifest)) continue;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
            var root = doc.RootElement;
            if (!root.TryGetProperty("Items", out var items)) continue;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("RelativePath", out var path) || path.GetString() is not { } relative) continue;
                if (!string.Equals(Path.GetFullPath(Path.Combine(folder, relative)), full, StringComparison.OrdinalIgnoreCase)) continue;
                static IEnumerable<string> Tags(System.Text.Json.JsonElement e) => e.TryGetProperty("Tags", out var tags)
                    ? tags.EnumerateArray().Select(t => t.GetString()!).Where(t => t is not null) : [];
                return Resolve(Tags(root), Tags(item));
            }
        }
        return new();
    }
    private const string Prefix = "y2k-language:";
    public static bool IsTag(string tag) => tag.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
    public static string Normalize(string? value)
    {
        var code = (value ?? "und").Trim().ToLowerInvariant();
        if (code is "" or "unknown" or "unspecified") return "und";
        try { return CultureInfo.GetCultureInfo(code).ThreeLetterISOLanguageName; }
        catch (CultureNotFoundException) { return code switch { "jpn" => "jpn", "ger" => "deu", "fre" => "fra", "chi" => "zho", _ => code }; }
    }
    public static string Name(string code)
    {
        code = Normalize(code);
        if (code == "und") return "Unspecified";
        return CultureInfo.GetCultures(CultureTypes.NeutralCultures).FirstOrDefault(c => c.ThreeLetterISOLanguageName == code)?.EnglishName ?? code;
    }
    public static LanguagePreference? Read(IEnumerable<string> tags)
    {
        var tag = tags.LastOrDefault(IsTag);
        if (tag is null) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<LanguagePreference>(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(tag[Prefix.Length..]))); }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException) { throw new InvalidDataException("Saved language preferences are unreadable.", ex); }
    }
    public static LanguagePreference Resolve(IEnumerable<string> parent, IEnumerable<string> file) => Read(file) ?? Read(parent) ?? new();
    public static string[] Set(IEnumerable<string> tags, LanguagePreference? preference) => tags.Where(t => !IsTag(t)).Concat(preference is null ? [] : new[] { Prefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(preference))) }).ToArray();
    public static LanguageSelection Select(IEnumerable<MediaLanguageTrack> tracks, LanguagePreference preference)
    {
        var all = tracks.ToArray();
        var audio = all.Where(t => t.Kind == "audio").ToArray();
        var chosen = audio.FirstOrDefault(t => t.Index == preference.AudioTrack)
            ?? audio.Where(t => Normalize(t.Language) == Normalize(preference.Audio)).OrderBy(t => t.Partial).ThenByDescending(t => t.Default).FirstOrDefault()
            ?? audio.OrderBy(t => t.Partial).ThenByDescending(t => t.Default).FirstOrDefault();
        var wantSubtitles = preference.Subtitles == "always" || (preference.Subtitles == "auto" && chosen is not null && Normalize(chosen.Language) != "eng");
        var subtitle = !wantSubtitles ? null : all.FirstOrDefault(t => t.Kind == "subtitle" && t.Index == preference.SubtitleTrack)
            ?? all.Where(t => t.Kind == "subtitle" && Normalize(t.Language) == Normalize(preference.SubtitleLanguage) && !t.Partial).OrderByDescending(t => t.Default).FirstOrDefault();
        return new(chosen, subtitle, (chosen is null ? "No audio" : Name(chosen.Language)) + " · " +
            (subtitle is not null ? Name(subtitle.Language) + " subtitles" : wantSubtitles ? Name(preference.SubtitleLanguage) + " subtitles unavailable" : "Subtitles off"));
    }
}
