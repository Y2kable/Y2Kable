using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Y2Kable.Presentation;
namespace Y2Kable;
public partial class MainWindow
{
    private DispatcherTimer _upNextTimer=null!;
    private Viewbox _upNextView=null!;
    private string? _upNextChannel,_upNextNetwork;
    private GuideProgram[] _upNextPrograms=[];
    private DateTimeOffset _upNextRefresh,_upNextHide;
    private bool _upNextBusy,_upNextLeaving;
    private readonly HashSet<string> _upNextShown=[];
    private void InitializeUpNext()
    {
        _upNextView=new Viewbox{Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(25,0,0,32),IsHitTestVisible=false};
        VideoInputSurface.Children.Add(_upNextView);Panel.SetZIndex(_upNextView,100);
        _upNextTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
        _upNextTimer.Tick+=async(_,_)=>await TickUpNext();_upNextTimer.Start();Closed+=(_,_)=>_upNextTimer.Stop();
    }
    private void UpdateUpNextSize()
    {
        if (_upNextView is null) return;
        var scale = OverlayScale;
        _upNextView.Width = Math.Min(520 * scale, Math.Max(180 * scale, VideoInputSurface.ActualWidth * .72));
        _upNextView.Margin = new Thickness(25 * scale, 0, 0, 32 * scale);
    }
    private bool SuppressUpNext => _channelDirectoryClosed||_weatherChannel is not null||_iptvChannel is not null||_music is not null||_onDemandPlaying||_auxActive||_fakePowerOff||_bedtimeBlocked||IsTuning||IsOnDemandVisible||GuideOverlay.Visibility==Visibility.Visible||ChannelBanner.Visibility==Visibility.Visible||_branding is null||Channels.Length==0;
    private async Task TickUpNext()
    {
        var utc=DateTimeOffset.UtcNow;
        if(SuppressUpNext){_upNextView.Visibility=Visibility.Collapsed;return;}
        var channel=Channels[_channelIndex];
        if(_upNextChannel!=channel.Id)
        {
            _upNextChannel=channel.Id;_upNextPrograms=[];_upNextRefresh=DateTimeOffset.MinValue;_upNextView.Visibility=Visibility.Collapsed;
        }
        var now=ViewedLiveTime;
        if(_activePlayback?.Parent is null)return;
        var network=_branding!.NetworkAt(now);
        var options=_branding.BannerAt(now);
        if(_upNextNetwork!=network?.Key){_upNextNetwork=network?.Key;_upNextView.Visibility=Visibility.Collapsed;}
        if(!options.Enabled||_activePlayback?.ShowBug!=true)
        {_upNextView.Visibility=Visibility.Collapsed;return;}
        if(_upNextView.Visibility==Visibility.Visible&&utc>=_upNextHide&&!_upNextLeaving)
        {
            _upNextLeaving=true;
            var move=new TranslateTransform();_upNextView.RenderTransform=move;
            var slide=new DoubleAnimation(0,-_upNextView.ActualWidth-40,TimeSpan.FromMilliseconds(350));
            slide.Completed+=(_,_)=>{if(_upNextLeaving)_upNextView.Visibility=Visibility.Collapsed;};
            move.BeginAnimation(TranslateTransform.XProperty,slide);
        }
        if(_upNextBusy)return;
        if(utc>=_upNextRefresh)
        {
            _upNextBusy=true;
            try
            {
                var result=await _guideData.GetGuideAsync(new[]{(channel.Number,channel.Name,channel.Id)},now.AddHours(-4),now.AddHours(8));
                if(_upNextChannel==channel.Id)_upNextPrograms=result.FirstOrDefault()?.Programs.ToArray()??[];
            }
            catch(Exception ex){System.Diagnostics.Debug.WriteLine("Up Next: "+ex.Message);}
            finally{_upNextBusy=false;_upNextRefresh=utc.AddSeconds(30);}
        }
        if(SuppressUpNext||Channels.ElementAtOrDefault(_channelIndex)?.Id!=channel.Id)return;
        now=ViewedLiveTime;network=_branding!.NetworkAt(now);options=_branding.BannerAt(now);
        if(!options.Enabled||_activePlayback?.ShowBug!=true)return;
        var parent=_activePlayback?.Parent;
        var current=parent is null?null:_upNextPrograms.FirstOrDefault(p=>p.IsAvailable&&Math.Abs(p.Start.ToUnixTimeMilliseconds()-parent.Start)<2);
        if(current is null)return;
        var next=_upNextPrograms.FirstOrDefault(p=>p.IsAvailable&&p.Start>=current.Stop);
        if(next is null)return;
        var seconds=(current.Stop-now).TotalSeconds;
        foreach(var threshold in options.Thresholds)
        {
            if(seconds>threshold||seconds<threshold-12)continue;
            var key=channel.Id+"|"+network?.Key+"|"+current.Stop.ToUnixTimeMilliseconds()+"|"+threshold;
            if(!_upNextShown.Add(key))continue;
            if(_upNextShown.Count>500)_upNextShown.Remove(_upNextShown.First());
            // The active block owns its presentation, including program overruns.
            var asset=network?.Asset ?? _branding.DefaultAsset;
            var logo=asset is not null?_bugImages.GetValueOrDefault(asset):null;
            _upNextView.Child=UpNextVisual.Create(options,next.DisplayTitle,$"{next.Start.LocalDateTime:h:mmtt}–{next.Stop.LocalDateTime:h:mmtt}",logo,_branding.Opacity);
            UpdateUpNextSize();
            _upNextView.Visibility=Visibility.Visible;_upNextLeaving=false;_upNextHide=DateTimeOffset.UtcNow.AddSeconds(15);
            var move=new TranslateTransform();_upNextView.RenderTransform=move;
            move.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(-_upNextView.Width-40,0,TimeSpan.FromMilliseconds(450)));
        }
    }
}
