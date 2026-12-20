using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Threading;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    private IReadOnlyList<OnDemandCatalogItem> _savedStreamItems=[];
    private string? _savedStreamsRevision;
    private bool _streamsLoading;
    private DispatcherTimer? _streamsPoll;
    private async Task LoadOnDemandLibraryAsync(int generation)
    {
        try {
            var catalog=await ClientRuntime.GetAsync<OnDemandCatalogItem[]>("catalog");
            if(generation!=_onDemandOpenGeneration || !IsOnDemandVisible || _channelDirectoryClosed)return;
            _onDemandCatalog=catalog;
            if(_onDemandReturnGeneration==generation) {
                _onDemandReturnGeneration=null;
                if(RestoreOnDemandPlaybackSelection())return;
            }
            RefreshOnDemandContents(false);
        } catch { if(generation==_onDemandOpenGeneration && IsOnDemandVisible)OnDemandContextDescription.Text="The library is unavailable. External Video can still be opened separately."; }
    }
    private void RefreshOnDemandContents(bool streams)
    {
        if(_onDemandView==OnDemandView.Categories){UpdateOnDemandCategorySelection();return;}
        if(_onDemandView!=OnDemandView.Items || streams!=(_onDemandCategory==OnDemandCategory.Streams))return;
        var selected=_onDemandVisibleItems.ElementAtOrDefault(_onDemandSelectionIndex)?.Path;
        _onDemandSearchSource=FilterOnDemandItems(_onDemandCategory);
        _onDemandVisibleItems=OnDemandSearch.Filter(_onDemandSearchSource,OnDemandSearchBox.Text);
        var index=_onDemandVisibleItems.ToList().FindIndex(i=>i.Path==selected);
        _onDemandSelectionIndex=index>=0?index:Math.Clamp(_onDemandSelectionIndex,0,Math.Max(0,_onDemandVisibleItems.Count-1));
        BuildOnDemandList();UpdateOnDemandItemContext();
    }
    private void StartStreamsPolling()
    {
        if(_streamsPoll is null){
            _streamsPoll=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
            _streamsPoll.Tick+=async(_,_)=>{if(IsOnDemandVisible&&!_channelDirectoryClosed)await RefreshSavedStreamsAsync(_onDemandOpenGeneration);};
            Closed+=(_,_)=>_streamsPoll.Stop();
        }
        _streamsPoll.Start();
    }
    private async Task RefreshSavedStreamsAsync(int generation)
    {
        if(_streamsLoading)return;_streamsLoading=true;
        try {
            var library=await ClientRuntime.GetAsync<StreamsSnapshot>("streams");
            if(generation!=_onDemandOpenGeneration||!IsOnDemandVisible||_channelDirectoryClosed)return;
            if(library.Revision==_savedStreamsRevision)return;
            _savedStreamsRevision=library.Revision;
            _savedStreamItems=library.Items.Select(i=>new OnDemandCatalogItem(i.Name,"EXTERNAL VIDEO","","","stream://"+i.Id){StreamId=i.Id}).ToArray();
            RefreshOnDemandContents(true);
        }catch{if(generation==_onDemandOpenGeneration&&IsOnDemandVisible&&_onDemandCategory==OnDemandCategory.Streams)OnDemandContextDescription.Text="External Video is unavailable. Check the host connection; this list will retry automatically.";}
        finally{_streamsLoading=false;}
    }
    private async Task<(string Url,bool Finite)> ResolveSavedStreamAsync(string id,CancellationToken token)
    {
        var result=await ClientRuntime.GetAsync<JsonElement>("streams/play/"+id,token);
        return (new Uri(new Uri(RuntimeConfig.HouseholdServerUrl),result.GetProperty("url").GetString()!).AbsoluteUri,result.TryGetProperty("finiteMedia",out var finite)&&finite.ValueKind==JsonValueKind.True);
    }
}
