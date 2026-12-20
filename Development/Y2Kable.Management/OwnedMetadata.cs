using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    private async Task ValidateOwnedNfosWithTunarr(string folder, ProgramAnalysis analysis, CancellationToken token)
    {
        var paths = new[] { OwnedNfoPath(Path.Combine(folder,"tvshow.nfo")) }.Concat(analysis.Files.Where(f=>f.IsIncluded && f.IsRecognized)
            .Select(f=>OwnedNfoPath(Path.ChangeExtension(f.FullPath,".nfo"))));
        foreach(var batch in paths.Chunk(8))
        {
            var documents = batch.Select(path=>new { name=Path.GetFileName(path), xml=File.ReadAllText(path) }).ToArray();
            using var response = await _http.PostAsJsonAsync($"{_baseUrl}/api/y2kable/validate-metadata",new { documents },token);
            response.EnsureSuccessStatusCode();
            var result=await response.Content.ReadFromJsonAsync<JsonObject>(token);
            if(result?["valid"]?.GetValue<bool>() != true)
                throw new InvalidDataException("Tunarr rejected prepared metadata before scanning. Original files are untouched. " + result?["errors"]?.ToJsonString());
        }
    }

    // Input is always the ordinary sidecar path. A video whose real basename
    // ends in .Y2Kable still needs a distinct second label; never alias its NFO.
    internal static string OwnedNfoPath(string ordinary) => Path.ChangeExtension(ordinary, ".Y2Kable.nfo");

    // External files are read-only inputs. Normalize a known record, not arbitrary descendants.
    internal static XElement? ReadMetadataNfo(string ordinary)
    {
        foreach (var path in new[] { OwnedNfoPath(ordinary), ordinary }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var records = ReadMetadataRecords(path);
            if (records.Count == 1) return records[0];
        }
        // Kodi/FileBot also use movie.nfo for a single-movie folder. Do not apply
        // that folder-wide record to an arbitrary member of a multi-video folder.
        var folder = Path.GetDirectoryName(ordinary);
        if (folder is not null && !Path.GetFileName(ordinary).Equals("movie.nfo", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetFileName(ordinary).StartsWith("tvshow.", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(folder, "movie.nfo")) && Directory.EnumerateFiles(folder)
                .Count(p => VideoExtensions.Contains(Path.GetExtension(p))) == 1)
        {
            var records = ReadMetadataRecords(Path.Combine(folder, "movie.nfo"));
            if (records.Count == 1 && records[0].Name == "movie") return records[0];
        }
        return null;
    }

    internal static List<XElement> ReadMetadataRecords(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) return [];
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 4 * 1024 * 1024, ConformanceLevel = ConformanceLevel.Fragment };
            using var input = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
            using var reader = XmlReader.Create(input, settings);
            var roots = new List<XElement>();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element) roots.Add((XElement)XNode.ReadFrom(reader));
                else reader.Read();
            }
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "episodedetails", "episode", "movie", "tvshow" };
            var records = roots.SelectMany(root => known.Contains(root.Name.LocalName) ? new[] { root }
                : root.Elements().Where(e => known.Contains(e.Name.LocalName))).ToList();
            return records.Select(NormalizeMetadataRecord).ToList();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static XElement NormalizeMetadataRecord(XElement source)
    {
        var type = source.Name.LocalName.ToLowerInvariant();
        var result = new XElement(type == "episode" ? "episodedetails" : type);
        string? Value(params string[] names) => names.Select(name => source.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim())
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        void Copy(string name, params string[] aliases) { if (Value(new[] { name }.Concat(aliases).ToArray()) is { } value) result.Add(new XElement(name, value)); }
        Copy("title", "episodetitle", "episode_title", "name");
        Copy("plot", "description", "summary");
        Copy("showtitle", "seriesname"); Copy("originaltitle");
        foreach (var (name, aliases, min, max) in new[] {
            ("season", new[]{"seasonnumber", "season_number"}, 0, 999),
            ("episode", new[]{"episodenumber", "episode_number"}, 1, 9999),
            ("year", Array.Empty<string>(), 1800, 9999) })
            if (int.TryParse(Value(new[] { name }.Concat(aliases).ToArray()), out var number) && number >= min && number <= max)
                result.Add(new XElement(name, number));
        foreach (var name in new[] { "aired", "premiered" })
        {
            var date = Value(name, name == "aired" ? "airdate" : "releasedate");
            if (DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                result.Add(new XElement(name, parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
        foreach (var child in source.Elements())
        {
            var name = child.Name.LocalName.ToLowerInvariant();
            if (name is "tag" or "genre" || name.StartsWith("y2kable_"))
                result.Add(new XElement(name, child.Attributes(), child.Nodes()));
            if (name == "uniqueid" && child.Attribute("type") is { } idType && !string.IsNullOrWhiteSpace(child.Value))
                result.Add(new XElement("uniqueid", new XAttribute("type", idType.Value), child.Value.Trim()));
        }
        return result;
    }

    internal static ProgramCandidate InspectMetadata(ProgramCandidate file, bool saved,
        (int? Season, int? Episode)? filenameNumbers = null)
    {
        var ordinary = Path.ChangeExtension(file.FullPath, ".nfo");
        var owned = OwnedNfoPath(ordinary);
        var metadata = ReadMetadataNfo(ordinary);
        var records = ReadMetadataRecords(File.Exists(owned) ? owned : ordinary);
        var warning = "";
        EpisodeNumberConflict? conflict = null;
        var multiple = records.Count > 1;
        if (multiple) warning = "This NFO describes multiple episodes. Review this file as one combined Special, or exclude it; separate episode records are not supported yet.";
        else if ((File.Exists(ordinary) || File.Exists(owned)) && metadata is null)
            warning = "Existing NFO could not be read. Using other available metadata; the original will stay untouched.";
        else if (!saved && metadata is not null && !File.Exists(owned) && file.Kind == ProgramItemKind.Episode)
        {
            // Reuse the scanner's interpretation, including 1x02, loose numbers and season folders.
            // Only compare fields that both sources supply. Gaps still use the other source.
            var numbers = filenameNumbers ?? FilenameNumbers(file.FullPath, EpisodeFileDetails.Read(file.FileName, ""));
            var pair = new EpisodeNumberConflict(numbers.Season, numbers.Episode,
                (int?)metadata.Element("season"), (int?)metadata.Element("episode"));
            if (pair.SeasonDiffers || pair.EpisodeDiffers) conflict = pair;
        }
        return file with { HasOwnedNfo = File.Exists(owned), MetadataWarning = warning, MultipleMetadataEpisodes = multiple,
            NumberConflict = conflict, ExtraMetadata = metadata?.ToString(SaveOptions.DisableFormatting) };
    }

    // Recheck the sources at registration in case the external NFO changed after preview.
    internal static void ValidateNumberReview(ProgramCandidate fresh, ProgramCandidate edit)
    {
        if (edit.Kind != ProgramItemKind.Episode) return;
        if (edit.NeedsNumberReview)
            throw new InvalidDataException("Choose the filename or NFO numbers, or enter numbers manually for " + fresh.FileName);
        // A failed Tunarr scan can leave a labeled sidecar with the reviewed numbers.
        // Retrying the exact reviewed selection must remain possible in that case.
        if (fresh.HasOwnedNfo && fresh.NumberConflict == null &&
            fresh.Season == edit.Season && fresh.Episode == edit.Episode) return;
        if (fresh.NumberConflict != edit.NumberConflict)
            throw new InvalidDataException("Numbering sources changed. Scan again and review " + fresh.FileName);
    }

    internal static bool WriteOwnedMetadata(string path, XElement root)
    {
        if (!path.EndsWith(".Y2Kable.nfo", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only Y2Kable-owned NFOs may be written.");
        if (string.IsNullOrWhiteSpace(root.Element("title")?.Value)) throw new InvalidDataException("Metadata needs a title.");
        if (root.Name == "episodedetails" && (!int.TryParse(root.Element("season")?.Value, out var season) || season < 0 ||
            !int.TryParse(root.Element("episode")?.Value, out var episode) || episode < 1))
            throw new InvalidDataException("Episode metadata needs valid season and episode numbers.");
        if (!OwnedMetadataDiffers(path, root)) return false;
        var document = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            document.Save(pending);
            if (File.Exists(path)) File.Replace(pending, path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
        return true;
    }

    internal static bool OwnedMetadataDiffers(string path, XElement root)
    {
        root.SetElementValue("y2kable_metadata_version", "1");
        if (!File.Exists(path)) return true;
        var records = ReadMetadataRecords(path);
        if (records.Count != 1 || records[0].Element("y2kable_metadata_version")?.Value != "1")
            throw new IOException("A file already uses the Y2Kable metadata name but is damaged or not recognized. It was left untouched: " + path);
        return !XNode.DeepEquals(XDocument.Load(path).Root, root);
    }
}
