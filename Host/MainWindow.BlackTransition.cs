using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Y2Kable;
public partial class MainWindow
{
    private Border? _blackTransition;
    private DispatcherTimer? _blackTransitionTimer;
    private long _blackTransitionGeneration;
    private bool _blackTransitionOpened;
    private void BeginBlackTransition()
    {
        if(_blackTransition is null) {
            // Inside VideoView's overlay window, above the native decoder surface
            // but below guide/info/transport. Does not hide or recreate the decoder.
            _blackTransition=new Border {Background=Brushes.Black,IsHitTestVisible=false};
            VideoInputSurface.Children.Insert(0,_blackTransition);
            _blackTransitionTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(50)};
            _blackTransitionTimer.Tick+=(_,_)=> {
                if(_channelDirectoryClosed||_residentHidden) {EndBlackTransition();return;}
                if(!_blackTransitionOpened || _streamChanging || _blackTransitionGeneration!=_playbackGeneration)return;
                using var media=_player.Media;
                if(media is not null && media.Statistics.DisplayedPictures>0)EndBlackTransition();
                else if(_music is not null)EndBlackTransition();
            };
            Closed+=(_,_)=>_blackTransitionTimer.Stop();
        }
        _blackTransitionGeneration=_playbackGeneration;
        _blackTransitionOpened=false;
        _blackTransition.Visibility=Visibility.Visible;
        _blackTransitionTimer!.Start();
    }
    private void EndBlackTransition()
    {
        _blackTransitionTimer?.Stop();
        if(_blackTransition is not null)_blackTransition.Visibility=Visibility.Collapsed;
    }
}
