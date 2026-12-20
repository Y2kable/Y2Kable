using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Linq;

namespace Y2Kable.StreamSender;
public sealed record CaptureSource(string Mode,string Id,string Name,nint Handle,int Width,int Height) {
 public override string ToString()=>Name+(Handle==0?" (not currently available)":" · "+Width+"×"+Height);
}
public static class Sources {
 delegate bool WindowCallback(nint hwnd,nint state);
 delegate bool MonitorCallback(nint monitor,nint dc,nint rect,nint data);
 [DllImport("user32.dll")]static extern bool EnumWindows(WindowCallback callback,nint state);
 [DllImport("user32.dll")]static extern bool IsWindowVisible(nint hwnd);
 [DllImport("user32.dll")]static extern bool IsIconic(nint hwnd);
 [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(nint hwnd,StringBuilder text,int count);
 [DllImport("user32.dll")]static extern bool GetClientRect(nint hwnd,out Rect rect);
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct DisplayDevice{public int Size;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Id;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Key;}
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool EnumDisplayDevices(string? device,uint index,ref DisplayDevice info,uint flags);
 [DllImport("user32.dll")]static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorCallback callback,nint data);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
 [StructLayout(LayoutKind.Sequential)]struct Rect{public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct MonitorInfo{public int Size;public Rect Monitor,Work;public int Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;}
 public static CaptureSource[] List(string mode){var result=new List<CaptureSource>();if(mode=="Display"){
  EnumDisplayMonitors(0,0,(monitor,_,_,_)=>{var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};if(GetMonitorInfo(monitor,ref info)){var display=new DisplayDevice{Size=Marshal.SizeOf<DisplayDevice>()};bool identified=EnumDisplayDevices(info.Device,0,ref display,1)&&!string.IsNullOrWhiteSpace(display.Id);string id=identified?display.Id:info.Device;string label=(identified?display.Description+" · ":"")+info.Device+((info.Flags&1)!=0?" (Primary)":"");result.Add(new(mode,id,label,monitor,info.Monitor.Right-info.Monitor.Left,info.Monitor.Bottom-info.Monitor.Top));}return true;},0);
 }else{EnumWindows((hwnd,_)=>{try{if(!IsWindowVisible(hwnd)||IsIconic(hwnd))return true;GetWindowThreadProcessId(hwnd,out var pid);if(pid==(uint)Environment.ProcessId)return true;var title=new StringBuilder(512);GetWindowText(hwnd,title,512);if(title.Length==0||!GetClientRect(hwnd,out var r)||r.Right<64||r.Bottom<64)return true;using var process=Process.GetProcessById((int)pid);string? path=process.MainModule?.FileName;if(path is not null)result.Add(new("Application",path,title.ToString(),hwnd,r.Right,r.Bottom));}catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}catch(ArgumentException){}return true;},0);}return result.OrderBy(x=>x.Name).ToArray();}
 public static CaptureSource? Resolve(string mode,string id,string name){var matches=List(mode).Where(s=>string.Equals(s.Id,id,StringComparison.OrdinalIgnoreCase)).ToArray();return matches.FirstOrDefault(s=>s.Name==name)??(matches.Length==1?matches[0]:null);}
}
