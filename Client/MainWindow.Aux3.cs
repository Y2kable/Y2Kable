using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
namespace Y2Kable;
public partial class MainWindow {
 private Aux3View? _aux3View;
 private bool _aux2Crop43;
 private void ToggleAuxCrop(){if(_auxInput==2){_aux2Crop43=!_aux2Crop43;_discWindow?.SetCrop43(_aux2Crop43);ShowPlaybackNotice(_aux2Crop43?"Manual 4:3":"Original size");}}
 private bool Aux3Hidden=>Aux3Runtime.Get(Path.GetDirectoryName(ScreenFitOptionsPath)!).IsHidden;
 private void EnforceAux3KidMode(){if(Aux3Hidden&&_auxActive&&_auxInput==3){LeaveAux(true);_auxInput=1;}}
 private void Aux3AvailabilityChanged(){if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(EnforceAux3KidMode);}

 private void OpenAux3(){CloseAux3();var view=_aux3View=new(Aux3Runtime.Get(Path.GetDirectoryName(ScreenFitOptionsPath)!));Panel.SetZIndex(view,20);_auxOverlay.Children.Add(view);view.Fit(_screenFit,_isFullscreen);view.SetVolume(_displayVolume,_volumeMuted);}
 private void CloseAux3(){if(_aux3View is not {} view)return;_aux3View=null;view.Dispose();_auxOverlay.Children.Remove(view);}
 private bool HandleAux3Key(Key key,bool repeat){
  switch(key){
   case Key.C:return true;
   case Key.Escape:case Key.F11:if(!repeat){ToggleFullscreen();_auxPreviousTopmost=Topmost;_aux3View?.Fit(_screenFit,_isFullscreen);}return true;
   case Key.VolumeUp:case Key.Add:case Key.OemPlus:ChangeVolume(1);return true;
   case Key.VolumeDown:case Key.Subtract:case Key.OemMinus:ChangeVolume(-1);return true;
   case Key.M:case Key.VolumeMute:if(!repeat)ToggleVolumeMute();return true;
   case Key.W:case Key.S:case Key.G:case Key.Back:case Key.L:return false;
   default:return true;
  }
 }
}
