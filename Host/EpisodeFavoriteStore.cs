using System.IO;
using System.Text.Json;

namespace Y2Kable;

internal sealed record EpisodeFavorite(
    string ShowName,
    string EpisodeTitle,
    string EpisodeCode,
    string Description);

internal sealed class EpisodeFavoriteStore
{
    private readonly string _filePath;
    private readonly List<EpisodeFavorite> _favorites;

    public EpisodeFavoriteStore()
    {
        var directory = Path.Combine(
            BetaPaths.LocalData(), "Y2Kable");
        _filePath = Path.Combine(directory, "favorites.json");
        _favorites = Load();
    }

    public IReadOnlyList<EpisodeFavorite> All => _favorites
        .OrderBy(item => item.ShowName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(item => item.EpisodeTitle, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public bool Contains(string showName, string episodeTitle) =>
        _favorites.Any(item => SameEpisode(item, showName, episodeTitle));

    public bool Toggle(EpisodeFavorite favorite)
    {
        var existing = _favorites.FindIndex(item =>
            SameEpisode(item, favorite.ShowName, favorite.EpisodeTitle));
        bool isFavorite;
        if (existing >= 0)
        {
            _favorites.RemoveAt(existing);
            isFavorite = false;
        }
        else
        {
            _favorites.Add(favorite);
            isFavorite = true;
        }
        Save();
        return isFavorite;
    }

    private List<EpisodeFavorite> Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return [];
            return JsonSerializer.Deserialize<List<EpisodeFavorite>>(File.ReadAllText(_filePath)) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(_filePath)!;
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(_favorites, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_filePath, json);
    }

    private static bool SameEpisode(EpisodeFavorite favorite, string showName, string episodeTitle) =>
        string.Equals(Normalize(favorite.ShowName), Normalize(showName), StringComparison.Ordinal) &&
        string.Equals(Normalize(favorite.EpisodeTitle), Normalize(episodeTitle), StringComparison.Ordinal);

    private static string Normalize(string value) =>
        string.Join(' ', value.Trim().ToUpperInvariant()
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
}
