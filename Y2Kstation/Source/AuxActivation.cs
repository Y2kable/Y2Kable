using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
namespace Y2Kstation {
public sealed class AuxActivation : IDisposable {
 readonly Window window;readonly Action activate;readonly IntPtr startupWindow;HwndSource source;IntPtr handle;
 readonly uint message=RegisterWindowMessage("Y2Kstation.Activate.v1");
 public AuxActivation(Window window,Action activate):this(window,activate,Environment.GetCommandLineArgs()){}
 public AuxActivation(Window window,Action activate,string[] args){
  this.window=window;this.activate=activate;startupWindow=ReadSourceWindow(args);
  if(startupWindow!=IntPtr.Zero)window.WindowStartupLocation=WindowStartupLocation.Manual;
  window.SourceInitialized+=Ready;
  // Reapply once after WPF completes startup placement, before interacting with Station.
  window.Loaded+=delegate{if(startupWindow!=IntPtr.Zero)PlaceOnSourceMonitor(window,startupWindow);};
  window.Closed+=delegate{Dispose();};
 }
 public static IntPtr ReadSourceWindow(string[] args){
  for(int i=0;i+1<args.Length;i++)if(args[i]=="--aux-window"){
   long value;if(Int64.TryParse(args[i+1],System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out value)&&value!=0){
    var candidate=new IntPtr(value);if(IsWindow(candidate))return candidate;
   }
  }
  return IntPtr.Zero;
 }
 void Ready(object sender,EventArgs args){handle=new WindowInteropHelper(window).Handle;source=HwndSource.FromHwnd(handle);source.AddHook(Hook);SetProp(handle,"Y2Kstation.Aux.v1",new IntPtr(0x59324131));if(startupWindow!=IntPtr.Zero)PlaceOnSourceMonitor(window,startupWindow);}
 IntPtr Hook(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled){if((uint)msg==message){handled=true;window.Dispatcher.BeginInvoke(new Action(delegate{PlaceOnSourceMonitor(window,w);activate();}),DispatcherPriority.Normal);return new IntPtr(1);}return IntPtr.Zero;}
 public static bool PlaceOnSourceMonitor(Window target,IntPtr sourceWindow){
  if(sourceWindow==IntPtr.Zero||!IsWindow(sourceWindow))return false;
  var monitor=MonitorFromWindow(sourceWindow,2);var info=new MonitorInfo{Size=Marshal.SizeOf(typeof(MonitorInfo))};
  if(!GetMonitorInfo(monitor,ref info))return false;
  var targetHandle=new WindowInteropHelper(target).Handle;if(targetHandle==IntPtr.Zero)return false;
  bool maximized=target.WindowState==WindowState.Maximized;
  // Native rectangles are physical screen pixels, including negative origins.
  // Avoid primary-screen DIP conversions on mixed-DPI/CRT arrangements.
  target.WindowState=WindowState.Normal;
  Box current;GetWindowRect(targetHandle,out current);
  var bounds=maximized?info.Monitor:info.Work;
  int width=maximized?bounds.Right-bounds.Left:Math.Min(Math.Max(1,current.Right-current.Left),bounds.Right-bounds.Left);
  int height=maximized?bounds.Bottom-bounds.Top:Math.Min(Math.Max(1,current.Bottom-current.Top),bounds.Bottom-bounds.Top);
  bool moved=SetWindowPos(targetHandle,IntPtr.Zero,bounds.Left+(bounds.Right-bounds.Left-width)/2,bounds.Top+(bounds.Bottom-bounds.Top-height)/2,width,height,0x14);
  if(maximized)target.WindowState=WindowState.Maximized;
  return moved;
 }
 public void Dispose(){if(source!=null){source.RemoveHook(Hook);source=null;}if(handle!=IntPtr.Zero)RemoveProp(handle,"Y2Kstation.Aux.v1");}
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterWindowMessage(string name);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool SetProp(IntPtr window,string name,IntPtr value);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr RemoveProp(IntPtr window,string name);
 [StructLayout(LayoutKind.Sequential)]struct Box{public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential)]struct MonitorInfo{public int Size;public Box Monitor,Work;public uint Flags;}
 [DllImport("user32.dll")]static extern bool IsWindow(IntPtr window);
 [DllImport("user32.dll")]static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
 [DllImport("user32.dll")]static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
 [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr window,out Box rect);
 [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
}}
