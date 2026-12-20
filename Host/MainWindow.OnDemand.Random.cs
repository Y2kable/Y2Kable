using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
namespace Y2Kable;
public partial class MainWindow {
    private OnDemandPlayMode _onDemandPlayMode;
    private OnDemandCatalogItem? _onDemandSeries;
    private IReadOnlyList<OnDemandCatalogItem> _randomEpisodePool=[];
    private bool _randomActionsFocused;
    private int _randomActionIndex;
    private void ResetRandomActions(){_randomActionsFocused=false;RandomActions.Visibility=Visibility.Collapsed;}
    private void ToggleRandomActionsFocus(){if(_onDemandView!=OnDemandView.Episodes)return;EndOnDemandSearchEditing();_randomActionsFocused=!_randomActionsFocused;UpdateRandomActions();ResetOnDemandInactivityTimer();}
    private void UpdateRandomActions(){
        RandomStartButton.IsEnabled=RandomEpisodesButton.IsEnabled=_onDemandSeries?.Children?.Any(e=>!e.OutOfRotation)==true;
        RandomStartButton.Background=RandomEpisodesButton.Background=(Brush)FindResource("RemoteSilverFaceBrush");
        foreach(var (button,index) in new[]{(RandomStartButton,0),(RandomEpisodesButton,1)}) {
            bool selected=_randomActionsFocused&&_randomActionIndex==index;
            button.BorderBrush=selected?(Brush)FindResource("GuideSelectionBrush"):new SolidColorBrush(Color.FromRgb(63,67,70));
            button.BorderThickness=new Thickness(selected?4:2);
        }
        RandomStartButton.Foreground=RandomEpisodesButton.Foreground=(Brush)FindResource("GunmetalBrush");
        RandomExplanation.Text=_randomActionIndex==0?"Pick a random episode, then continue in episode order. Your Resume Series placement is unaffected by this.":"Play a random episode, followed by another random episode. Your Resume Series placement is unaffected by this.";
    }
    private void StartRandomOnDemand(OnDemandPlayMode mode){
        if(_onDemandSeries?.Children is not {Count:>0} pool)return;
        _randomEpisodePool=pool.Where(e=>!e.OutOfRotation).ToArray();
        if(_randomEpisodePool.Count==0)return;
        StartOnDemandPlaybackCore(OnDemandRandom.Pick(_randomEpisodePool)!,0,mode);
    }
    private void RandomStart_Click(object sender,RoutedEventArgs e)=>StartRandomOnDemand(OnDemandPlayMode.RandomStart);
    private void RandomEpisodes_Click(object sender,RoutedEventArgs e)=>StartRandomOnDemand(OnDemandPlayMode.RandomEpisodes);
    private void RandomStart_Enter(object sender,MouseEventArgs e){if(_mouseRemoteEnabled)return;_randomActionsFocused=true;_randomActionIndex=0;UpdateRandomActions();ResetOnDemandInactivityTimer();}
    private void RandomEpisodes_Enter(object sender,MouseEventArgs e){if(_mouseRemoteEnabled)return;_randomActionsFocused=true;_randomActionIndex=1;UpdateRandomActions();ResetOnDemandInactivityTimer();}
}
public enum OnDemandPlayMode { Normal,RandomStart,RandomEpisodes }
public static class OnDemandRandom {
    public static OnDemandCatalogItem? Pick(IReadOnlyList<OnDemandCatalogItem> items,string? previous=null){
        var choices=items.Where(i=>!string.Equals(i.Path,previous,StringComparison.OrdinalIgnoreCase)).ToArray();
        return choices.Length>0?choices[Random.Shared.Next(choices.Length)]:items.FirstOrDefault();
    }
    public static OnDemandCatalogItem? Next(IReadOnlyList<OnDemandCatalogItem> items,OnDemandCatalogItem current,OnDemandPlayMode mode){
        if(mode==OnDemandPlayMode.RandomEpisodes)return Pick(items,current.Path);
        for(int i=0;i<items.Count-1;i++)if(items[i].Path.Equals(current.Path,StringComparison.OrdinalIgnoreCase))return items[i+1];
        return null;
    }
}
