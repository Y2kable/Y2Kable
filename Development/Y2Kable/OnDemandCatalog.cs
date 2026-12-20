using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Y2Kable;

public sealed record OnDemandCatalogItem(
    string Title,
    string Kind,
    string DurationText,
    string Description,
    string Path,
    bool IsFavorite = false,
    string SeriesTitle = "",
    IReadOnlyList<OnDemandCatalogItem>? Children = null)
{
    public string[] ChannelIds {get;init;}=[];
    public bool OutOfRotation {get;init;}
    public bool IsSeries => Kind == "TV SERIES" && Children is { Count: > 0 };
    public string? StreamId { get; init; }
    public bool CropTo43 { get; init; }
    public Y2Kable.Core.ChannelImportOrigin? ImportOrigin { get; init; }
    public string SourceLabel {get;init;}="";
    public string? ArchiveChannelId {get;init;}
    public string? ArchiveMediaId {get;init;}
    public bool IsArchive => ArchiveChannelId is not null && ArchiveMediaId is not null;
    public Y2Kable.Core.LanguagePreference Languages { get; init; } = new();
}

public static partial class OnDemandCatalogLoader
{
    public const string LibraryPath =
        "<configured-legacy-library>";

    public static IReadOnlyList<OnDemandCatalogItem> Load(bool kidMode = false, string libraryPath = LibraryPath,
        string programFolder = ProgramContentCatalog.DefaultFolder, string mediaRoot = ProgramContentCatalog.DefaultMediaRoot, string? brandingRoot=null, IReadOnlySet<string>? allowedArchiveChannels=null)
    {
        var runtime = Y2Kable.Core.Y2KableRuntimeConfig.Load();
        if (libraryPath == LibraryPath) libraryPath = runtime.LegacyLibraryPath;
        if (programFolder == ProgramContentCatalog.DefaultFolder) programFolder = runtime.ProgramCatalogRoot;
        if (mediaRoot == ProgramContentCatalog.DefaultMediaRoot) mediaRoot = runtime.MediaRoot;
        using var document = JsonDocument.Parse(File.Exists(libraryPath) ? File.ReadAllText(libraryPath) : "{\"items\":[]}");
        var itemsElement = document.RootElement.TryGetProperty("items", out var found) && found.ValueKind == JsonValueKind.Array ? found : default;
        var managedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var managed = ProgramContentCatalog.Load(programFolder, mediaRoot,managedPaths);
        var availability = new Y2Kable.Library.MediaAvailability(mediaRoot, programFolder,includeOutOfRotation:true);
        managedPaths.UnionWith(managed.Select(p=>p.Path));

        var television = new Dictionary<string, SeriesAccumulator>(StringComparer.OrdinalIgnoreCase);
        var movies = new Dictionary<string, OnDemandCatalogItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in itemsElement.ValueKind == JsonValueKind.Array ? itemsElement.EnumerateArray().ToArray() : [])
        {
            var fullPath = ReadString(item, "fullPath");
            if (!availability.PathAvailable(fullPath) || managedPaths.Contains(fullPath)) continue;
            var relativePath = ReadString(item, "relativePath");
            var folder = ReadString(item, "showFolder");
            var collection = ReadString(item, "seasonOrCollection");
            var durationMs = ReadDouble(item, "durationMs");
            var metadata = item.TryGetProperty("metadata", out var metadataElement)
                ? metadataElement
                : default;
            var displayTitle = ReadString(metadata, "displayTitle");
            var description = ReadString(metadata, "description");

            var sidecarTags = ProgramContentCatalog.ReadSidecarTags(fullPath);
            var isMovie = sidecarTags.Contains("movies", StringComparer.OrdinalIgnoreCase) ||
                          collection.Contains("movie", StringComparison.OrdinalIgnoreCase) ||
                          relativePath.Contains("\\Movie", StringComparison.OrdinalIgnoreCase) ||
                          relativePath.Contains("/Movie", StringComparison.OrdinalIgnoreCase);
            if (isMovie)
            {
                var title = CleanMovieTitle(string.IsNullOrWhiteSpace(displayTitle)
                    ? System.IO.Path.GetFileNameWithoutExtension(fullPath)
                    : displayTitle);
                if (string.IsNullOrWhiteSpace(title)) continue;
                movies.TryAdd(title, new OnDemandCatalogItem(
                    title,
                    "MOVIE",
                    FormatDuration(durationMs),
                    string.IsNullOrWhiteSpace(description) ? "Available in the Y2Kable movie library." : description,
                    fullPath));
                continue;
            }

            var seriesTitle = NormalizeSeriesTitle(folder);
            if (string.IsNullOrWhiteSpace(seriesTitle)) continue;
            if (!television.TryGetValue(seriesTitle, out var accumulator))
            {
                accumulator = new SeriesAccumulator(seriesTitle, fullPath);
                television.Add(seriesTitle, accumulator);
            }
            accumulator.EpisodeCount++;
            accumulator.Episodes.Add((LegacyEpisodeOrder(relativePath), new OnDemandCatalogItem(
                string.IsNullOrWhiteSpace(displayTitle) ? CleanMovieTitle(Path.GetFileNameWithoutExtension(fullPath)) : displayTitle,
                EpisodeCode(relativePath), FormatDuration(durationMs), description, fullPath, false, seriesTitle)));
            if (string.IsNullOrWhiteSpace(accumulator.Description) && !string.IsNullOrWhiteSpace(description))
                accumulator.Description = description;
        }

