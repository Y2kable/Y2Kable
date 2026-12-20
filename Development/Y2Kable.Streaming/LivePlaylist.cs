using System.Globalization;
namespace Y2Kable;
public static class LivePlaybackClock
{
    private sealed record SavedClock(DateTimeOffset Epoch, double DelaySeconds);
    public static TimeSpan Resolve(string? file, DateTimeOffset epoch, DateTimeOffset now, TimeSpan preferredDelay)
    {
        // A cold stream has no past footage. Lock it to the current clock instead of replaying its
        // opening segments until a buffer exists. Keep that choice for this upstream session, even
        // across player restarts. Tunarr removes the sidecar along with its temporary stream files.
        if (file is not null)
        {
            try
            {
                var saved = System.Text.Json.JsonSerializer.Deserialize<SavedClock>(File.ReadAllText(file));
                if (saved?.Epoch == epoch && saved.DelaySeconds >= 0 && saved.DelaySeconds <= preferredDelay.TotalSeconds)
                    return TimeSpan.FromSeconds(saved.DelaySeconds);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        var selected = now - epoch >= preferredDelay + TimeSpan.FromSeconds(12) ? preferredDelay : TimeSpan.Zero;
        if (file is not null)
        {
            try { File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new SavedClock(epoch, selected.TotalSeconds))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return selected;
    }
}

public static class LivePlaylist
{
    private sealed record Segment(double Duration, DateTimeOffset? Start, string Uri, int Discontinuity, string? Presentation);

    public static string Rewrite(string playlist, Uri source, DateTimeOffset liveTime)
    {
        var segments = new List<Segment>();
        long sequence = 0;
        var disc = 0;
        var targetDuration = 4d;
        double? duration = null;
        DateTimeOffset? start = null;string? presentation=null;
        foreach (var line in playlist.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:")) long.TryParse(line[22..], out sequence);
            else if (line.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE:")) int.TryParse(line[30..], out disc);
            else if (line == "#EXT-X-DISCONTINUITY") disc++;
            else if (line.StartsWith("#EXT-X-TARGETDURATION:")) double.TryParse(line[22..], CultureInfo.InvariantCulture, out targetDuration);
            else if (line.StartsWith("#EXTINF:")) duration = double.Parse(line[8..].Split(',')[0], CultureInfo.InvariantCulture);
            else if (line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:")) start = DateTimeOffset.Parse(line[25..], CultureInfo.InvariantCulture);
            else if(line.StartsWith("#Y2KABLE-PRESENTATION:"))presentation=line;
            else if (!line.StartsWith('#') && duration is { } seconds)
            {
                segments.Add(new(seconds, start, new Uri(source, line).AbsoluteUri, disc, presentation));
                start = start?.AddSeconds(seconds);
                duration = null;presentation=null;
            }
        }
        if (segments.Count == 0) throw new InvalidDataException("Tunarr has not produced video segments yet.");
        // Allow three target durations of lookahead so playback can continue between playlist reloads.
        // A cold channel starts with the first available segments.
        var headroom = TimeSpan.FromSeconds(3 * targetDuration);
        var end = segments.FindLastIndex(s => s.Start is { } time && time.AddSeconds(s.Duration) <= liveTime + headroom) + 1;
        if (segments.All(s => s.Start is null)) end = segments.Count;
        end = Math.Min(segments.Count, Math.Max(3, end));
        // Keep the advertised window below Tunarr's retention limit to allow for concurrent cleanup.
        var first = Math.Max(0, end - 8);
        var chosen = segments.GetRange(first, end - first);
        var lines = new List<string>
        {
            "#EXTM3U", "#EXT-X-VERSION:6",
            $"#EXT-X-TARGETDURATION:{Math.Ceiling(Math.Max(targetDuration, chosen.Max(s => s.Duration)))}",
            $"#EXT-X-MEDIA-SEQUENCE:{sequence + first}",
            $"#EXT-X-DISCONTINUITY-SEQUENCE:{chosen[0].Discontinuity}",
            "#EXT-X-INDEPENDENT-SEGMENTS",
            $"#EXT-X-START:TIME-OFFSET=-{Math.Min(chosen.Sum(s => s.Duration),3 * targetDuration).ToString("0.000000", CultureInfo.InvariantCulture)},PRECISE=NO"
        };
        disc = chosen[0].Discontinuity;
        foreach (var segment in chosen)
        {
            if (segment.Discontinuity != disc) lines.Add("#EXT-X-DISCONTINUITY");
            disc = segment.Discontinuity;
            lines.Add($"#EXTINF:{segment.Duration.ToString("0.000000", CultureInfo.InvariantCulture)},");
            if (segment.Start is { } time) lines.Add($"#EXT-X-PROGRAM-DATE-TIME:{time:O}");
            if(segment.Presentation is not null)lines.Add(segment.Presentation);
            lines.Add(segment.Uri);
        }
        return string.Join('\n', lines) + "\n";
    }
}
