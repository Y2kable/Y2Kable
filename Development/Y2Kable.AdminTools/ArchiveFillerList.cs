using System.IO;
using System.Net.Http;
using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

internal static class ArchiveFillerList
{
    internal sealed record Entry(string Url, string Title, double DurationMs);
    internal sealed record Document(int Version, Entry[] Entries);
    internal sealed record ReviewRow(string Title, string Status, CommercialItem? Item);
    const int MaxEntries = 10000;
    const int MaxBytes = 8 * 1024 * 1024;

    internal static Entry[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new IOException("Filler lists can be up to 8 MB.");
        var doc = JsonSerializer.Deserialize<Document>(stream);
        if (doc is not { Version: 1, Entries.Length: > 0 and <= MaxEntries })
            throw new IOException("Choose a Y2Kable filler list with 1 to 10,000 entries.");
        return doc.Entries;
    }

    internal static int Write(string path, IEnumerable<CommercialItem> selected)
    {
        var entries = selected.Where(i => i.ArchiveSource != null).DistinctBy(i => i.ArchiveSource)
            .Select(i => new Entry(i.ArchiveSource!.Url, i.Title, i.DurationMs)).ToArray();
        if (entries.Length is 0 or > MaxEntries) throw new IOException("Select 1 to 10,000 Internet Archive videos.");
        var data = JsonSerializer.SerializeToUtf8Bytes(new Document(1, entries), new JsonSerializerOptions { WriteIndented = true });
        if (data.Length > MaxBytes) throw new IOException("Select fewer videos to keep the list under 8 MB.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return entries.Length;
    }

    internal static async Task<List<ReviewRow>> Review(Entry[] entries, CommercialLibrary library,
        Func<string,CancellationToken,Task<ArchiveVideo[]>> load, IProgress<string>? progress, CancellationToken token)
    {
        var result = new List<ReviewRow>();
        var seen = new HashSet<ArchiveMedia>();
        var valid = new List<(ArchiveMedia Source, Entry Entry)>();
        var known = library.Items.Where(i => i.ArchiveSource != null).ToLookup(i => i.ArchiveSource!);
        foreach (var e in entries)
        {
            if (e?.Url is null || !ArchiveMedia.TryFrom(e.Url, out var source) || source == null)
                result.Add(new(e?.Title ?? "(Unnamed)", "Skipped · invalid video link", null));
            else if (seen.Add(source)) valid.Add((source,e));
            else result.Add(new(e.Title, "Skipped · repeated link", null));
        }
        CommercialScanner? scanner = null;
        foreach (var group in valid.GroupBy(row => row.Source.Item))
        {
            token.ThrowIfCancellationRequested();
            progress?.Report("Checking Internet Archive · " + group.Key);
            Dictionary<string,ArchiveVideo> catalog;
            try
            {
                var videos = await load(group.First().Source.Url, token).ConfigureAwait(false);
                catalog = videos.ToDictionary(v => v.File, StringComparer.Ordinal);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && SourceError(ex))
            {
                result.AddRange(group.Select(row => new ReviewRow(row.Entry.Title, "Skipped · listing unavailable", null)));
                continue;
            }
            foreach (var (source, entry) in group)
            {
                token.ThrowIfCancellationRequested();
                if (!catalog.TryGetValue(source.File, out var video))
                {
                    result.Add(new(entry.Title, "Skipped · video missing", null));
                    continue;
                }
                var existing = known[source].OrderBy(i => i.ImportOrigin != null).FirstOrDefault();
                if (existing != null) { result.Add(new(existing.Title, "Already in library", existing)); continue; }
                try
                {
                    var title = string.IsNullOrWhiteSpace(entry.Title) ? video.Title : entry.Title.Trim();
                    var duration = video.DurationMs > 0 ? video.DurationMs : entry.DurationMs;
                    scanner ??= new CommercialScanner(CommercialScanner.FindProbe());
                    var scanned = await scanner.ScanArchiveVideosAsync(new("", [], []),
                        [video with { Title = title, DurationMs = duration }], null, token).ConfigureAwait(false);
                    result.Add(new(title, "Ready to add", scanned.Items.Single()));
                }
                catch (Exception ex) when (!token.IsCancellationRequested && SourceError(ex))
                { result.Add(new(entry.Title, "Skipped · " + ex.Message, null)); }
            }
        }
        return result;
    }
    static bool SourceError(Exception e) => e is IOException or ArgumentException or JsonException
        or HttpRequestException or OperationCanceledException or FormatException or InvalidOperationException or System.ComponentModel.Win32Exception;

    internal static CommercialLibrary Assign(CommercialLibrary library, IEnumerable<ReviewRow> rows, string channel)
    {
        var items = rows.Select(r => r.Item).OfType<CommercialItem>().ToArray();
        var ids = library.Items.Select(i => i.Id).ToHashSet();
        library = library with { Items = library.Items.Concat(items.Where(i => ids.Add(i.Id))).ToArray() };
        var config = CommercialSelections.Channel(library,channel);
        var masks = CommercialTimeAssignments.Masks(library,channel);
        var activeSources = library.Items.Where(i => masks.ContainsKey(i.Id) && i.ArchiveSource != null)
            .Select(i => i.ArchiveSource).ToHashSet();
        var additions = items.Where(i => !activeSources.Contains(i.ArchiveSource)).Select(i => i.Id).ToArray();
        // Preserve existing hours, disabled sources and per-file exclusions.
        foreach (var block in CommercialSelections.Blocks.Prepend(0))
        {
            var selection = CommercialSelections.Selection(config,block);
            if (selection.Source is "disabled" or "inherit") continue;
            var add = additions.Except(selection.Excluded).ToArray();
            if (add.Length > 0)
                library = CommercialSelections.Set(library,channel,block,selection with { Additions = selection.Added.Union(add).ToArray() });
        }
        return library;
    }
}
