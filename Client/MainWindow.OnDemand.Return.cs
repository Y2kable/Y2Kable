namespace Y2Kable;
public partial class MainWindow
{
    private bool RestoreOnDemandPlaybackSelection()
    {
        if(!_onDemandPlaying || _currentOnDemandItem is not {} current)return false;
        EndOnDemandSearchEditing();
        ResetOnDemandSearch();
        bool Matches(OnDemandCatalogItem item)=>string.Equals(item.Path,current.Path,StringComparison.OrdinalIgnoreCase);
        var series=_onDemandCatalog.FirstOrDefault(item=>item.IsSeries&&item.Children!.Any(Matches));
        // Preserve the list already used to open playback if a catalog refresh
        // temporarily omitted it. Returning never modifies Resume Series history.
        series??=_onDemandSeries?.Children?.Any(Matches)==true?_onDemandSeries:null;
        if(series is not null) {
            if(!FilterOnDemandItems(_onDemandCategory).Any(item=>item.IsSeries&&item.Children!.Any(Matches)))
                _onDemandCategory=OnDemandCategory.TvSeries;
            _onDemandParentSelectionIndex=Math.Max(0,FilterOnDemandItems(_onDemandCategory).ToList().FindIndex(item=>item.IsSeries&&item.Children!.Any(Matches)));
            OpenOnDemandSeries(series);
        } else {
            if(current.StreamId is not null)_onDemandCategory=OnDemandCategory.Streams;
            else if(!FilterOnDemandItems(_onDemandCategory).Any(Matches))
                _onDemandCategory=current.Kind=="MOVIE"?OnDemandCategory.Movies:OnDemandCategory.All;
            OpenOnDemandCategory(_onDemandCategory);
        }
        int index=_onDemandVisibleItems.ToList().FindIndex(Matches);
        if(index<0)return false;
        _onDemandSelectionIndex=index;
        BuildOnDemandList();
        UpdateOnDemandItemContext();
        UpdateOnDemandFooterInstructions();
        return true;
    }
}
