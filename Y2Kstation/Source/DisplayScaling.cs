using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Y2Kstation {
public static class DisplayScaling {
 // Super resolutions deliberately use narrow pixels. Ordinary ultrawide
 // desktop modes must not be mistaken for these low-line-count CRT modes.
 public static double PixelStretch(int width,int height,string mode){
  if(mode=="standard"||width<1280||height<180||height>600||width/(double)height<3)return 1;
  double aspect=mode=="crt-wide"?16.0/9:4.0/3;
  return width/(height*aspect);
 }
 public static Transform ContentTransform(Size client,double pixelStretch){
  if(pixelStretch<=1||client.Width<=0||client.Height<=0)return Transform.Identity;
  // Keep the setup menu in a usable logical coordinate space too. WPF's
  // inverse transform handles mouse positions, popups and hit-testing.
  double scale=Math.Min(1,Math.Min(client.Width/pixelStretch/640,client.Height/480));
  return new ScaleTransform(pixelStretch*scale,scale);
 }
}

// Read the mode of this window's monitor, never the primary monitor by default.
// The application follows external mode changes; it never sets a display mode.
public sealed class DisplayWatcher : IDisposable {
 readonly Window window;readonly MainWindow settings;readonly FrameworkElement content;readonly DispatcherTimer settle;
 readonly double normalWidth,normalHeight,normalMinWidth,normalMinHeight;double dialogScale=1;
 HwndSource source;bool disposed;double stretch=1;WindowState beforeCrt;bool wasCrt;
 public bool Corrected {get{return stretch>1;}}
 public DisplayWatcher(MainWindow owner,FrameworkElement root):this(owner,owner,root){}
 DisplayWatcher(Window target,MainWindow owner,FrameworkElement root){
  window=target;settings=owner;content=root;
  normalWidth=window.Width;normalHeight=window.Height;normalMinWidth=window.MinWidth;normalMinHeight=window.MinHeight;
  settle=new DispatcherTimer(DispatcherPriority.Loaded,window.Dispatcher){Interval=TimeSpan.FromMilliseconds(120)};
  settle.Tick+=delegate{settle.Stop();Refresh();};
  window.SourceInitialized+=SourceReady;window.LocationChanged+=Changed;window.SizeChanged+=SizeChanged;window.Activated+=Changed;
  window.Closed+=delegate{Dispose();};
  if(new WindowInteropHelper(window).Handle!=IntPtr.Zero)Connect();
 }
 static readonly DependencyProperty Watched=DependencyProperty.RegisterAttached("Watched",typeof(bool),typeof(DisplayWatcher),new PropertyMetadata(false));
 public static void WatchDialogs(){
  EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){
   var dialog=sender as Window;if(dialog==null||dialog is MainWindow||(bool)dialog.GetValue(Watched))return;
   Window parent=dialog.Owner;while(parent!=null&&!(parent is MainWindow))parent=parent.Owner;
   var owner=parent as MainWindow;var root=dialog.Content as FrameworkElement;if(owner==null||root==null)return;
   dialog.SetValue(Watched,true);
   if(!(dialog is MappingWindow))Y2Kable.Layout.LowResolutionWindows.Attach(dialog,Math.Max(360,Math.Min(1000,Double.IsNaN(dialog.Width)?600:dialog.Width)-32),Math.Max(240,Math.Min(740,Double.IsNaN(dialog.Height)?480:dialog.Height)-40));
   new DisplayWatcher(dialog,owner,root);
  }));
 }
 void SourceReady(object sender,EventArgs e){Connect();}
 void Connect(){source=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);if(source!=null)source.AddHook(Message);Queue();}
 void Changed(object sender,EventArgs e){Queue();}
 void SizeChanged(object sender,SizeChangedEventArgs e){Apply();Queue();}
 void Queue(){if(disposed||settle.IsEnabled)return;settle.Start();}
 IntPtr Message(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled){
  if(msg==0x7E||msg==0x2E0||msg==0x1A)Queue(); // display, DPI, work-area changes
  return IntPtr.Zero;
 }
 public void Refresh(){
  if(disposed)return;
  var handle=new WindowInteropHelper(window).Handle;if(handle==IntPtr.Zero)return;
  var info=new MonitorInfo{Size=Marshal.SizeOf(typeof(MonitorInfo))};
  if(!GetMonitorInfo(MonitorFromWindow(handle,2),ref info))return;
  var mode=new DevMode{Size=(ushort)Marshal.SizeOf(typeof(DevMode))};
  if(!EnumDisplaySettings(info.Device,-1,ref mode))return;
  stretch=DisplayScaling.PixelStretch((int)mode.Width,(int)mode.Height,settings.Store.Data.DisplayMode);
  bool crt=Corrected;
  if(window==settings){
   bool low=mode.Height<=300;if(settings.Surface.LowResolution!=low){settings.Surface.LowResolution=low;settings.Surface.InvalidateVisual();}
   if(crt&&!wasCrt){beforeCrt=window.WindowState;window.MinWidth=0;window.MinHeight=0;}
   if(crt&&window.WindowState!=WindowState.Minimized)window.WindowState=WindowState.Maximized;
   if(!crt&&wasCrt&&!settings.Full){window.WindowState=beforeCrt;window.MinWidth=800;window.MinHeight=530;}
  }else if(crt){
   var device=source.CompositionTarget.TransformFromDevice;
   double workWidth=(info.Work.Right-info.Work.Left)*device.M11,workHeight=(info.Work.Bottom-info.Work.Top)*device.M22;
   double designWidth=Double.IsNaN(normalWidth)?640:normalWidth,designHeight=Double.IsNaN(normalHeight)?480:normalHeight;
   dialogScale=Math.Min(1,Math.Min(workWidth*.94/(designWidth*stretch),Math.Max(80,workHeight-48)/designHeight));
   window.MinWidth=0;window.MinHeight=0;window.MaxHeight=workHeight;window.Width=designWidth*stretch*dialogScale;window.Height=Math.Min(workHeight,designHeight*dialogScale+32);
   if(!wasCrt){window.Left=info.Work.Left*device.M11+(workWidth-window.Width)/2;window.Top=info.Work.Top*device.M22+(workHeight-window.Height)/2;}
  }else if(wasCrt){window.MaxHeight=(info.Work.Bottom-info.Work.Top)*source.CompositionTarget.TransformFromDevice.M22;window.MinWidth=normalMinWidth;window.MinHeight=normalMinHeight;window.Width=normalWidth;window.Height=normalHeight;dialogScale=1;}
  if(!crt)Y2Kable.Layout.LowResolutionWindows.Constrain(window,Y2Kable.Layout.LowResolutionWindows.WorkingArea(window));
  wasCrt=crt;Apply();
 }
 void Apply(){
  var size=new Size(Math.Max(0,window.ActualWidth),Math.Max(0,window.ActualHeight));
  // Client dimensions exclude chrome; the content's parent is WPF's client presenter.
  var parent=VisualTreeHelper.GetParent(content) as FrameworkElement;
  if(parent!=null&&parent.ActualWidth>0&&parent.ActualHeight>0)size=new Size(parent.ActualWidth,parent.ActualHeight);
  Transform transform=window==settings?DisplayScaling.ContentTransform(size,stretch):Corrected?new ScaleTransform(stretch*dialogScale,dialogScale):Transform.Identity;
  if(content.LayoutTransform.Value==transform.Value)return;
  content.LayoutTransform=transform;
  TextOptions.SetTextRenderingMode(content,Corrected?TextRenderingMode.Grayscale:TextRenderingMode.Auto);
  content.InvalidateMeasure();
 }
 public void Dispose(){if(disposed)return;disposed=true;settle.Stop();if(source!=null)source.RemoveHook(Message);window.SourceInitialized-=SourceReady;window.LocationChanged-=Changed;window.SizeChanged-=SizeChanged;window.Activated-=Changed;}
 [StructLayout(LayoutKind.Sequential)] struct Box {public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct MonitorInfo {public int Size;public Box Monitor,Work;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct DevMode {
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;
  public ushort SpecVersion,DriverVersion,Size,DriverExtra;public uint Fields;
  public int X,Y;public uint Orientation,FixedOutput;public short Color,Duplex,YResolution,TTOption,Collate;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Form;
  public ushort LogPixels;public uint Bits,Width,Height,Flags,Frequency,IcmMethod,IcmIntent,Media,Dither,Reserved1,Reserved2,PanningWidth,PanningHeight;
 }
 [DllImport("user32.dll")]static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool EnumDisplaySettings(string device,int index,ref DevMode mode);
}
}
