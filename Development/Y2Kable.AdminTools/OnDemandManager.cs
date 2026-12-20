using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Y2Kable.AdminTools;

public sealed class OnDemandManagementRow : INotifyPropertyChanged
{
    public ProgramInventoryRow Program { get; }
    public string Name => Program.Name;
    public string SourceLabel => Program.SourceLabel;
    public string Type { get; }
    public string Classification { get; }
    public string Channels { get; }
    public string Files => Program.Available.ToString("N0");
    public string Status => !Program.Enabled ? "PROGRAM HIDDEN" : Program.Available == 0 ? "WAITING FOR MEDIA" : Included ? "AVAILABLE" : "EXCLUDED";
    public string StatusColor => Status == "AVAILABLE" ? "#31C06B" : Status == "EXCLUDED" ? "#B5BDC2" : "#F0C85B";
    public string[] Tags { get; }
    public bool CanManage { get; } = true;
    public string ManagementTip => "Change whether this program appears in On Demand. Older library entries are upgraded automatically on the first change.";
    public bool Included { get; private set; }

    internal OnDemandManagementRow(ProgramInventoryRow program, ProgramImportService.ProgramManifest? manifest)
    {
        Program = program;
        Included = program.Edit.IncludeOnDemand;
        Tags = program.ArchiveProgramTags ?? manifest?.Tags ?? [];
        // The parent program owns its type; a feature movie can belong to a TV series.
        var movie = program.Edit.MediaKind.Equals("movies", StringComparison.OrdinalIgnoreCase);
        Type = movie ? "MOVIE" : "TV SERIES";
        var visible = TagRules.Visible(Tags, movie);
        var guide = visible.Contains("kids") ? "KIDS" : visible.Contains("sports") ? "SPORTS" : visible.Contains("movies") ? "MOVIES" : "TELEVISION";
        Classification = visible.Contains("adult") ? guide + " · ADULT" : guide;
        Channels = program.Edit.EffectiveChannels.Count == 0 ? "Library only" :
            string.Join(", ", program.Edit.EffectiveChannels.OrderBy(c => c.Number).Select(c => c.Number.HasValue ? $"{c.Number} {c.Name}" : c.Name));
    }

    public void SetIncluded(bool value)
    {
        Included = value;
        OnPropertyChanged(nameof(Included)); OnPropertyChanged(nameof(Status)); OnPropertyChanged(nameof(StatusColor));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public static class OnDemandManager
{
    public static IReadOnlyList<OnDemandManagementRow> Load(IEnumerable<ProgramInventoryRow> programs,
        string catalog = ProgramImportService.GlobalCatalogRoot, string? mediaRoot = null)
    {
        if (catalog == ProgramImportService.GlobalCatalogRoot)
            catalog = Y2Kable.Core.Y2KableRuntimeConfig.Load().ProgramCatalogRoot;
        mediaRoot ??= Y2Kable.Core.Y2KableRuntimeConfig.Load().MediaRoot;
        var global = Directory.Exists(catalog) ? Directory.EnumerateFiles(catalog, "*.json")
            .Select(ProgramImportService.ReadManifest).OfType<ProgramImportService.ProgramManifest>()
            .OrderByDescending(m => m.UpdatedAt).DistinctBy(m => m.ProgramId).ToDictionary(m => m.ProgramId) : [];
        // Imported programs own their locations. Movie visibility cannot depend
        // on an optional legacy root or a folder literally named Movies.
        return programs.Select(program =>
        {
            // An Archive manifest would reload the entire channel for each individual row.
            if (program.ArchiveProgramTags != null) return new OnDemandManagementRow(program, null);
            var local = program.Edit.IsArchive ? ArchiveSchedulerLibrary.Manifest(program) : ProgramImportService.ReadManifest(Path.Combine(program.Edit.LibraryFolder, ".y2kable-program.json"));
            return new OnDemandManagementRow(program, local ?? global.GetValueOrDefault(program.Edit.ProgramId));
        }).OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