        var store=new Y2Kable.Core.ChannelBrandingStore(brandingRoot);
        var assigned=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var originals=new List<(string Channel,Y2Kable.Core.ArchiveVideo Video)>();
        var links=new Dictionary<string,List<string>>();
        var atlas=new List<string>();
        var maxChannels=new List<string>();
        string? maxOwner=null;
        var kids=new List<string>();
        var kidsOwners=new Dictionary<string,Guid>();
        var policies=Y2Kable.Core.AtlasLinks.Policies;
        if(Directory.Exists(store.Root))
        foreach(var file in Directory.EnumerateFiles(store.Root,"*.json")){
            var id=Path.GetFileNameWithoutExtension(file);
            if(!Guid.TryParse(id,out _) || allowedArchiveChannels!=null && !allowedArchiveChannels.Contains(id))continue;
            if(kidMode && allowedArchiveChannels==null && File.Exists(Path.Combine(policies,id+".json"))){
                using var policy=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(policies,id+".json")));
                if(policy.RootElement.TryGetProperty("hideDuringKidMode",out var hidden)&&hidden.ValueKind==JsonValueKind.True)continue;
            }
            var b=store.Load(id);if(b==null)continue;
            if(b.Archive?.ClubhouseLinks==true)maxChannels.Add(id);
            else if(b.Archive?.KidsLinks==true)kids.Add(id);
            else if(b.Archive?.AtlasRarity!=null)atlas.Add(id);
            foreach(var v in b.Archive?.Videos??[]){
                if(!v.Enabled || kidMode && v.Adult)continue;
                if(v.IsLibrary){
                    if(!assigned.TryGetValue(v.LibraryFile!,out var set))assigned[v.LibraryFile!]=set=[];
                    set.Add(id);
                }else if(v.IncludeOnDemand)originals.Add((id,v));
            }
            if(b.Archive!=null)foreach(var v in b.LibraryOnly)
                if(!v.IsLibrary&&v.Enabled&&v.IncludeOnDemand&&(!kidMode||!v.Adult))originals.Add((id,v));
        }
        if(atlas.Count>0 && Directory.Exists(policies)){
            try{foreach(var key in Y2Kable.Core.AtlasLinks.Resolve(store))links[key]=atlas;}
            catch(IOException){ /* An incomplete Atlas installation has no linked rows. */ }
        }
        if(maxChannels.Count>0 && Directory.Exists(policies)){
            try{maxOwner=Y2Kable.Core.AtlasLinks.Resolve(store,max:true).Single();}
            catch(IOException){ /* No fallback to other channels. */ }
        }
        if(kids.Count>0 && Directory.Exists(policies)){
            try{
                var owners=Y2Kable.Core.AtlasLinks.Resolve(store,kids:true);
                for(int i=0;i<owners.Length;i++)kidsOwners[owners[i]]=Y2Kable.Core.KidsSources.Required[i].Vin;
            }catch(IOException){ /* Keep the original On Demand entries if a source is missing. */ }
        }
        string[] LocalChannels(ProgramContent p)=>p.ChannelIds.Concat(assigned.GetValueOrDefault(p.Path)??[])
            .Where(id=>allowedArchiveChannels==null||allowedArchiveChannels.Contains(id)).Distinct().ToArray();
        foreach (var item in managed.Where(p => (p.Enabled || p.OutOfRotation && !p.Movie) && p.OnDemand && (!kidMode || !p.Adult) && availability.PathAvailable(p.Path)))
        {
            if (item.Movie)
                movies.TryAdd(item.Path, new(item.Title, "MOVIE", "", item.Summary, item.Path) { ChannelIds=LocalChannels(item), CropTo43 = item.CropTo43, Languages=item.Languages });
            else
            {
                if (!television.TryGetValue(item.Show, out var series))
                    television[item.Show] = series = new SeriesAccumulator(item.Show, item.Path);
                series.EpisodeCount++;
                series.Episodes.Add(($"{item.Season:D4}-{item.Episode:D6}-{item.Title}", new OnDemandCatalogItem(
                    item.Title, item.Season.HasValue && item.Episode.HasValue ? $"S{item.Season:00}E{item.Episode:00}" : "EPISODE",
                    "", item.Summary, item.Path, false, item.Show) { OutOfRotation=item.OutOfRotation, ChannelIds=LocalChannels(item), CropTo43 = item.CropTo43, Languages=item.Languages }));
            }
        }
        var results = television.Values
            .OrderBy(series => series.Title, StringComparer.OrdinalIgnoreCase)
            .Select(series => new OnDemandCatalogItem(
                series.Title,
                "TV SERIES",
                $"{series.EpisodeCount} EPISODE{(series.EpisodeCount == 1 ? string.Empty : "S")}",
                $"Browse {series.EpisodeCount} available episode{(series.EpisodeCount == 1 ? string.Empty : "s")} of {series.Title}.",
                series.Path, false, series.Title,
                series.Episodes.OrderBy(episode=>episode.Item.OutOfRotation).ThenBy(episode => episode.SortKey, StringComparer.OrdinalIgnoreCase).Select(episode => episode.Item).ToArray()))
            .Concat(movies.Values.OrderBy(movie => movie.Title, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var filtered=Y2Kable.Core.PreferredSources.Load(store.Root).Filter(originals.ToArray()).ToArray();
        var memberships=new Dictionary<(Guid?,string),HashSet<string>>();
        foreach(var (id,v) in filtered){
            if(!memberships.TryGetValue((v.ImportOrigin?.ChannelId,v.Id),out var set))memberships[(v.ImportOrigin?.ChannelId,v.Id)]=set=[];
            set.Add(id);
            if(links.TryGetValue(id,out var linked)&&v.ImportOrigin?.ChannelId.ToString()==id)set.UnionWith(linked);
            if(id==maxOwner && v.ImportOrigin?.ChannelId.ToString()==id && Y2Kable.Core.ClubhouseMax.Eligible(v))set.UnionWith(maxChannels);
            if(kidsOwners.TryGetValue(id,out var owner) && v.ImportOrigin?.ChannelId.ToString()==id &&
                Y2Kable.Core.KidsSources.Eligible(owner,v))set.UnionWith(kids);
        }
        var archive=Y2Kable.Core.AtlasLinks.Catalog(filtered)
            .OrderBy(p=>p.Video.OutOfRotation).DistinctBy(p=>(p.Video.ImportOrigin?.ChannelId,p.Video.Id)).ToArray();
        OnDemandCatalogItem Remote((string Channel,Y2Kable.Core.ArchiveVideo Video) entry)
        {
            var v=entry.Video;var show=string.IsNullOrWhiteSpace(v.Show)?v.Item:v.Show;
            return new(v.Title,v.Kind=="Movie"?"MOVIE":v.Season.HasValue&&v.Episode.HasValue?$"S{v.Season:00}E{v.Episode:00}":v.Kind=="Special"?"SPECIAL":"EPISODE",
                FormatDuration(v.DurationMs),v.Description,"archive://"+entry.Channel+"/"+v.Id,false,show)
                {ChannelIds=memberships[(v.ImportOrigin?.ChannelId,v.Id)].ToArray(),OutOfRotation=v.OutOfRotation,ImportOrigin=v.ImportOrigin,SourceLabel="Internet Archive",ArchiveChannelId=entry.Channel,ArchiveMediaId=v.Id};
        }
        foreach(var group in archive.Where(p=>p.Video.Kind!="Movie").GroupBy(p=>(Show:string.IsNullOrWhiteSpace(p.Video.Show)?p.Video.Item:p.Video.Show, Origin:p.Video.ImportOrigin?.ChannelId)))
        {
            var episodes=group.OrderBy(p=>p.Video.OutOfRotation).ThenBy(p=>p.Video.Season).ThenBy(p=>p.Video.Episode).ThenBy(p=>p.Video.File,StringComparer.OrdinalIgnoreCase).Select(Remote).ToArray();
            var first=episodes[0];
            results.Add(new(group.Key.Show,"TV SERIES",$"{episodes.Length} EPISODE{(episodes.Length==1?"":"S")}",
                $"Browse {episodes.Length} available episode{(episodes.Length==1?"":"s")} of {group.Key.Show}.",first.Path,false,group.Key.Show,episodes)
                {ImportOrigin=first.ImportOrigin,SourceLabel=first.SourceLabel,ArchiveChannelId=first.ArchiveChannelId,ArchiveMediaId=first.ArchiveMediaId});
        }
        results.AddRange(archive.Where(p=>p.Video.Kind=="Movie").Select(Remote));
        return results.OrderBy(i=>i.Title,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string LegacyEpisodeOrder(string path)
    {
        var match = SeasonEpisodeCodeRegex().Match(path);
        if (!match.Success) return path;
        var season = match.Groups["season"].Value.PadLeft(4, '0');
        var episode = match.Groups["episode"].Value.PadLeft(6, '0');
        return $"{season}-{episode}-{path}";
    }

    private static string NormalizeSeriesTitle(string value)
    {
        var lower = value.ToLowerInvariant();
        if (lower.Contains("spongebob")) return "SpongeBob SquarePants";
        if (lower.Contains("the simpsons") || lower.StartsWith("simpsons")) return "The Simpsons";
        if (lower.Contains("family guy")) return "Family Guy";
        if (lower.Contains("futurama")) return "Futurama";
        if (lower.Contains("inuyasha")) return "InuYasha";
        if (lower.Contains("ghost in the shell")) return "Ghost in the Shell: Stand Alone Complex";
        if (lower.Contains("fullmetal alchemist")) return "Fullmetal Alchemist (2003)";
        if (lower.Contains("ed, edd") || lower.Contains("ed edd")) return "Ed, Edd n Eddy";
        if (lower.Contains("beavis")) return "Beavis and Butt-Head";
        if (lower.Contains("viva la bam")) return "Viva La Bam";
        if (lower.Contains("jackass")) return "Jackass";
        if (lower.Contains("crocodile hunter")) return "The Crocodile Hunter";
        if (lower.Contains("how it") && lower.Contains("made")) return "How It's Made";
        if (lower.Contains("most extreme")) return "The Most Extreme";
        if (lower.Contains("future weapons")) return "Future Weapons";

        var cleaned = ReleaseNoiseRegex().Replace(value, " ");
        cleaned = YearRangeRegex().Replace(cleaned, " ");
        cleaned = WhitespaceRegex().Replace(cleaned, " ").Trim(' ', '-', '_');
        return cleaned;
    }

    private static string CleanMovieTitle(string value)
    {
        var title = ExtensionNoiseRegex().Replace(value, string.Empty);
        title = ReleaseNoiseRegex().Replace(title, " ");
        title = SeasonEpisodeRegex().Replace(title, " ");
        title = WhitespaceRegex().Replace(title.Replace('_', ' '), " ").Trim(' ', '-', '.');
        return title;
    }

    private static string FormatDuration(double milliseconds)
    {
        if (milliseconds <= 0) return string.Empty;
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours} HR {duration.Minutes} MIN"
            : $"{Math.Max(1, (int)Math.Round(duration.TotalMinutes))} MIN";
    }

    private static string EpisodeCode(string value)
    {
        var match = SeasonEpisodeCodeRegex().Match(value);
        return match.Success ? match.Value.ToUpperInvariant() : "EPISODE";
    }

    private static string ReadString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var property) &&
        property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static double ReadDouble(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var property) &&
        property.TryGetDouble(out var value)
            ? value
            : 0;

    private sealed class SeriesAccumulator(string title, string path)
    {
        public string Title { get; } = title;
        public string Path { get; } = path;
        public int EpisodeCount { get; set; }
        public string Description { get; set; } = string.Empty;
        public List<(string SortKey, OnDemandCatalogItem Item)> Episodes { get; } = [];
    }

    [GeneratedRegex(@"\.(mkv|mp4|avi|mov|wmv)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExtensionNoiseRegex();

    [GeneratedRegex(@"\b(1080p|720p|480p|2160p|web[- .]?dl|webrip|bluray|blu[- ]?ray|hdtv|x26[45]|h\.?26[45]|hevc|aac|ddp?\d?(?:\.\d)?|complete|animated|tv series|remux)\b.*$", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseNoiseRegex();

    [GeneratedRegex(@"\(?\b(?:19|20)\d{2}(?:\s*[-–]\s*(?:19|20)\d{2})?\b\)?", RegexOptions.IgnoreCase)]
    private static partial Regex YearRangeRegex();

    [GeneratedRegex(@"\bS\d{1,2}\s*E\d{1,3}(?:\s*[-–]\s*E?\d{1,3})?\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisodeRegex();

    [GeneratedRegex(@"\bS(?<season>\d{1,2})E(?<episode>\d{1,3})(?:[-–]E?\d{1,3})?\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisodeCodeRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
