using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    private readonly SemaphoreSlim _reviewGate=new(1,1);
    private async void ToggleReview()
    {
        if(!_playbackReady||_channelDirectoryClosed||_fakePowerOff||_bedtimeBlocked||_auxActive||_remoteFallback!=null||
            _player.State is not (LibVLCSharp.Shared.VLCState.Playing or LibVLCSharp.Shared.VLCState.Paused))return;
        var item=_onDemandPlaying?_currentOnDemandItem:null;
        var active=_activePlayback;
        if(_onDemandPlaying ? item==null||item.StreamId!=null : active==null||IsTuning||_localMissing||
           LocalPlayback&&_localOpening?.Segment.Key!=active.Segment.Key)return;
        var generation=_activeGeneration;
        bool Same()=>generation==_activeGeneration&&_onDemandPlaying==(item!=null)&&
            (item!=null?item==_currentOnDemandItem:active!.Segment.Key==_activePlayback?.Segment.Key);
        await _reviewGate.WaitAsync();
        try{
            if(!Same())return;
            var target=item!=null?new ReviewTarget("","",0,item.Path):new ReviewTarget(active!.ChannelId,active.Segment.Key,active.PresentationTime,null);
            var settings=ClientRuntime.Settings??ClientRuntime.LoadSettings();
            if(settings==null)return;
            using var http=ClientRuntime.Configured(settings);
            http.Timeout=TimeSpan.FromSeconds(10);
            using var body=new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(target),System.Text.Encoding.UTF8,"application/json");
            using var reply=await http.PostAsync("review-toggle",body);
            reply.EnsureSuccessStatusCode();
            var marked=System.Text.Json.JsonSerializer.Deserialize<bool>(await reply.Content.ReadAsStringAsync());
            if(Same())ShowPlaybackNotice(marked?"Marked for review":"Unmarked for review");
        }catch(Exception ex){PlaybackDiagnostics.Write("review-failed",new{reason=ex.GetType().Name});if(Same())ShowPlaybackNotice("Review change failed");}
        finally{_reviewGate.Release();}
    }
}
