using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Y2Kstation {
// Per-session mute only. Never change endpoint/master volume or another app's audio.
public sealed class SessionAudio : IDisposable {
 sealed class Saved {public Volume Volume;public object Control;public bool Muted;}
 readonly Dictionary<string,Saved> saved=new Dictionary<string,Saved>();
 static readonly Guid Context=new Guid("08359c39-a13c-43dd-b1a8-af475564b494");
 static void Check(int hr){Marshal.ThrowExceptionForHR(hr);}
 static void Release(object value){if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
 public void Mute(Func<uint,bool> owns){
  Devices devices=null;DeviceList list=null;
  try{devices=(Devices)new DeviceEnumerator();Check(devices.EnumAudioEndpoints(0,1,out list));uint count;Check(list.GetCount(out count));
   for(uint i=0;i<count;i++){Device device=null;object managerObject=null;Sessions sessions=null;
    try{Check(list.Item(i,out device));Guid iid=typeof(Manager).GUID;Check(device.Activate(ref iid,23,IntPtr.Zero,out managerObject));var manager=(Manager)managerObject;Check(manager.GetSessionEnumerator(out sessions));int length;Check(sessions.GetCount(out length));
     for(int j=0;j<length;j++){Control control=null;bool retained=false;
      try{Check(sessions.GetSession(j,out control));uint pid;if(control.GetProcessId(out pid)!=0||!owns(pid))continue;string key;Check(control.GetSessionInstanceIdentifier(out key));var volume=(Volume)control;
       if(!saved.ContainsKey(key)){bool muted;Check(volume.GetMute(out muted));saved.Add(key,new Saved{Control=control,Volume=volume,Muted=muted});retained=true;}
       Guid context=Context;Check(volume.SetMute(true,ref context));
      }finally{if(!retained)Release(control);}
     }
    }finally{Release(sessions);Release(managerObject);Release(device);}
   }
  }finally{Release(list);Release(devices);}
 }
 public void Restore(){foreach(var item in saved.Values){try{Guid context=Context;item.Volume.SetMute(item.Muted,ref context);}catch{}finally{Release(item.Control);}}saved.Clear();}
 public void Dispose(){Restore();}
 [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator {}
 [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface Devices {
  [PreserveSig]int EnumAudioEndpoints(int flow,uint state,out DeviceList devices);
 }
 [ComImport,Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface DeviceList {
  [PreserveSig]int GetCount(out uint count);[PreserveSig]int Item(uint index,out Device device);
 }
 [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface Device {
  [PreserveSig]int Activate(ref Guid iid,uint context,IntPtr parameters,[MarshalAs(UnmanagedType.IUnknown)]out object value);
 }
 [ComImport,Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface Manager {
  [PreserveSig]int GetAudioSessionControl(IntPtr guid,uint flags,out IntPtr control);
  [PreserveSig]int GetSimpleAudioVolume(IntPtr guid,uint flags,out IntPtr volume);
  [PreserveSig]int GetSessionEnumerator(out Sessions sessions);
 }
 [ComImport,Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface Sessions {
  [PreserveSig]int GetCount(out int count);[PreserveSig]int GetSession(int index,out Control control);
 }
 [ComImport,Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface Control {
  [PreserveSig]int GetState(out int state);
  [PreserveSig]int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)]out string name);
  [PreserveSig]int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)]string name,IntPtr context);
  [PreserveSig]int GetIconPath([MarshalAs(UnmanagedType.LPWStr)]out string path);
  [PreserveSig]int SetIconPath([MarshalAs(UnmanagedType.LPWStr)]string path,IntPtr context);
  [PreserveSig]int GetGroupingParam(out Guid guid);
  [PreserveSig]int SetGroupingParam(ref Guid guid,IntPtr context);
  [PreserveSig]int RegisterAudioSessionNotification(IntPtr client);
  [PreserveSig]int UnregisterAudioSessionNotification(IntPtr client);
  [PreserveSig]int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)]out string id);
  [PreserveSig]int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)]out string id);
  [PreserveSig]int GetProcessId(out uint pid);
  [PreserveSig]int IsSystemSoundsSession();
  [PreserveSig]int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)]bool optOut);
 }
 [ComImport,Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface Volume {
  [PreserveSig]int SetMasterVolume(float level,ref Guid context);
  [PreserveSig]int GetMasterVolume(out float level);
  [PreserveSig]int SetMute([MarshalAs(UnmanagedType.Bool)]bool mute,ref Guid context);
  [PreserveSig]int GetMute([MarshalAs(UnmanagedType.Bool)]out bool mute);
 }
}
}
