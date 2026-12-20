using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LibVLCSharp.Shared;
namespace Y2Kable;

public partial class MainWindow
{
    private CancellationTokenSource? _savedStreamCancellation;
    private bool _savedStreamWaiting, _savedStreamFinite;
    private Border? _savedStreamPanel;
    private TextBlock? _savedStreamMessage;
    private int _savedStreamAttempt;
    private const int SavedStreamAttempts=6;

    private void CancelSavedStream()
    {
        _savedStreamCancellation?.Cancel();_savedStreamCancellation=null;
        if(_savedStreamPanel is not null)_savedStreamPanel.Visibility=Visibility.Collapsed;
        if(_savedStreamWaiting){_onDemandPlaying=false;_onDemandPlaybackReady=false;if(_playbackReady)_=StopPlaybackAsync();}
        _savedStreamWaiting=false;
    }
    private void ShowSavedStreamWaiting(string message)
    {
        if(_savedStreamPanel is null){
            var content=new StackPanel{MaxWidth=580};
            content.Children.Add(new TextBlock{Text="EXTERNAL VIDEO",FontSize=24,Foreground=Brushes.White,Margin=new Thickness(0,0,0,12)});
            _savedStreamMessage=new TextBlock{Foreground=Brushes.White,FontSize=17,TextWrapping=TextWrapping.Wrap};content.Children.Add(_savedStreamMessage);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,18,0,0)};
            var retry=new Button{Content="Retry now (Enter)",Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,12,0),Focusable=false};retry.Click+=(_,_)=>RetrySavedStream();buttons.Children.Add(retry);
            var leave=new Button{Content="Back to External Video",Padding=new Thickness(12,7,12,7),Focusable=false};leave.Click+=(_,_)=>{ShowOnDemand();OpenOnDemandCategory(OnDemandCategory.Streams);};buttons.Children.Add(leave);content.Children.Add(buttons);
            _savedStreamPanel=new Border{Background=Brushes.Black,Padding=new Thickness(26),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Child=content};
            Panel.SetZIndex(_savedStreamPanel,250);VideoInputSurface.Children.Add(_savedStreamPanel);
        }
        _savedStreamWaiting=true;_onDemandPlaybackReady=false;
        _savedStreamMessage!.Text=(_currentOnDemandItem?.Title??"")+"\n\n"+message;
        _savedStreamPanel.Visibility=Visibility.Visible;HideOnDemandTransport();
        ChannelBanner.Visibility=Visibility.Collapsed;StatusText.Visibility=Visibility.Collapsed;
    }
    private void RetrySavedStream()
    {
        if(!_savedStreamWaiting || _currentOnDemandItem is not {StreamId:not null} item)return;
        StartOnDemandPlayback(item,0);
    }
    private async Task RunSavedStreamAsync(OnDemandCatalogItem item,int generation)
    {
        var cancellation=new CancellationTokenSource();_savedStreamCancellation=cancellation;var token=cancellation.Token;
        bool Current()=>!token.IsCancellationRequested && !_channelDirectoryClosed && !_residentHidden && !_bedtimeBlocked && generation==_tuneGeneration && _onDemandPlaying && ReferenceEquals(_currentOnDemandItem,item);
        ExitOnDemand();if(GuideOverlay.Visibility==Visibility.Visible)HideGuide();
        string? location=null;
        try {
            for(_savedStreamAttempt=1;_savedStreamAttempt<=SavedStreamAttempts&&Current();_savedStreamAttempt++){
                ShowSavedStreamWaiting($"Opening video · attempt {_savedStreamAttempt} of {SavedStreamAttempts}…");
                await StopPlaybackAsync();if(!Current())return;
                bool retryable=true;
                try {
                    var resolved=await ResolveSavedStreamAsync(item.StreamId!,token);location=resolved.Url;_savedStreamFinite=resolved.Finite;
                    if(!Current())return;
                    if(await SwitchPlaybackAsync(location,FromType.FromLocation,Current) && Current()){
                        bool decoded=false;
                        for(int i=0;i<100&&Current();i++){
                            using(var media=_player.Media){var stats=media?.Statistics;decoded=stats is {} s && (s.DecodedVideo>0||s.DecodedAudio>0);}
                            if(decoded||_player.State is VLCState.Error or VLCState.Ended)break;
                            await Task.Delay(200,token);
                        }
                        if(!Current())return;
                        if(decoded){
                            _savedStreamWaiting=false;_savedStreamPanel!.Visibility=Visibility.Collapsed;_onDemandPlaybackReady=true;ApplyOnDemandInfo();
                            _savedStreamAttempt=0;long lastDecoded=-1;var stalled=System.Diagnostics.Stopwatch.StartNew();
                            while(Current()){
                                await Task.Delay(500,token);
                                long count;using(var media=_player.Media){var stats=media?.Statistics;count=(long)(stats?.DecodedVideo??0)+(long)(stats?.DecodedAudio??0);}
                                if(count!=lastDecoded || _player.State==VLCState.Paused){lastDecoded=count;stalled.Restart();}
                                if(_player.State is VLCState.Error or VLCState.Ended || stalled.Elapsed>TimeSpan.FromSeconds(30))break;
                            }
                            if(!Current())return;
                            if(_savedStreamFinite && _player.State==VLCState.Ended)retryable=false;
                        }
                    }
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){return;}
                catch(HttpRequestException ex){retryable=ex.StatusCode is not (System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound);}
                catch(Exception ex)when(ex is System.IO.IOException or System.Text.Json.JsonException or InvalidOperationException or OperationCanceledException){ }
                if(!Current())return;
                if(IsOnDemandVisible || GuideOverlay.Visibility==Visibility.Visible){_onDemandPlaybackReady=false;PlayChannel(_channelIndex,showBanner:false);return;}
                _onDemandPlaybackReady=false;await StopPlaybackAsync();if(!Current())return;
                if(location is not null){await CloseSavedStreamAsync(location);location=null;}
                if(!Current())return;
                if(!retryable || _savedStreamAttempt>=SavedStreamAttempts){ShowSavedStreamWaiting(!retryable?"The video ended or this link cannot currently be opened. Check the link or retry when it is available.":"The source is still unavailable. Automatic retries have paused. You can retry here when the broadcast is ready.");return;}
                var seconds=new[]{5,10,20,30,60}[Math.Clamp(_savedStreamAttempt-1,0,4)];
                ShowSavedStreamWaiting($"Waiting for playable video. The broadcast may not have started, or the source may be temporarily unavailable. Retrying in {seconds} seconds.");
                await Task.Delay(TimeSpan.FromSeconds(seconds),token);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){ }
        finally {
            if(location is not null)await CloseSavedStreamAsync(location);
            if(ReferenceEquals(_savedStreamCancellation,cancellation))_savedStreamCancellation=null;
            cancellation.Dispose();
        }
    }
    private static async Task CloseSavedStreamAsync(string location)
    {
        try{using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(3)};using var response=await http.DeleteAsync(location);}catch{ }
    }
}
