using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace Y2Kstation {
// Handles, rather than names, identify the exact processes started by this session.
// Windows 11 state-change handles automatically release our suspension if Station exits.
public sealed class SessionProcess : IDisposable {
 public readonly uint Id; public readonly long Created; public IntPtr Handle {get;private set;}
 IntPtr pause;
 public bool Alive {get{return Handle!=IntPtr.Zero&&Launcher.WaitForSingleObject(Handle,0)==258;}}
 public bool Paused {get{return pause!=IntPtr.Zero;}}
 public long ExitedAt {get{long created,exit,kernel,user;return Native.GetProcessTimes(Handle,out created,out exit,out kernel,out user)?exit:0;}}
 public SessionProcess(uint id){
  Id=id;Handle=Native.OpenProcess(0x101A01,false,id);
  if(Handle==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
  long exit,kernel,user,created;if(!Native.GetProcessTimes(Handle,out created,out exit,out kernel,out user)){Dispose();throw new Win32Exception();}Created=created;
 }
 public void Pause(){
  if(Paused||!Alive)return;IntPtr state;
  int result=Native.NtCreateProcessStateChange(out state,1,IntPtr.Zero,Handle,0);
  if(result<0)throw new InvalidOperationException("Windows could not prepare the game for background pause ("+result.ToString("X8")+").");
  result=Native.NtChangeProcessState(state,Handle,0,IntPtr.Zero,UIntPtr.Zero,0);
  if(result<0){Launcher.CloseHandle(state);throw new InvalidOperationException("Windows could not pause the game ("+result.ToString("X8")+").");}pause=state;
 }
 public void Resume(){if(pause==IntPtr.Zero)return;Launcher.CloseHandle(pause);pause=IntPtr.Zero;}
 public void Terminate(){if(Alive&&!Native.TerminateProcess(Handle,0)&&Alive)throw new Win32Exception(Marshal.GetLastWin32Error());}
 public void Dispose(){Resume();if(Handle!=IntPtr.Zero){Launcher.CloseHandle(Handle);Handle=IntPtr.Zero;}}
}
public sealed class SessionProcesses : IDisposable {
 readonly List<SessionProcess> processes=new List<SessionProcess>();
 public IEnumerable<SessionProcess> Items {get{return processes;}}
 public bool Alive {get{return processes.Any(p=>p.Alive);}}
 public bool Contains(uint pid){return processes.Any(p=>p.Id==pid&&p.Alive);}
 public void Attach(IntPtr handle,long earliest){if(handle==IntPtr.Zero)throw new InvalidOperationException("This launcher did not return a new process to control.");uint pid=Native.GetProcessId(handle);if(pid==(uint)Process.GetCurrentProcess().Id)throw new InvalidOperationException("Station cannot control itself as a game.");var item=new SessionProcess(pid);if(item.Created<earliest){item.Dispose();throw new InvalidOperationException("The emulator reused an already running process; it will be left alone.");}processes.Add(item);Discover();}
 public void Discover(){
  var entries=Native.ProcessList();bool added;
  do{added=false;foreach(var entry in entries){if(processes.Any(p=>p.Id==entry.Id&&p.Alive))continue;
   var parent=processes.FirstOrDefault(p=>p.Id==entry.Parent);if(parent==null)continue;
   // A short-lived launcher can exit before its child is discovered. The original
   // parent's handle pins its identity; creation/exit times exclude PID reuse.
   long end=parent.Alive?Int64.MaxValue:parent.ExitedAt;if(end==0)continue;
   try{var child=new SessionProcess(entry.Id);if(child.Created<parent.Created||child.Created>end){child.Dispose();continue;}processes.Add(child);added=true;}catch{}
  }}while(added);
 }
 public void Pause(){foreach(var p in processes)p.Pause();}
 public void Resume(){foreach(var p in processes)p.Resume();}
 public void CloseQuietly(){foreach(var w in Native.Windows())if(Contains(Native.WindowProcess(w))){Native.ShowWindowAsync(w,0);Native.PostMessage(w,0x10,IntPtr.Zero,IntPtr.Zero);}Resume();}
 public void HideWindows(){foreach(var w in Native.Windows())if(Contains(Native.WindowProcess(w)))Native.ShowWindowAsync(w,0);}
 public void Terminate(){Exception failure=null;foreach(var p in processes.AsEnumerable().Reverse())try{p.Terminate();}catch(Exception e){failure=e;}if(failure!=null)throw failure;}
 public void Activate(){Resume();var w=Native.Windows().FirstOrDefault(h=>Contains(Native.WindowProcess(h))&&Native.IsWindowVisible(h));if(w!=IntPtr.Zero){Native.ShowWindowAsync(w,9);Native.SetForegroundWindow(w);}}
 public void Dispose(){foreach(var p in processes)p.Dispose();processes.Clear();}
}
public static class Native {
 [DllImport("kernel32.dll",SetLastError=true)] public static extern IntPtr OpenProcess(uint access,bool inherit,uint id);
 [DllImport("kernel32.dll")] public static extern uint GetProcessId(IntPtr handle);
 [DllImport("kernel32.dll")] public static extern bool GetProcessTimes(IntPtr handle,out long created,out long exit,out long kernel,out long user);
 [DllImport("kernel32.dll",SetLastError=true)] public static extern bool TerminateProcess(IntPtr handle,uint code);
 [DllImport("ntdll.dll")] public static extern int NtCreateProcessStateChange(out IntPtr state,uint access,IntPtr attributes,IntPtr process,uint reserved);
 [DllImport("ntdll.dll")] public static extern int NtChangeProcessState(IntPtr state,IntPtr process,int change,IntPtr extra,UIntPtr length,uint reserved);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
 [DllImport("user32.dll")] static extern IntPtr HungWindowFromGhostWindow(IntPtr ghost);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
 [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr window,int command);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window,uint message,IntPtr w,IntPtr l);
 delegate bool EnumWindow(IntPtr window,IntPtr data);
 [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindow callback,IntPtr data);
 public static List<IntPtr> Windows(){var result=new List<IntPtr>();EnumWindows((w,d)=>{result.Add(w);return true;},IntPtr.Zero);return result;}
 public static uint WindowProcess(IntPtr window){uint pid;GetWindowThreadProcessId(window,out pid);return pid;}
 public static uint ForegroundProcess(){var w=GetForegroundWindow();try{var original=HungWindowFromGhostWindow(w);if(original!=IntPtr.Zero)w=original;}catch(EntryPointNotFoundException){}return WindowProcess(w);}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Entry {public uint Size,Usage,Id;public UIntPtr Heap;public uint Module,Threads,Parent;public int Priority;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;}
 public struct ParentEntry {public uint Id,Parent;}
 [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32First(IntPtr snapshot,ref Entry entry);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32Next(IntPtr snapshot,ref Entry entry);
 public static List<ParentEntry> ProcessList(){var result=new List<ParentEntry>();var snapshot=CreateToolhelp32Snapshot(2,0);if(snapshot==new IntPtr(-1))return result;try{var e=new Entry{Size=(uint)Marshal.SizeOf(typeof(Entry))};if(Process32First(snapshot,ref e))do{result.Add(new ParentEntry{Id=e.Id,Parent=e.Parent});}while(Process32Next(snapshot,ref e));}finally{Launcher.CloseHandle(snapshot);}return result;}
}
}
