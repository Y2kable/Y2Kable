using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Y2Kstation {
// Capture Station's monitor BEFORE the emulator can take foreground focus.
public sealed class LaunchMonitor {
 public string Device;public Rectangle Bounds;
 public static LaunchMonitor Capture(IntPtr window){using(new PhysicalPixels()){return Read(MonitorFromWindow(window,2));}}
 public static LaunchMonitor[] All(){using(new PhysicalPixels()){var list=new List<LaunchMonitor>();EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,(h,d,r,l)=>{var m=Read(h);if(m!=null)list.Add(m);return true;},IntPtr.Zero);return list.ToArray();}}
 public LaunchMonitor Refresh(){foreach(var monitor in All())if(monitor.Device==Device)return monitor;return null;}
 static LaunchMonitor Read(IntPtr handle){var info=new Info{Size=Marshal.SizeOf(typeof(Info))};if(handle==IntPtr.Zero||!GetMonitorInfo(handle,ref info))return null;return new LaunchMonitor{Device=info.Device,Bounds=Rectangle.FromLTRB(info.Monitor.Left,info.Monitor.Top,info.Monitor.Right,info.Monitor.Bottom)};}
 [StructLayout(LayoutKind.Sequential)]public struct Rect {public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct Info {public int Size;public Rect Monitor,Work;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;}
 delegate bool Enumerate(IntPtr monitor,IntPtr dc,IntPtr rect,IntPtr data);
 [DllImport("user32.dll")]static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,Enumerate callback,IntPtr data);
 [DllImport("user32.dll")]static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetMonitorInfo(IntPtr monitor,ref Info info);
}
// Keep all interop coordinates physical even when Station is on a different-DPI monitor.
sealed class PhysicalPixels:IDisposable {
 readonly IntPtr previous;
 public PhysicalPixels(){previous=SetThreadDpiAwarenessContext(new IntPtr(-4));}
 public void Dispose(){if(previous!=IntPtr.Zero)SetThreadDpiAwarenessContext(previous);}
 [DllImport("user32.dll")]static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
public sealed class LaunchDisplay {
 readonly LaunchMonitor target;readonly Func<uint,bool> owns;readonly Action<string> report;
 readonly Stopwatch clock=Stopwatch.StartNew();readonly Dictionary<IntPtr,double> retries=new Dictionary<IntPtr,double>();
 readonly Dictionary<IntPtr,double> settled=new Dictionary<IntPtr,double>();bool stopped;
 public LaunchDisplay(LaunchMonitor monitor,Func<uint,bool> owned,Action<string> log){target=monitor;owns=owned;report=log;}
 public static bool Fullscreen(Rectangle window,Rectangle screen,long style){return (style&0xC40000)==0&&window.Width>=screen.Width*.9&&window.Height>=screen.Height*.9;}
 public static Rectangle Destination(Rectangle window,Rectangle target,bool fullscreen){
  if(fullscreen)return target;
  int width=Math.Min(window.Width,target.Width),height=Math.Min(window.Height,target.Height);
  return new Rectangle(target.Left+(target.Width-width)/2,target.Top+(target.Height-height)/2,width,height);
 }
 public void Stop(){stopped=true;}
 public void Pulse(){
  if(stopped||target==null||clock.Elapsed.TotalSeconds>15)return;
  var current=target.Refresh();if(current==null){stopped=true;report("Launch display disconnected; leaving emulator window placement to Windows.");return;}
  using(new PhysicalPixels())foreach(var window in Native.Windows()){
   if(!owns(Native.WindowProcess(window))||!Native.IsWindowVisible(window)||IsIconic(window))continue;
   long style=GetWindowLongPtr(window,-16).ToInt64(),extended=GetWindowLongPtr(window,-20).ToInt64();
   if((style&0x40000000)!=0||(extended&0x80)!=0)continue;
   var name=new StringBuilder(128);GetClassName(window,name,name.Capacity);if(name.ToString()=="#32770")continue;
   LaunchMonitor.Rect r;if(!GetWindowRect(window,out r))continue;var bounds=Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
   if(bounds.Width<200||bounds.Height<150)continue;
   var source=LaunchMonitor.Capture(window);if(source==null)continue;
   bool full=Fullscreen(bounds,source.Bounds,style);
   if(GetWindow(window,4)!=IntPtr.Zero&&!full)continue; // Do not reposition owned prompts.
   double now=clock.Elapsed.TotalSeconds,since;
   if(settled.TryGetValue(window,out since)&&now-since>2)continue; // Respect later user moves.
   var desired=Destination(bounds,current.Bounds,full);
   bool placed=source.Device==current.Device&&(!full||Near(bounds,desired));
   if(placed){if(!settled.ContainsKey(window)&&full)settled[window]=now;continue;}
   settled.Remove(window);double last;if(retries.TryGetValue(window,out last)&&now-last<.25)continue;
   retries[window]=now;
   // ASYNCWINDOWPOS avoids waiting for a paused or busy emulator. No activation,
   // z-order change, synthetic keypress, display-mode change or permanent config edit.
   if(!SetWindowPos(window,IntPtr.Zero,desired.X,desired.Y,desired.Width,desired.Height,0x4000|0x10|0x4|0x200))report("Could not place game on "+current.Device+": Windows error "+Marshal.GetLastWin32Error()+".");
   else report("Placed launched game window on "+current.Device+" ("+desired.Width+"x"+desired.Height+").");
  }
 }
 static bool Near(Rectangle a,Rectangle b){return Math.Abs(a.Left-b.Left)<=2&&Math.Abs(a.Top-b.Top)<=2&&Math.Abs(a.Width-b.Width)<=2&&Math.Abs(a.Height-b.Height)<=2;}
 [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr window,out LaunchMonitor.Rect rect);
 [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
 [DllImport("user32.dll")]static extern IntPtr GetWindow(IntPtr window,uint command);
 [DllImport("user32.dll")]static extern bool IsIconic(IntPtr window);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr window,StringBuilder name,int count);
 [DllImport("user32.dll",SetLastError=true)]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
}
}
