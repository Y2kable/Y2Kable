using System.Text.RegularExpressions;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    private static bool IsPokemonTitle(string title) =>
        title.Replace('é', 'e').Equals("Pokemon", StringComparison.OrdinalIgnoreCase);

    // A child Extras/Specials/season folder must reuse the registered show's root.
    // Do not merge unrelated Pokémon spinoffs or movie collections by name similarity.
    private static string PokemonProgramRoot(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            var manifest = ReadManifest(Path.Combine(dir.FullName, ".y2kable-program.json"));
            var title = manifest?.Title ?? ReadShowNfo(Path.Combine(dir.FullName, "tvshow.nfo")).Title;
            if (title is not null) return IsPokemonTitle(title) ? dir.FullName : folder;
        }
        return folder;
    }

    private static bool IsSpecialFolder(string path) => path.Split('\\', '/')
        .SkipLast(1).Any(part => Regex.IsMatch(part, @"^(?:extras?|specials?|season[ ._-]*0+|s0+)$", RegexOptions.IgnoreCase));

    private static void NormalizePokemonSpecials(List<ProgramCandidate> files, ProgramManifest? manifest)
    {
        var reserved = files.Where(f => f.Season == 0 && f.Episode > 0).Select(f => f.Episode!.Value)
            .Concat((manifest?.Items ?? []).Where(f => f.Season == 0 && f.Episode > 0).Select(f => f.Episode!.Value)).ToHashSet();
        foreach (var pair in files.Select((file, index) => (file, index)).OrderBy(p => p.file.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            var file = pair.file;
            if (file.Kind == ProgramItemKind.Movie || (file.Kind != ProgramItemKind.Special && !IsSpecialFolder(file.RelativePath))) continue;
            if (file.Kind == ProgramItemKind.Episode && file.Season == 0 && file.Episode > 0) continue;
            // Reuse any saved Season 0 number; reserve all existing numbers before allocating.
            var old = manifest?.Items.FirstOrDefault(i => i.RelativePath.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase));
            var episode = old?.Season == 0 && old.Episode > 0 ? old.Episode.Value : 0;
            if (episode == 0)
            {
                episode = 1;
                while (reserved.Contains(episode)) episode++;
            }
            reserved.Add(episode);
            files[pair.index] = file with { Kind = ProgramItemKind.Episode, Season = 0, Episode = episode,
                KindEdited = file.Kind != ProgramItemKind.Episode, NumberingEdited = true };
        }
    }
}
