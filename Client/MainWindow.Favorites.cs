using System.Windows;

namespace Y2Kable;

public partial class MainWindow
{
    private readonly EpisodeFavoriteStore _episodeFavorites = new();
    private ProgramMetadata? _currentProgramMetadata;

    private void ToggleFavoriteForCurrentContext()
    {
        if (IsOnDemandVisible)
        {
            if (_onDemandView == OnDemandView.Categories || _onDemandVisibleItems.Count == 0) return;
            var item = _onDemandVisibleItems[Wrap(_onDemandSelectionIndex, _onDemandVisibleItems.Count)];
            if (item.IsSeries) return;
            _episodeFavorites.Toggle(new EpisodeFavorite(item.SeriesTitle, item.Title, item.Kind, item.Description));
            ShowPlaybackNotice(_episodeFavorites.Contains(item.SeriesTitle, item.Title) ? "Favorite saved" : "Favorite removed");
            if (_onDemandCategory == OnDemandCategory.Favorites) OpenOnDemandCategory(_onDemandCategory);
            ResetOnDemandInactivityTimer();
            return;
        }
        if (GuideOverlay.Visibility == Visibility.Visible)
        {
            var program = SelectedGuideProgram();
            if (program is null || !program.IsAvailable) return;
            _episodeFavorites.Toggle(new EpisodeFavorite(
                program.ShowName,
                program.Title,
                string.Empty,
                program.Description ?? string.Empty));
            UpdateGuideFavoriteStar();
            ResetGuideInactivityTimer();
            return;
        }

        if (ChannelBanner.Visibility != Visibility.Visible) return;
        if (_onDemandPlaying && _currentOnDemandItem is { } onDemand)
        {
            _episodeFavorites.Toggle(new EpisodeFavorite(onDemand.SeriesTitle, onDemand.Title, onDemand.Kind, onDemand.Description));
            UpdateCurrentFavoriteStar();
            _channelBannerTimer.Stop();
            _channelBannerTimer.Interval = TimeSpan.FromSeconds(5);
            _channelBannerTimer.Start();
            return;
        }
        if (_currentProgramMetadata is null) return;
        var current = _currentProgramMetadata;
        _episodeFavorites.Toggle(new EpisodeFavorite(
            current.ShowName,
            current.EpisodeTitle,
            current.EpisodeCode,
            current.Description ?? string.Empty));
        UpdateCurrentFavoriteStar();
        _channelBannerTimer.Stop();
        _channelBannerTimer.Interval = TimeSpan.FromSeconds(5);
        _channelBannerTimer.Start();
    }

    private void UpdateCurrentFavoriteStar()
    {
        if (_onDemandPlaying && _currentOnDemandItem is { } item)
        {
            EpisodeFavoriteStar.Visibility = _activeTheme.FavoriteStar && _episodeFavorites.Contains(item.SeriesTitle, item.Title)
                ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        EpisodeFavoriteStar.Visibility = _activeTheme.FavoriteStar && _currentProgramMetadata is not null &&
                                         _episodeFavorites.Contains(
                                             _currentProgramMetadata.ShowName,
                                             _currentProgramMetadata.EpisodeTitle)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateGuideFavoriteStar()
    {
        foreach (var cell in _guideCells)
        {
            var program = _guideChannels[cell.ChannelIndex].Programs[cell.ProgramIndex];
            Y2Kable.Themes.ThemeSurfaces.SetIsFavorite(cell.Border, program.IsAvailable && _episodeFavorites.Contains(program.ShowName, program.Title));
        }
        RefreshViewerTheme();
        var selected = SelectedGuideProgram();
        GuideFavoriteStar.Visibility = _activeTheme.FavoriteStar && selected is not null && selected.IsAvailable &&
                                       _episodeFavorites.Contains(selected.ShowName, selected.Title)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private IReadOnlyList<OnDemandCatalogItem> FavoriteOnDemandItems()
    {
        var playable = FlattenOnDemand(_onDemandCatalog).ToArray();
        return _episodeFavorites.All.Select(favorite => playable.FirstOrDefault(item =>
                NormalizeFavorite(item.SeriesTitle).Equals(NormalizeFavorite(favorite.ShowName), StringComparison.Ordinal) &&
                NormalizeFavorite(item.Title).Equals(NormalizeFavorite(favorite.EpisodeTitle), StringComparison.Ordinal)))
            .Where(item => item is not null).Select(item => item! with { IsFavorite = true }).ToList();
    }

    private static string NormalizeFavorite(string value) => string.Join(' ', value.Trim().ToUpperInvariant()
        .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
}
