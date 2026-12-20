using System.IO;using System.Diagnostics;using System.Windows;using System.Windows.Controls;using System.Windows.Interop;using Microsoft.Win32;using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
 private int _auxInput=1,_discGeneration;private DiscPlaybackView? _discWindow;
 private void CycleInput(){if(!_auxActive){_auxInput=1;EnterAux();}else if(_auxInput==1){LeaveAux(false);_auxInput=2;EnterAux();}else if(_auxInput==2&&!Aux3Hidden){LeaveAux(false);_auxInput=3;EnterAux();}else{LeaveAux(true);_auxInput=1;}}
 private async void LaunchDisc(){var generation=++_discGeneration;CloseDisc();while(_auxOptions.Children.Count>2)_auxOptions.Children.RemoveAt(2);try{var options=LocalViewerOptions.Load(LocalOptionsPath);var drive=await Task.Run(()=>options.Resolve());if(!_auxActive||_auxInput!=2||generation!=_discGeneration)return;if(drive is null){_auxStatus.Text=options.OpticalPath is null?"NO OPTICAL DRIVE · choose one in Y2Ksettings (F9).":"DRIVE NOT FOUND · reconnect the selected drive or choose it again in Y2Ksettings.";return;}var kind=await Task.Run(()=>{var info=new DriveInfo(drive.Path);if(!info.IsReady)return "empty";if(Directory.Exists(Path.Combine(drive.Path,"VIDEO_TS")))return "dvd";if(Directory.EnumerateFiles(drive.Path,"*.cda").Any())return "cd";return "data";});if(!_auxActive||_auxInput!=2||generation!=_discGeneration)return;
 if(kind=="empty"){_auxStatus.Text="NO DISC · insert a disc, then choose Retry.";return;}
 if(kind=="data"){_auxStatus.Text="DATA / PC DISC · choose a program to open. Nothing runs automatically.";var b=new Button{Content="Choose disc program…",Padding=new(10),Margin=new(0,10,0,0)};b.Click+=(_,_)=>{var picker=new OpenFileDialog{InitialDirectory=drive.Path,Filter="Disc programs|*.exe;*.msi",CheckFileExists=true};if(picker.ShowDialog(this)!=true)return;if(!Path.GetFullPath(picker.FileName).StartsWith(drive.Path,StringComparison.OrdinalIgnoreCase))return;if(MessageBox.Show(this,"Run "+Path.GetFileName(picker.FileName)+" from this disc?","AUX 2",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;var p=Process.Start(new ProcessStartInfo(picker.FileName){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(picker.FileName)!});if(p is not null)_=PlaceDiscApp(p);_auxLaunched=true;};_auxOptions.Children.Add(b);return;}
 OpenDisc(drive.Path,kind=="cd");

 }catch(Exception ex){if(generation==_discGeneration)_auxStatus.Text="Disc unavailable: "+ex.Message;}}
 private void OpenDisc(string path,bool audio)
 {
  CloseDisc();
  var disc = _discWindow = new DiscPlaybackView(path,audio,_displayVolume,_volumeMuted);
  disc.SetCrop43(_aux2Crop43);
  VideoInputSurface.Children.Remove(VolumeOverlay);disc.AttachVolume(VolumeOverlay);
  disc.ReturnTv += () => { LeaveAux(true); ActivateForRemote(); };
  disc.InputNext += () => { CycleInput(); ActivateForRemote(); };
  disc.VolumeChanged += (volume,mute) => { _displayVolume=volume; _volumeMuted=mute; ApplyPlaybackAudioState(); ShowVolumeLevel(); };
  disc.OverlayReady += overlay => { _remoteMapperBridge?.TrackWindow(overlay); overlay.PreviewKeyDown += Window_KeyDown; };
  System.Windows.Controls.Panel.SetZIndex(disc,10);
  _auxOverlay.Children.Add(disc);
  _auxLaunched=true;ApplyFullscreenUiScale();
 }
 private void CloseDisc()
 {
  var disc=_discWindow;_discWindow=null;
  if(disc is null)return;
  if(disc.OverlayWindow is {} overlay)overlay.PreviewKeyDown-=Window_KeyDown;
  disc.DetachVolume(VolumeOverlay);VolumeOverlay.Visibility=Visibility.Collapsed;VideoInputSurface.Children.Add(VolumeOverlay);
  disc.Dispose();_auxOverlay.Children.Remove(disc);ApplyFullscreenUiScale();
 }
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]private struct DiscRect{public int Left,Top,Right,Bottom;}
 [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowRect")]private static extern bool DiscGetWindowRect(nint hwnd,out DiscRect rect);
 [System.Runtime.InteropServices.DllImport("user32.dll")]private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
 private void PlaceDiscWindow(nint handle){if(DiscGetWindowRect(new WindowInteropHelper(this).Handle,out var r))SetWindowPos(handle,0,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,0x14);}
 private async Task PlaceDiscApp(Process p){using(p)try{for(var i=0;i<40;i++){await Task.Delay(200);p.Refresh();if(p.HasExited)return;if(p.MainWindowHandle!=0){PlaceDiscWindow(p.MainWindowHandle);return;}}}catch{}}
}
