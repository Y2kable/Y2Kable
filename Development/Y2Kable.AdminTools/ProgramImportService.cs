using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService : IDisposable
{
    internal const string GlobalCatalogRoot = "<configured-program-catalog>";
    public const string MediaRoot = "<configured-media-root>";

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".wmv", ".ts", ".m2ts", ".mpg", ".mpeg", ".webm"
    };

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _catalogRoot;
    private readonly string _mediaRoot;
    internal static readonly SemaphoreSlim MutationGate = new(1, 1);
    public ProgramImportService() : this(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }) { }
    internal ProgramImportService(HttpClient http, string? catalogRoot = null, string? mediaRoot = null)
    {
        var config = Y2KableRuntimeConfig.Load();
        _http = http;
        _baseUrl = http.BaseAddress?.ToString().TrimEnd('/') ?? config.TunarrBaseUrl.TrimEnd('/');
        _http.BaseAddress ??= new Uri(_baseUrl);
        _catalogRoot = catalogRoot ?? config.ProgramCatalogRoot;
        _mediaRoot = mediaRoot ?? config.MediaRoot;
    }

    public ProgramAnalysis AnalyzeSelection(string selectionPath, string mediaKind)
    {
        selectionPath = NetworkMediaPath.Normalize(selectionPath);
        var isFile = File.Exists(selectionPath);
        var isFolder = Directory.Exists(selectionPath);
        if (!isFile && !isFolder) throw new FileNotFoundException($"The selected folder or file does not exist: {selectionPath}");
        if (isFile && !VideoExtensions.Contains(Path.GetExtension(selectionPath)))
            throw new InvalidDataException("The selected file is not a supported video format.");

        var selection = Path.GetFullPath(selectionPath);
        var contentRoot = isFile ? FindContentRoot(selection, _mediaRoot) : selection;
        if (mediaKind == "shows") contentRoot = PokemonProgramRoot(contentRoot);
        var showNfo = ReadShowNfo(Path.Combine(contentRoot, "tvshow.nfo"));
        var showMetadata = LoadNfo(Path.Combine(contentRoot, "tvshow.nfo"));
        var savedManifest = ReadManifest(Path.Combine(contentRoot, ".y2kable-program.json"));
        var showTags = savedManifest?.Tags ?? NfoTags(LoadNfo(Path.Combine(contentRoot, "tvshow.nfo")));
        var videos = isFile
            ? [selection]
            : Directory.EnumerateFiles(selection, "*", SearchOption.AllDirectories)
                .Where(path => VideoExtensions.Contains(Path.GetExtension(path)))
                .Where(path => !Path.GetRelativePath(contentRoot, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(part => part.Equals("_conversion-work", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        var rawSuggestedTitle = savedManifest?.Title ?? showNfo.Title ?? (isFile
            ? SuggestTitleFromFile(selection, contentRoot, mediaKind)
            : CleanFolderTitle(new DirectoryInfo(contentRoot).Name));
        var suggestedTitle = showMetadata?.Element("y2kable_title_manual")?.Value == "true" ? rawSuggestedTitle : CleanTitleAnnotations(rawSuggestedTitle);
        bool checkShowFolders = false;
        if (mediaKind == "shows" && savedManifest is null)
        {
            var names = videos.Select(p => EpisodeFileDetails.Read(Path.GetFileName(p), suggestedTitle).Show)
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            checkShowFolders = names.Length > 1 && showNfo.Title is null && !isFile;
            if (showNfo.Title is null)
            {
                if (names.Length == 1) suggestedTitle = names[0]!;
                else if (EpisodeFileDetails.FolderSeason(new DirectoryInfo(contentRoot).Name).HasValue && Directory.GetParent(contentRoot) is {} parent)
                    suggestedTitle = CleanFolderTitle(parent.Name);
            }
        }
        // Keep release-year metadata even when its parenthesized label is removed from the display title.
        var suggestedYear = showNfo.Year ?? savedManifest?.Year ?? ExtractYear(rawSuggestedTitle)
            ?? (isFile ? ExtractYear(Path.GetFileNameWithoutExtension(selection)) : null)
            ?? ExtractYear(new DirectoryInfo(contentRoot).Name);

        var candidates = new List<ProgramCandidate>(videos.Count);
        var showFolders = new Dictionary<string, HashSet<(int, int)>>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < videos.Count; index++)
        {
            var path = videos[index];
            var file = new FileInfo(path);
            var nfoPath = Path.ChangeExtension(path, ".nfo");
            var episodeNfo = ReadEpisodeNfo(nfoPath);
            int? season = episodeNfo.Season;
            int? episode = episodeNfo.Episode;
            var title = episodeNfo.Title;
            var details=EpisodeFileDetails.Read(file.Name,suggestedTitle);

            var numbers = FilenameNumbers(path, details);
            if (mediaKind == "shows")
            {
                season ??= numbers.Season;
                episode ??= numbers.Episode;
            }
            var recognized = season.HasValue && episode.HasValue;
            var titleSource=!string.IsNullOrWhiteSpace(title)?"saved":details.Title is not null?"filename":"show";
            title = !string.IsNullOrWhiteSpace(title) ? title : mediaKind=="shows" ? details.Title ?? suggestedTitle : CleanTitleAnnotations(Y2Kable.Core.ProgramTitlePresentation.FromVideoFilename(file.Name));
            var candidate = new ProgramCandidate(
                path,
                Path.GetRelativePath(contentRoot, path),
                file.Name,
                file.Length,
                season,
                episode,
                title,
                File.Exists(nfoPath) || File.Exists(OwnedNfoPath(nfoPath)),
                recognized) { TitleSource=titleSource, Kind = mediaKind == "movies" ? ProgramItemKind.Movie : mediaKind == "other_videos" ? ProgramItemKind.Special : ProgramItemKind.Episode };
            var saved = savedManifest?.Items.FirstOrDefault(i => i.RelativePath.Equals(candidate.RelativePath, StringComparison.OrdinalIgnoreCase));
            candidate = ReadExtraMetadata(candidate, LoadNfo(nfoPath), saved, showTags, new DirectoryInfo(contentRoot).Name, suggestedTitle);
            candidate = InspectMetadata(candidate, saved is not null, numbers);
            if (checkShowFolders && candidate.Kind == ProgramItemKind.Episode && details.Season > 0 &&
                details.Episode > 0 && !string.IsNullOrWhiteSpace(details.Show))
            {
                // Corroborate the filename prefix with a real child show folder. Two
                // season folders or unrelated naming styles alone are weak evidence.
                var separator = candidate.RelativePath.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
                if (separator > 0)
                {
                    var folder = CleanFolderTitle(candidate.RelativePath[..separator]);
                    var key = NormalizeTitle(folder);
                    if (key.Length > 1 && key == NormalizeTitle(details.Show) &&
                        EpisodeFileDetails.FolderSeason(folder) is null &&
                        !Regex.IsMatch(folder, @"(?i)^(?:seasons?|specials?|extras?|bonus|featurettes?|movies?|disc|disk|volume|vol|series|s)(?:[\W_]*\d|\b|_)"))
                    {
                        if (!showFolders.TryGetValue(key, out var pairs)) showFolders[key] = pairs = [];
                        if (pairs.Count < 2) pairs.Add((details.Season.Value, details.Episode.Value));
                    }
                }
            }
            candidates.Add(candidate);
        }

        if (mediaKind == "shows" && savedManifest is null && showNfo.Title is null)
        {
            var filenameTitles = videos.Select(p => LooseEpisodeNumber(Path.GetFileName(p)).Show)
                .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (filenameTitles.Length == 1) suggestedTitle = filenameTitles[0]!;
        }
        if (mediaKind == "shows" && IsPokemonTitle(suggestedTitle))
            NormalizePokemonSpecials(candidates, savedManifest);
        return new ProgramAnalysis(selection, contentRoot, isFile, suggestedTitle, suggestedYear, candidates)
            { ShowTags = showTags, MultipleShowNames = showFolders.Values.Count(pairs => pairs.Count >= 2) >= 2 };
    }

    // Use the same independent reading for file review and the comparison with an NFO.
    internal static (int? Season, int? Episode) FilenameNumbers(string path, EpisodeFileDetails details)
    {
        var name = Path.GetFileName(path);
        var explicitNumber = EpisodePattern().Match(name);
        if (explicitNumber.Success)
            return (int.Parse(explicitNumber.Groups["season"].Value), int.Parse(explicitNumber.Groups["episode"].Value));

        var folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
        return (details.Season ?? EpisodeFileDetails.FolderSeason(folder), details.Episode ?? LooseEpisodeNumber(name).Number);
    }

    internal static (int? Number, string? Show) LooseEpisodeNumber(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        // A release-style episode suffix, not years, resolutions, codec names or movie sequels.
        const string numberToken = @"(?:(?:episode|ep|e)[ ._-]*(?<ep>\d{1,4})|(?<ep>\d{1,3}))";
        var match = Regex.Match(stem, @"(?i)^(?<show>.+?)[ _]+-[ _]*" + numberToken + @"(?=[ ._-]*(?:\(|\[|$))");
        if (match.Success && int.TryParse(match.Groups["ep"].Value, out var number) && number > 0)
        {
            var show = Regex.Replace(match.Groups["show"].Value, @"^(?:\[[^\]]+\][ _]*)+", "");
            return (number, CleanTitleAnnotations(show.Replace('_', ' ').Trim()));
        }
        match = Regex.Match(stem, @"(?i)^" + numberToken + @"(?:[ ._-]+[^\d].*)?$");
        return match.Success && int.TryParse(match.Groups["ep"].Value, out number) && number > 0 ? (number, null) : (null, null);
    }

    public async Task<IReadOnlyList<ChannelChoice>> GetChannelsAsync(CancellationToken cancellationToken = default)
    {
        var channels = await _http.GetFromJsonAsync<List<ChannelApi>>($"{_baseUrl}/api/channels", cancellationToken) ?? [];
        var choices = new List<ChannelChoice> { new(null, null, "Library only") };
        var branding = new Y2Kable.Core.ChannelBrandingStore();
        choices.AddRange(channels.Where(channel=>!Guid.TryParse(channel.Id, out _) || branding.Load(channel.Id)?.Music is null).OrderBy(channel => channel.Number)
            .Select(channel => new ChannelChoice(channel.Id, channel.Number, channel.Name ?? "Unnamed channel")));
        return choices;
    }

    public async Task<ProgramImportResult> ImportAsync(
        ProgramImportRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try { using var maintenanceLock = Y2Kable.Library.LibraryMaintenance.Lock(Path.Combine(Path.GetDirectoryName(_catalogRoot)!, "Maintenance")); return await ImportCoreAsync(request, progress, cancellationToken); }
        finally { MutationGate.Release(); }
    }
    private async Task<ProgramImportResult> ImportCoreAsync(ProgramImportRequest request,
        IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (request.EditContext is null && InspectExistingSetup(request.SourceFolder) is { Registered: true } existing)
            throw new InvalidOperationException(existing.Message);
        ValidateChannels(request.EffectiveChannels);
        ValidateProgramSnapshot(request);
        var fresh = AnalyzeSelection(request.SourceFolder, request.MediaKind);
        if (request.BasicImport) request = PrepareBasicImport(request, fresh);
        var placementError = ValidatePlacements(request.ReviewedFiles ?? fresh.Files, PlacementLibrary());
        if (placementError is not null) throw new InvalidDataException(placementError);
        var initial = ApplyReviewedCandidates(fresh, request.ReviewedFiles);
        if (initial.Files.Any(f => f.IsIncluded && f.Kind == ProgramItemKind.Episode && f.MultipleMetadataEpisodes))
            throw new InvalidDataException("An NFO describes multiple episodes in one video. Review it as one combined Special or exclude it before importing.");
        using (var capability = await _http.GetAsync($"{_baseUrl}/api/y2kable/metadata-capabilities", cancellationToken))
        {
            if (!capability.IsSuccessStatusCode)
                throw new IOException("This Admin Tools update needs its matching bundled Tunarr update. Restart the updated server and retry. No metadata or schedule was changed.");
            var support = await capability.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(cancellationToken);
            if (support?["ownedNfoVersion"]?.GetValue<int>() != 1)
                throw new IOException("Tunarr does not support this Y2Kable metadata version. Update the bundled server before importing.");
        }
        if(request.ReviewedFiles is null)initial=await ReadEmbeddedTitlesAsync(initial,cancellationToken);
        initial=initial with{Files=initial.Files.Select(f=>f.TitleSource=="show" && !f.TitleEdited ? f with{Title=request.ShowTitle}:f).ToArray()};
        if (initial.Files.Count == 0 && request.EditContext is null && !(request.ReviewedFiles?.Any(f=>!f.IsIncluded && f.IsRecognized)??false))
            return new(false, "No supported video files were found.", request.SourceFolder, 0, 0, false);

        progress?.Report("Preparing the selected files in their current location…");
        ValidateEditRevision(request.EditContext);
        var prepared = initial.Files.Count == 0 && request.EditContext is { } emptyEdit
            ? new PreparedImport(emptyEdit.LibraryFolder, initial)
            : await PrepareInPlaceAsync(initial, cancellationToken, request.EditContext?.LibraryFolder);
        var libraryFolder = prepared.LibraryFolder;
        // Keep the reviewed snapshot during registration; a fresh scan would discard manual edits/exclusions.
        var analysis = prepared.Analysis;
        if (request.FetchMetadata && string.Equals(request.MediaKind, "shows", StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report("Matching available episode titles and descriptions…");
            analysis = await EnrichFromTvMazeAsync(analysis, request.ShowTitle, request.Year, cancellationToken);
        }

        // Natural-break decoding belongs to the host worker, after registration.
        progress?.Report("Writing portable program identity and missing sidecars…");
        var manifest = await WriteProgramManifestAsync(libraryFolder, analysis, request, cancellationToken, _catalogRoot, persist: false, mediaRoot: _mediaRoot);
        var savedItems = manifest.Items.ToDictionary(i => i.RelativePath, StringComparer.OrdinalIgnoreCase);
        analysis = analysis with { Files = analysis.Files.Select(f => f with { ItemId = savedItems[f.RelativePath].Id, Placement = savedItems[f.RelativePath].Placement }).ToArray() };
        var metadataChanged = WriteMissingNfos(libraryFolder, analysis, request, manifest) || File.Exists(Path.Combine(libraryFolder,".y2kable-metadata-refresh"));
        await ValidateOwnedNfosWithTunarr(libraryFolder, analysis, cancellationToken);
        var previousSetup=ReadManifest(Path.Combine(libraryFolder,".y2kable-program.json"));
        var assignmentsOnly=request.EditContext is not null && request.Channels is not null && previousSetup is not null &&
            IsOnlyCropChange(previousSetup,manifest with{Channels=previousSetup.Channels,ChannelId=previousSetup.ChannelId,
                ChannelName=previousSetup.ChannelName,ChannelNumber=previousSetup.ChannelNumber,SuspendedChannels=previousSetup.SuspendedChannels});
        // A channel-specific frequency/time-block/membership edit must not reshuffle its sisters.
        var changedAssignments=request.EffectiveChannels.Where(c=>!assignmentsOnly ||
            previousSetup!.EffectiveChannels.FirstOrDefault(old=>old.ChannelId==c.ChannelId) is not {} old ||
            old.Frequency!=c.Frequency || old.EffectiveTimeBlockFrequencies!=c.EffectiveTimeBlockFrequencies ||
            !old.PreShowBumpers.SequenceEqual(c.PreShowBumpers)).ToArray();

        // Display-only crop hints do not require indexing or rebuilding channel rotations.
        if (request.EditContext is not null && IsOnlyCropChange(ReadManifest(Path.Combine(libraryFolder, ".y2kable-program.json")), manifest))
        {
            await CommitManifestAsync(libraryFolder, manifest, cancellationToken, _catalogRoot);
            return new(true, $"Saved playback crop settings for {request.ShowTitle}.", libraryFolder, manifest.Items.Count, 0, false);
        }

        progress?.Report("Asking Tunarr to index episodes and standalone items…");
        var scheduledAnalysis = request.Channels is not null && request.AddToChannel
            ? SchedulingAnalysis(libraryFolder, manifest) : analysis;
        var registered = scheduledAnalysis.Files.Count == 0 ? [] : await IndexImportedFiles(scheduledAnalysis, progress, cancellationToken, metadataChanged);
        var importedPaths = analysis.Files.Select(f => f.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tunarrCount = registered.Count(p => importedPaths.Contains(p.Program!.ExternalId!));
        var addedToChannel = false;
        if (registered.Count != scheduledAnalysis.Files.Count)
        {
            var acceptedPaths = registered.Select(p => p.Program!.ExternalId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = scheduledAnalysis.Files.Where(f => !acceptedPaths.Contains(f.FullPath)).ToArray();
            var details = string.Join("\n", missing.Take(15).Select(f => Path.GetRelativePath(libraryFolder, f.FullPath)));
            if (missing.Length > 15) details += $"\n...and {missing.Length - 15} more files.";
            return new(false, $"Tunarr returned {registered.Count} of {scheduledAnalysis.Files.Count} required playable files after the scan. Nothing was added to the channel or program catalog. Your preview and prepared metadata are kept.\n\nFiles Tunarr did not accept:\n{details}\n\nThe table marks these files for review. Fix them and retry, or uncheck them to add the remaining files. Already indexed files are reused.", libraryFolder, analysis.RecognizedCount, tunarrCount, false)
                { UnacceptedRelativePaths = missing.Select(f => Path.GetRelativePath(libraryFolder, f.FullPath)).ToArray() };
        }
        if(registered.Count == scheduledAnalysis.Files.Count) File.Delete(Path.Combine(libraryFolder,".y2kable-metadata-refresh"));
        var applied = new List<SavedChannelLineup>();
        try
        {
            if (request.EditContext is { Enabled: true } edit)
            {
                var keep = analysis.Files.Select(f => f.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var moveChannel = request.Channels is null && request.AddToChannel && edit.ChannelId is not null && edit.ChannelId != request.Channel.Id;
                var removed = edit.OriginalPaths.Where(path => moveChannel || !keep.Contains(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var changes = await PlanRemoval(removed, cancellationToken);
                await ApplyLineupChanges(changes, false, cancellationToken);
                applied.AddRange(changes);
            }
            if (request.Channels is not null && manifest.Enabled)
            {
                var previous = ReadManifest(Path.Combine(libraryFolder, ".y2kable-program.json"));
                var oldChannels = previous?.EffectiveChannels ?? request.EditContext?.EffectiveChannels ?? [];
                var removedChannels = oldChannels.Where(c => request.EffectiveChannels.All(n => n.ChannelId != c.ChannelId)).Select(c => c.ChannelId).ToHashSet();
                var allPaths = manifest.Items.Select(i => ProgramLibraryIndex.SafeCombine(libraryFolder, i.RelativePath)).OfType<string>()
                    .Concat(request.EditContext?.OriginalPaths ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var changes = await PlanRemoval(allPaths, cancellationToken, removedChannels);
                await ApplyLineupChanges(changes, false, cancellationToken); applied.AddRange(changes);
            }
            if (request.AddToChannel && scheduledAnalysis.Files.Count > 0 && manifest.Enabled)
                foreach (var channel in changedAssignments)
                {
                    progress?.Report($"Applying Frequency/priority to channel {channel.Number}…");
                    applied.Add(await ApplyChannelImport(scheduledAnalysis, request with { Channel = channel.Choice }, registered, cancellationToken));
                    addedToChannel = true;
                }
            ValidateEditRevision(request.EditContext);
            ValidateProgramSnapshot(request);
            await CommitManifestAsync(libraryFolder, manifest, cancellationToken, _catalogRoot);
            using var retainedLibrary = new Y2Kable.Library.LibraryMaintenance(media:_mediaRoot,catalog:_catalogRoot);
            retainedLibrary.AllowExplicitImport(analysis.Files.Select(f => f.FullPath));
        }
        catch
        {
            foreach (var change in applied.AsEnumerable().Reverse())
                try { await WriteLineupChange(change, true, CancellationToken.None); } catch { /* A newer channel edit must not be overwritten; backups remain. */ }
            throw;
        }

        // Queue only committed imports; never hold playback registration for decoding.
        bool scanQueueFailed = false;
        try {
            var queue = new LocalBreakQueue(_catalogRoot);
            foreach(var file in analysis.Files.Where(f=>manifest.Enabled && f.IsIncluded && f.Kind==ProgramItemKind.Episode))
                queue.Enqueue(file.FullPath,request.ShowTitle,file.FileName);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
            scanQueueFailed = true;
            progress?.Report("Import saved. Background scan could not be queued; use Scan in background under Commercials > Natural Breaks.");
        }
        var message = request.EditContext is not null ? $"Saved changes to {request.ShowTitle}."
            : tunarrCount > 0
            ? $"Added {tunarrCount} playable file(s) to the Y2Kable library."
            : "The program was registered and the scan is still finishing in the background.";
        if (addedToChannel) message += $" Updated {changedAssignments.Length} channel assignment(s), including playback order and placement.";
        if(scanQueueFailed) message += " Background scan could not be queued. Select this program under Commercials > Natural Breaks and choose Scan in background.";
        return new(true, message, libraryFolder, analysis.RecognizedCount, tunarrCount, addedToChannel);
    }

    internal static bool IsOnlyCropChange(ProgramManifest? previous, ProgramManifest next)
    {
        if (previous is null) return false;
        System.Text.Json.Nodes.JsonNode Strip(ProgramManifest m)
        {
            var node = JsonSerializer.SerializeToNode(m)!;
            node.AsObject().Remove("UpdatedAt");
            void StripTags(System.Text.Json.Nodes.JsonNode target)
            {
                // Existing NFOs represent an absent description as an empty plot element.
                if (target.AsObject().ContainsKey("Summary") && target["Summary"] is null) target["Summary"] = "";
                foreach (var key in new[] { "Tags", "RemovedTags", "EffectiveTags" })
                    if (target[key] is System.Text.Json.Nodes.JsonArray tags)
                        target[key] = new System.Text.Json.Nodes.JsonArray(tags.Where(t => t is not null && !PlaybackCrop.IsTag(t.GetValue<string>())).Select(t => t!.DeepClone()).ToArray());
            }
            StripTags(node);
            foreach (var item in node["Items"]!.AsArray()) StripTags(item!);
            return node;
        }
        return System.Text.Json.Nodes.JsonNode.DeepEquals(Strip(previous), Strip(next));
    }

    internal static Task<PreparedImport> PrepareInPlaceAsync(
        ProgramAnalysis initial, CancellationToken cancellationToken, string? destinationFolder = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var folder = Path.GetFullPath(initial.ContentRoot);
        if (destinationFolder is not null && !folder.Equals(Path.GetFullPath(destinationFolder), StringComparison.OrdinalIgnoreCase))
            throw new IOException("This editor belongs to a different program folder. Open the program from its saved location.");
        foreach (var file in initial.Files)
            if (ProgramLibraryIndex.SafeCombine(folder, file.RelativePath) is not { } path ||
                !path.Equals(Path.GetFullPath(file.FullPath), StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                throw new IOException("A selected file moved or is no longer available. Inspect the folder again before adding it.");
        return Task.FromResult(new PreparedImport(folder, initial));
    }

    internal static ProgramImportRequest PrepareBasicImport(ProgramImportRequest request, ProgramAnalysis fresh)
    {
        if (request.EditContext is not null)
            throw new InvalidOperationException("Add Anyway is for new imports. Use Save Changes to edit an existing program.");
        var reviewed = (request.ReviewedFiles ?? fresh.Files).Select(file =>
        {
            if (!file.IsIncluded) return file;
            var title = string.IsNullOrWhiteSpace(file.Title) ? Path.GetFileNameWithoutExtension(file.FullPath) : file.Title.Trim();
            return file with
            {
                Kind = file.Kind == ProgramItemKind.Movie ? ProgramItemKind.Movie : ProgramItemKind.Special,
                KindEdited = true, Season = null, Episode = null, NumberingEdited = true,
                Title = title, TitleEdited = true,
                TitleSource = string.IsNullOrWhiteSpace(file.Title) ? "filename" : file.TitleSource,
                Placement = null, PlacementEdited = true, IsRecognized = true,
                ExternalMetadataId = file.Kind == ProgramItemKind.Movie ? file.ExternalMetadataId : null
            };
        }).ToArray();
        return request with
        {
            ReviewedFiles = reviewed, FetchMetadata = false,
            ShowTitle = string.IsNullOrWhiteSpace(request.ShowTitle) ? fresh.SuggestedTitle : request.ShowTitle.Trim(),
            Year = request.Year is >= 1880 and <= 2200 ? request.Year : null
        };
    }

    internal static ProgramAnalysis ApplyReviewedCandidates(ProgramAnalysis fresh, IReadOnlyList<ProgramCandidate>? reviewed)
    {
        if (reviewed is null)
        {
            if (fresh.Files.Any(file => file.IsIncluded && file.NeedsNumberReview))
                throw new InvalidDataException("Review conflicting episode numbers before importing.");
            return fresh with { Files = fresh.Files.Where(file => file.IsIncluded && file.IsRecognized).ToArray() };
        }
        var found = fresh.Files.ToDictionary(file => Path.GetFullPath(file.FullPath), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var included = new List<ProgramCandidate>();
        foreach (var edit in reviewed.Where(file => file.IsIncluded))
        {
            var path = Path.GetFullPath(edit.FullPath);
            if (!seen.Add(path)) throw new InvalidDataException("A file appears more than once in the reviewed selection.");
            if (!found.TryGetValue(path, out var file))
                throw new InvalidDataException($"An included file is no longer in this selection. Rescan before importing: {edit.FileName}");
            if (file.SizeBytes != edit.SizeBytes)
                throw new InvalidDataException($"An included file changed since the preview. Select it again before importing: {edit.FileName}");
            if (!Enum.IsDefined(edit.Kind) || (edit.Kind == ProgramItemKind.Episode && (edit.Season is < 0 or > 999 || edit.Episode is < 1 or > 9999)) || string.IsNullOrWhiteSpace(edit.Title) || TagRules.Validate(edit.EffectiveTags) is not null)
                throw new InvalidDataException($"Check the title and any entered season/episode numbers: {edit.FileName}");
            ValidateNumberReview(file, edit);
            included.Add(file with
            {
                NumberSelection = edit.NumberSelection,
                ItemId = string.IsNullOrWhiteSpace(edit.ItemId) ? file.ItemId : edit.ItemId,
                Kind = edit.Kind, KindEdited = edit.KindEdited,
                Season = edit.Kind == ProgramItemKind.Episode ? edit.Season : null, Episode = edit.Kind == ProgramItemKind.Episode ? edit.Episode : null,
                Title = edit.Title.Trim(), TitleSource=edit.TitleSource, IsRecognized = true, IsIncluded = true, TitleEdited = edit.TitleEdited, TitleNeedsSave = edit.TitleNeedsSave, NumberingEdited = edit.NumberingEdited,
                MetadataSource=edit.MetadataSource, ExternalMetadataId=edit.ExternalMetadataId,
                Summary = edit.Summary, SummaryEdited = edit.SummaryEdited, SummaryManual = edit.SummaryManual, ExtraMetadata = edit.ExtraMetadata,
                Tags = edit.Tags, RemovedTags = edit.RemovedTags, InheritedTags = edit.InheritedTags, TagsEdited = edit.TagsEdited,
                Placement = edit.Placement, PlacementEdited = edit.PlacementEdited
            });
        }
        // Files found after the preview are not silently included.
        return fresh with { Files = included };
    }

    internal static bool IsSelectedSupportFile(string path, IReadOnlyList<ProgramCandidate> included)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".nfo" or ".srt" or ".ass" or ".ssa" or ".sub" or ".idx" or ".vtt" or ".jpg" or ".jpeg" or ".png")) return false;
        return included.Any(file =>
            string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(file.FullPath), StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(path).StartsWith(Path.GetFileNameWithoutExtension(file.FullPath) + ".", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsSharedSupportFile(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        if (name is "tvshow.nfo" or "tvshow.y2kable.nfo") return true;
        return Path.GetFileNameWithoutExtension(name) is "poster" or "fanart" or "folder" or "banner" or "season-poster" &&
               Path.GetExtension(name) is ".jpg" or ".jpeg" or ".png";
    }

    private static void CopyWithoutOverwrite(string input, string output)
    {
        if (File.Exists(output))
        {
            var inputInfo = new FileInfo(input);
            var outputInfo = new FileInfo(output);
            if (inputInfo.Length != outputInfo.Length)
                throw new IOException($"A different file already exists in the library: {output}");
            return;
        }
        File.Copy(input, output, overwrite: false);
    }

    internal static async Task<ProgramManifest> WriteProgramManifestAsync(
        string libraryFolder,
        ProgramAnalysis analysis,
        ProgramImportRequest request,
        CancellationToken cancellationToken,
        string? catalogRoot = null,
        bool persist = true,
        string? mediaRoot = null)
    {
        var manifestPath = Path.Combine(libraryFolder, ".y2kable-program.json");
        ProgramManifest? previous = null;
        if (File.Exists(manifestPath))
        {
            try
            {
                await using var input = File.OpenRead(manifestPath);
                previous = await JsonSerializer.DeserializeAsync<ProgramManifest>(input, cancellationToken: cancellationToken);
            }
            catch (JsonException ex) { throw new InvalidDataException("The existing program manifest is unreadable. It was not overwritten; repair it before importing.", ex); }
        }

        var existingPaths = (previous?.Items ?? []).GroupBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);

        var reviewedInactive=(request.ReviewedFiles??[]).Where(f=>!f.IsIncluded && f.IsRecognized &&
            ProgramLibraryIndex.SafeCombine(libraryFolder,f.RelativePath) is {} location &&
            location.Equals(Path.GetFullPath(f.FullPath),StringComparison.OrdinalIgnoreCase));
        var importedItems = analysis.Files.Where(file => file.IsRecognized).Concat(reviewedInactive).DistinctBy(f=>f.RelativePath,StringComparer.OrdinalIgnoreCase).Select(file =>
        {
            var id = existingPaths.TryGetValue(file.RelativePath, out var pathId) ? pathId
                : !string.IsNullOrWhiteSpace(file.ItemId) ? file.ItemId : Guid.NewGuid().ToString();
            return new ManifestItem(
                id,
                file.RelativePath,
                file.Season,
                file.Episode,
                file.Title,
                file.Summary,
                file.MetadataSource,
                file.ExternalMetadataId)
            {
                Kind = file.Kind, Tags = TagRules.ForStorage(file.Tags, file.Kind == ProgramItemKind.Movie),
                RemovedTags = file.RemovedTags, EffectiveTags = TagRules.ForStorage(file.EffectiveTags, file.Kind == ProgramItemKind.Movie), Enabled = file.IsIncluded,
                SummaryManual = file.SummaryManual, TitleManual = file.TitleEdited, TitleSource=file.TitleSource, Placement = file.Placement
            };
        }).ToList();
        var idMap = analysis.Files.Where(f => f.IsRecognized && !string.IsNullOrWhiteSpace(f.ItemId))
            .ToDictionary(f => f.ItemId, f => importedItems.Single(i => i.RelativePath.Equals(f.RelativePath, StringComparison.OrdinalIgnoreCase)).Id);
        importedItems = importedItems.Select(i => i.Placement is { } p && idMap.TryGetValue(p.AnchorId, out var mapped)
            ? i with { Placement = p with { AnchorId = mapped } } : i).ToList();
        var importedPaths = importedItems.Select(item => item.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deleted=(previous?.DeletedRelativePaths??[]).Concat(request.DeletedRelativePaths).Where(p=>!importedPaths.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retained = (previous?.Items ?? []).Where(i=>!deleted.Contains(i.RelativePath)).Select(item => request.EditContext is null ? item : item with { Enabled = false });
        var items = retained
            .Where(item => !importedPaths.Contains(item.RelativePath))
            .Concat(importedItems)
            .Select(item => item with { EffectiveTags = TagRules.ForStorage(TagRules.Effective(TagRules.ForStorage(request.ShowTags ?? analysis.ShowTags), item.Tags ?? [], item.RemovedTags ?? []), item.Kind == ProgramItemKind.Movie) })
            .OrderBy(item => item.Season)
            .ThenBy(item => item.Episode)
            .ToList();

        var firstChannel = request.EffectiveChannels.FirstOrDefault();
        var manifest = new ProgramManifest(
            4,
            request.EditContext?.ProgramId ?? previous?.ProgramId ?? ReadMetadataNfo(Path.Combine(libraryFolder, "tvshow.nfo"))?
                .Elements("uniqueid").FirstOrDefault(e => (string?)e.Attribute("type") == "y2kable")?.Value ?? Guid.NewGuid().ToString(),
            request.ShowTitle,
            request.Year,
            request.MediaKind,
            firstChannel?.Number,
            firstChannel?.Name ?? "Library only",
            request.Schedule.Id,
            request.IncludeOnDemand,
            DateTimeOffset.UtcNow,
            items) {
                Enabled = request.EditContext?.Enabled ?? previous?.Enabled ?? true,
                ChannelId = firstChannel?.ChannelId,
                Channels = request.EffectiveChannels.ToArray(),
                DeletedRelativePaths=deleted.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                SelectionRelativePath = items.Count > 1 ? null : (analysis.IsSingleFile ? analysis.Files.FirstOrDefault()?.RelativePath : null),
                SuspendedChannels = (previous?.SuspendedChannels ?? []).Where(c => request.Channels is null ||
                    previous?.EffectiveChannels.Any(old => old.ChannelId == c.ChannelId) != true ||
                    request.EffectiveChannels.Any(next => next.ChannelId == c.ChannelId)).ToList(),
                Tags = TagRules.ForStorage(request.ShowTags ?? analysis.ShowTags, request.MediaKind == "movies"), LibraryRelativePath = Y2Kable.Core.ProgramMediaLocation.RelativeOrAbsolute(mediaRoot ?? Y2Kable.Core.Y2KableRuntimeConfig.Load().MediaRoot, libraryFolder), LibraryFolder = Path.GetFullPath(libraryFolder)
            };

        if (persist) await CommitManifestAsync(libraryFolder, manifest, cancellationToken, catalogRoot);
        return manifest;
    }

    internal static bool WriteMissingNfos(string libraryFolder, ProgramAnalysis analysis,
        ProgramImportRequest request, ProgramManifest manifest)
    {
        var showPath = OwnedNfoPath(Path.Combine(libraryFolder, "tvshow.nfo"));
        var sourceShow = ReadMetadataNfo(Path.Combine(libraryFolder, "tvshow.nfo"));
        var show = new XElement("tvshow", new XElement("title", request.ShowTitle),
            request.Year.HasValue ? new XElement("year", request.Year.Value) : null,
            new XElement("uniqueid", new XAttribute("type", "y2kable"), manifest.ProgramId));
        foreach (var element in sourceShow?.Elements().Where(e => e.Name.LocalName is "plot" or "premiered" or "originaltitle") ?? [])
            show.Add(new XElement(element));
        SetNfoTags(show, request.ShowTags ?? analysis.ShowTags);
        // Prepare all documents before writing. Never copy arbitrary external XML into Tunarr's input.
        var documents = new List<(string Path, XElement Root)> { (showPath, show) };
        foreach (var file in analysis.Files.Where(f => f.IsIncluded && f.IsRecognized))
        {
            if (file.Kind == ProgramItemKind.Episode && file.MultipleMetadataEpisodes)
                throw new InvalidDataException("Review multi-episode metadata before importing: " + file.FileName);
            var root = new XElement("episodedetails", new XElement("title", file.Title),
                new XElement("showtitle", request.ShowTitle),
                file.Season.HasValue ? new XElement("season", file.Season.Value) : null,
                file.Episode.HasValue ? new XElement("episode", file.Episode.Value) : null);
            var extra = file.ExtraMetadata is null ? ReadMetadataNfo(Path.ChangeExtension(file.FullPath, ".nfo")) : XElement.Parse(file.ExtraMetadata);
            // Build the TVmaze ID from the reviewed association, never from the previous sidecar.
            foreach (var element in extra?.Elements().Where(e => e.Name.LocalName is "aired" or "premiered" or "year" or "originaltitle" ||
                e.Name.LocalName == "uniqueid" && !string.Equals((string?)e.Attribute("type"), "y2kable", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals((string?)e.Attribute("type"), "tvmaze", StringComparison.OrdinalIgnoreCase)) ?? []) root.Add(new XElement(element));
            if (!string.IsNullOrWhiteSpace(file.ExternalMetadataId))
                root.Add(new XElement("uniqueid", new XAttribute("type", "tvmaze"), file.ExternalMetadataId));
            ApplyExtraNfoFields(root, file, true);
            if (file.SummaryManual) root.SetElementValue("y2kable_description_manual", "true");
            if (!string.IsNullOrWhiteSpace(file.MetadataSource)) root.SetElementValue("y2kable_description_source", file.MetadataSource);
            documents.Add((OwnedNfoPath(Path.ChangeExtension(file.FullPath, ".nfo")), root));
        }
        var changed = documents.Any(doc => OwnedMetadataDiffers(doc.Path, doc.Root));
        if(changed) File.WriteAllText(Path.Combine(libraryFolder,".y2kable-metadata-refresh"),"Metadata refresh pending; retain until Tunarr confirms the scan.");
        foreach (var doc in documents) changed |= WriteOwnedMetadata(doc.Path, doc.Root);
        return changed;
    }

    internal static void SaveEditedNfo(string nfoPath, ProgramCandidate file)
    {
        // Legacy callers also write only the labeled copy.
        var root = ReadMetadataNfo(nfoPath) ?? new XElement("episodedetails");
        root.SetElementValue("title", file.Title);
        root.SetElementValue("season", file.Season); root.SetElementValue("episode", file.Episode);
        ApplyExtraNfoFields(root, file, true);
        WriteOwnedMetadata(OwnedNfoPath(nfoPath), root);
    }

    public async Task<ProgramAnalysis> EnrichFromTvMazeAsync(
        ProgramAnalysis analysis,
        string showTitle,
        int? year,
        CancellationToken cancellationToken, IProgress<string>? progress=null, bool replaceAutomatic=true)
    {
        static bool Eligible(ProgramCandidate file) =>
            file.IsIncluded && file.Kind == ProgramItemKind.Episode && !file.NeedsNumberReview;
        var included = analysis.Files.Count(Eligible);
        if (included == 0) return analysis with { LookupResult = new(0, 0, 0) };
        progress?.Report("Finding the show on TVmaze…");
        try
        {
            var search = await _http.GetFromJsonAsync<List<TvMazeSearchResult>>(
                $"https://api.tvmaze.com/search/shows?q={Uri.EscapeDataString(showTitle)}",
                cancellationToken) ?? [];
            var normalizedTitle = NormalizeTitle(showTitle);
            var match = search
                .OrderByDescending(result => NormalizeTitle(result.Show?.Name) == normalizedTitle)
                .ThenByDescending(result => year.HasValue && GetYear(result.Show?.Premiered) == year)
                .ThenByDescending(result => result.Score)
                .Select(result => result.Show)
                .FirstOrDefault(show => show is not null);
            if (match is null || NormalizeTitle(match.Name) != normalizedTitle ||
                (year.HasValue && GetYear(match.Premiered) is int matchedYear && matchedYear != year)) return analysis with { LookupResult=new(0,included,0) };

            var episodes = await _http.GetFromJsonAsync<List<TvMazeEpisode>>(
                $"https://api.tvmaze.com/shows/{match.Id}/episodes?specials=1",
                cancellationToken) ?? [];
            var lookup = episodes
                .Where(episode => episode.Season.HasValue && episode.Number.HasValue)
                .GroupBy(episode => (episode.Season!.Value, episode.Number!.Value))
                .ToDictionary(group => group.Key, group => group.First());

            var regularSeasons = episodes.Where(e => e.Season > 0 && e.Number.HasValue).Select(e => e.Season!.Value).Distinct().ToArray();

            var matched=0;var processed=0;
            var files = analysis.Files.Select(file =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Eligible(file)) return file;
                if ((++processed - 1) % 25 == 0 || processed == included)
                    progress?.Report($"Matching episode {processed} of {included}…");
                // Only infer a missing season when the matched series has exactly one regular season.
                // Multi-season absolute numbering remains for review, never silently mapped to season 1.
                if (!file.Season.HasValue &&
                    file.Episode.HasValue && !file.NumberingEdited && regularSeasons.Length == 1 &&
                    lookup.ContainsKey((regularSeasons[0], file.Episode.Value)))
                    file = file with { Season = regularSeasons[0], NumberingEdited = true, IsRecognized = true };
                if (!file.Season.HasValue || !file.Episode.HasValue ||
                    !lookup.TryGetValue((file.Season.Value, file.Episode.Value), out var episode))
                    return file;
                matched++;
                var generatedTitle = CleanAutomaticEpisodeTitle(episode.Name ?? "", showTitle);
                var missingTitle = file.TitleSource == "show" || string.IsNullOrWhiteSpace(file.Title);
                var useTitle = !file.TitleEdited && (replaceAutomatic || missingTitle) &&
                    !string.IsNullOrWhiteSpace(generatedTitle) &&
                    !string.Equals(generatedTitle, CleanTitleAnnotations(showTitle), StringComparison.OrdinalIgnoreCase);
                var title = useTitle ? generatedTitle : file.Title;
                var description = CleanHtml(episode.Summary);
                var summary = file.SummaryManual || (!replaceAutomatic && !string.IsNullOrWhiteSpace(file.Summary)) ||
                    string.IsNullOrWhiteSpace(description) ? file.Summary : description;
                return file with
                {
                    Title = title,
                    TitleSource = title!=file.Title?"lookup":file.TitleSource,
                    TitleNeedsSave = file.TitleNeedsSave || title != file.Title,
                    Summary = summary,
                    SummaryEdited = file.SummaryEdited || summary != file.Summary,
                    MetadataSource = summary==file.Summary ? file.MetadataSource : $"TVmaze https://www.tvmaze.com/episodes/{episode.Id} (CC BY-SA)",
                    ExternalMetadataId = episode.Id > 0 ? episode.Id.ToString() : null
                };
            }).ToList();
            return analysis with { Files = files, LookupResult=new(matched,included-matched,0) };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch(Exception ex)
        {
            // Metadata lookup is an enhancement. Local registration must still work offline.
            return analysis with { LookupResult=new(0,0,included,ex.Message) };
        }
    }

    private static List<T> Shuffle<T>(IReadOnlyList<T> source)
    {
        var result = source.ToList();
        Random.Shared.Shuffle(CollectionsMarshal.AsSpan(result));
        return result;
    }

    private static List<T> ShufflePairs<T>(IReadOnlyList<T> source)
    {
        var blocks = source.Chunk(2).Select(block => block.ToList()).ToList();
        Random.Shared.Shuffle(CollectionsMarshal.AsSpan(blocks));
        return blocks.SelectMany(block => block).ToList();
    }

    private static bool IsPathInside(string? candidate, string folder)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        var path = Path.GetFullPath(candidate);
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSelectedPath(string? candidate, HashSet<string> selectedPaths)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        return selectedPaths.Contains(Path.GetFullPath(candidate));
    }

    private static (string? Title, int? Year) ReadShowNfo(string path)
    {
        try
        {
            var root = ReadMetadataNfo(path);
            var title = root?.Element("title")?.Value?.Trim();
            return (title, int.TryParse(root?.Element("year")?.Value, out var year) ? year : null);
        }
        catch { return (null, null); }
    }

    private static (string? Title, int? Season, int? Episode) ReadEpisodeNfo(string path)
    {
        try
        {
            var root = ReadMetadataNfo(path);
            var title = root?.Element("title")?.Value?.Trim();
            var season = int.TryParse(root?.Element("season")?.Value, out var s) ? s : (int?)null;
            var episode = int.TryParse(root?.Element("episode")?.Value, out var e) ? e : (int?)null;
            return (title, season, episode);
        }
        catch { return (null, null, null); }
    }

    internal static string CleanTitleAnnotations(string value)
    {
        // Repeatedly remove balanced groups, including nested () and []. Leave unmatched delimiters alone.
        string previous;
        do
        {
            previous = value;
            value = Regex.Replace(value, @"\([^()]*\)|\[[^\[\]]*\]", " ");
        } while (value != previous);
        return Regex.Replace(value, @"\s+", " ").Trim();
    }

    private static string CleanFolderTitle(string name) => CleanTitleAnnotations(name);

    private static string FindContentRoot(string selectedFile, string? configuredMediaRoot = null)
    {
        var fileDirectory = new DirectoryInfo(Path.GetDirectoryName(selectedFile)!);
        for (var current = fileDirectory; current is not null; current = current.Parent)
        {
            if ((File.Exists(Path.Combine(current.FullName, "tvshow.nfo")) || File.Exists(Path.Combine(current.FullName, "tvshow.Y2Kable.nfo")))) return current.FullName;
        }

        if (SeasonFolderPattern().IsMatch(fileDirectory.Name) && fileDirectory.Parent is not null)
            return fileDirectory.Parent.FullName;

        var legacyRoot = configuredMediaRoot ?? Y2Kable.Core.Y2KableRuntimeConfig.Load().MediaRoot;
        if (string.IsNullOrWhiteSpace(legacyRoot)) return fileDirectory.FullName;
        var mediaRoot = Path.GetFullPath(legacyRoot).TrimEnd(Path.DirectorySeparatorChar);
        for (var current = fileDirectory; current?.Parent is not null; current = current.Parent)
        {
            if (current.Parent.FullName.TrimEnd(Path.DirectorySeparatorChar).Equals(mediaRoot, StringComparison.OrdinalIgnoreCase))
                return current.FullName;
        }
        return fileDirectory.FullName;
    }

    private static string SuggestTitleFromFile(string selectedFile, string contentRoot, string mediaKind)
    {
        var baseName = Path.GetFileNameWithoutExtension(selectedFile);
        if (string.Equals(mediaKind, "movies", StringComparison.OrdinalIgnoreCase))
            return CleanMovieTitle(baseName);

        var match = EpisodePattern().Match(baseName);
        if (match.Success && match.Index > 0)
        {
            var prefix = Regex.Replace(baseName[..match.Index], @"[\s._-]+$", string.Empty);
            prefix = CleanFolderTitle(Regex.Replace(prefix, @"[._]+", " "));
            if (!string.IsNullOrWhiteSpace(prefix)) return prefix;
        }
        return CleanFolderTitle(new DirectoryInfo(contentRoot).Name);
    }

    private static int? ExtractYear(string? value)
    {
        // A single-file selection can contain both the show's year and e.g. "Episode 2004".
        var withoutEpisode = EpisodeFileDetails.ExplicitNumber.Replace(value ?? string.Empty, " ");
        var match = Regex.Match(withoutEpisode, @"\b(?<year>(?:19|20)\d{2})\b");
        return match.Success ? int.Parse(match.Groups["year"].Value) : null;
    }

    private static string CleanEpisodeTitle(string baseName, int start, int episode)
    {
        var tail = start < baseName.Length ? baseName[start..] : string.Empty;
        tail = Regex.Replace(tail, @"^[\s._-]+", string.Empty);
        tail = CleanTitleAnnotations(Regex.Replace(tail, @"[._]+", " "));
        return string.IsNullOrWhiteSpace(tail) ? $"Episode {episode}" : tail;
    }

    private static string CleanMovieTitle(string baseName) =>
        CleanTitleAnnotations(Regex.Replace(baseName, @"[._]+", " "));

    private static string NormalizeTitle(string? value) =>
        Regex.Replace(value ?? string.Empty, @"[^A-Za-z0-9]", string.Empty).ToUpperInvariant();

    private static int? GetYear(string? date) =>
        DateTime.TryParse(date, out var parsed) ? parsed.Year : null;

    private static string? CleanHtml(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var withoutTags = Regex.Replace(value, "<[^>]+>", string.Empty);
        return WebUtility.HtmlDecode(withoutTags).Trim();
    }

    private static string IdentityKey(int? season, int? episode, string title) =>
        $"{season ?? -1}|{episode ?? -1}|{Regex.Replace(title, @"[^A-Za-z0-9]", string.Empty).ToUpperInvariant()}";

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Where(character => !invalid.Contains(character)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Imported Program" : cleaned;
    }

    private static void SaveXml(string path, XElement root)
    {
        var document = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
        document.Save(path);
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"(?ix)S(?<season>\d{1,3})[\s._-]*E(?<episode>\d{1,4})(?!\d)")]
    private static partial Regex EpisodePattern();

    [GeneratedRegex(@"(?ix)^(?:Season\s*\d+|S\d{1,2}|Specials?)$")]
    private static partial Regex SeasonFolderPattern();

    internal sealed record PreparedImport(string LibraryFolder, ProgramAnalysis Analysis);

    internal sealed record ProgramManifest(
        int SchemaVersion,
        string ProgramId,
        string Title,
        int? Year,
        string MediaKind,
        int? ChannelNumber,
        string ChannelName,
        string ScheduleMode,
        bool IncludeOnDemand,
        DateTimeOffset UpdatedAt,
        List<ManifestItem> Items)
    {
        public bool Enabled { get; init; } = true;
        public string[] DeletedRelativePaths {get;init;}=[];
        public string? SelectionRelativePath { get; init; }
        public string? ChannelId { get; init; }
        public IReadOnlyList<ChannelAssignment>? Channels { get; init; }
        [JsonIgnore] public IReadOnlyList<ChannelAssignment> EffectiveChannels => Channels ?? ChannelAssignment.FromLegacy(ChannelId, ChannelNumber, ChannelName);
        public List<SavedChannelLineup> SuspendedChannels { get; init; } = [];
        public string[] Tags { get; init; } = [];
        public string? LibraryRelativePath { get; init; }
        public string? LibraryFolder { get; init; }
        public string? ResolveFolder(string legacyRoot) => ProgramMediaLocation.Resolve(legacyRoot, LibraryRelativePath, LibraryFolder);
        public bool RecoveredFromTunarr { get; init; }
    }

    internal sealed record ManifestItem(
        string Id,
        string RelativePath,
        int? Season,
        int? Episode,
        string Title,
        string? Summary,
        string? MetadataSource,
        string? ExternalMetadataId)
    {
        public bool Enabled { get; init; } = true;
        public ProgramItemKind Kind { get; init; }
        public string[]? Tags { get; init; }
        public string[]? RemovedTags { get; init; }
        public string[] EffectiveTags { get; init; } = [];
        public bool SummaryManual { get; init; }
        public bool TitleManual { get; init; }
        public string? TitleSource { get; init; }
        public PlacementRule? Placement { get; init; }
    }

    private sealed class ChannelApi
    {
        [JsonPropertyName("id")] public string Id { get; init; } = "";
        [JsonPropertyName("number")] public int Number { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
    }

    private sealed class LibraryProgramApi
    {
        [JsonPropertyName("id")] public string Id { get; init; } = "";
        [JsonPropertyName("duration")] public double Duration { get; init; }
        [JsonPropertyName("program")] public ImportProgramApi? Program { get; init; }
    }

    private sealed class ImportProgramApi
    {
        [JsonPropertyName("type")] public string? Type { get; init; }
        [JsonPropertyName("state")] public string? State { get; init; }
        [JsonPropertyName("externalId")] public string? ExternalId { get; init; }
        [JsonPropertyName("episodeNumber")] public int? EpisodeNumber { get; init; }
        [JsonPropertyName("season")] public ImportSeasonApi? Season { get; init; }
    }

    private sealed class ImportSeasonApi
    {
        [JsonPropertyName("index")] public int? Index { get; init; }
    }

    private sealed class TvMazeSearchResult
    {
        [JsonPropertyName("score")] public double Score { get; init; }
        [JsonPropertyName("show")] public TvMazeShow? Show { get; init; }
    }

    private sealed class TvMazeShow
    {
        [JsonPropertyName("id")] public int Id { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("premiered")] public string? Premiered { get; init; }
    }

    private sealed class TvMazeEpisode
    {
        [JsonPropertyName("id")] public int Id { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("season")] public int? Season { get; init; }
        [JsonPropertyName("number")] public int? Number { get; init; }
        [JsonPropertyName("summary")] public string? Summary { get; init; }
    }
}
