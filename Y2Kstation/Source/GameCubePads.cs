using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Y2Kstation {
// Direct adapter mode is WinUSB, not a Windows/SDL joystick. Protocol facts:
// dolphin-emu/dolphin Source/Core/InputCommon/GCAdapter.cpp (37-byte 0x21 reports).
// This independent Windows transport does not replace drivers or edit Dolphin.
public static class GameCubePads {
 static readonly object io=new object(),state=new object();
 static readonly AutoResetEvent wake=new AutoResetEvent(false);
 static readonly List<GameCubeUsb> devices=new List<GameCubeUsb>();
 static List<Tuple<string,byte[]>> reports=new List<Tuple<string,byte[]>>();
 static Thread worker;static volatile bool enabled,stopped,ready;static DateTime scanAt;
 static readonly uint processId=(uint)Process.GetCurrentProcess().Id; public static bool Foreground {get{return Native.ForegroundProcess()==processId;}} public static string Error="";
 public static bool InventoryReady {get{return !enabled||ready;}}
 public static bool IsPad(PadState pad){return pad!=null&&pad.Device.StartsWith("gcusb:");}
 public static PadLayout Layout(PadState pad){return new PadLayout{Device=pad==null?"auto":pad.Device,DeviceName=pad==null?"":pad.Name,DevicePath=pad==null?"":pad.Path,DeviceGuid=pad==null?"":pad.Guid,Up="up",Down="down",Select="gb0",Back="gb1",Start="gb6"};}
 public static void SetEnabled(bool value){
  if(stopped||enabled==value)return;
  enabled=value;
  if(!value){lock(io){CloseDevices();}return;}
  ready=false;scanAt=DateTime.MinValue;
  if(worker==null){worker=new Thread(Loop){IsBackground=true,Name="Station GameCube adapter"};worker.Start();}
  wake.Set();
 }
 public static void Close(){enabled=false;stopped=true;wake.Set();lock(io){CloseDevices();}if(worker!=null)worker.Join(500);}
 static void CloseDevices(){foreach(var d in devices)d.Dispose();devices.Clear();lock(state)reports.Clear();ready=false;}
 static void Loop(){
  while(!stopped){
   if(!enabled){wake.WaitOne(250);continue;}
   try{lock(io){
    if(!enabled||stopped)continue;
    if(DateTime.UtcNow>=scanAt){
     scanAt=DateTime.UtcNow.AddSeconds(1);Error="";
     // Dolphin owns the adapter even in its controller settings. Never compete.
     var processes=Process.GetProcessesByName("Dolphin");bool dolphin=processes.Length>0;foreach(var process in processes)process.Dispose();
     if(dolphin){CloseDevices();Error="Dolphin is using the GameCube adapter. Close Dolphin to use it in Station.";scanAt=DateTime.UtcNow.AddSeconds(1);ready=true;}
     else {var paths=GameCubeUsb.Paths();foreach(string path in paths)if(!devices.Any(d=>d.Path==path))try{devices.Add(new GameCubeUsb(path));}catch(Exception e){Error="GameCube adapter: "+e.Message;}
      foreach(var d in devices.Where(d=>!paths.Contains(d.Path)).ToArray()){d.Dispose();devices.Remove(d);}ready=true;}
    }
    var snapshot=new List<Tuple<string,byte[]>>();
    foreach(var d in devices.ToArray())try{byte[] packet=d.Read();if(packet!=null)snapshot.Add(Tuple.Create(d.Path,packet));}catch(Exception e){d.Dispose();devices.Remove(d);Error="GameCube adapter disconnected or unavailable: "+e.Message;}
    lock(state)reports=snapshot;
   }}catch(Exception e){Error="GameCube adapter: "+e.Message;lock(io)CloseDevices();scanAt=DateTime.UtcNow.AddSeconds(1);}
   wake.WaitOne(enabled?4:250);
  }
 }
 public static List<PadState> Read(int deadzone){
  lock(state){var result=new List<PadState>();foreach(var report in reports)result.AddRange(Decode(report.Item1,report.Item2,deadzone));return result;}
 }
 public static List<PadState> Decode(string path,byte[] packet,int deadzone){
  var result=new List<PadState>();if(packet==null||packet.Length!=37||packet[0]!=0x21)return result;
  string key;using(var sha=System.Security.Cryptography.SHA256.Create())key=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant()))).Replace("-","").Substring(0,24);
  for(int port=0;port<4;port++){
   int offset=1+port*9;if((packet[offset]&0x30)==0)continue;
   var pad=new PadState{Device="gcusb:"+key+":"+(port+1),Name="GameCube USB adapter",Path=path+"#port="+(port+1),Guid="gcusb-057e-0337",AdapterKey="gcusb:"+key,AdapterSlot=port+1,AdapterPort=port+1,AdapterPorts=4,Standard=true};
   int buttons=packet[offset+1]|(packet[offset+2]<<8);
   // Wire A B X Y left right down up Start Z R L -> Station standard tokens.
   int[] standard={0,1,2,3,13,14,12,11,6,15,10,9};
   for(int bit=0;bit<standard.Length;bit++)if((buttons&(1<<bit))!=0)pad.Held.Add("gb"+standard[bit]);
   int threshold=Math.Max(10,Math.Min(80,deadzone))*32767/100;
   for(int axis=0;axis<4;axis++){int value=(packet[offset+3+axis]-128)*256;if(axis%2==1)value=-value;short v=(short)Math.Max(-32767,Math.Min(32767,value));pad.Axes["ga"+axis]=v;if(Math.Abs((int)v)>=threshold)pad.Held.Add("ga"+axis+(v<0?"-":"+"));}
   if(pad.Held.Contains("gb11")||pad.Held.Contains("ga1-"))pad.Held.Add("up");
   if(pad.Held.Contains("gb12")||pad.Held.Contains("ga1+"))pad.Held.Add("down");
   result.Add(pad);
  }
  return result;
 }
}
public sealed class GameCubeUsb:IDisposable {
 public readonly string Path;SafeFileHandle file;IntPtr usb;byte input,output;byte[] last;DateTime lastAt;
 public GameCubeUsb(string path){
  Path=path;
  try{
   file=CreateFile(path,0xC0000000,3,IntPtr.Zero,3,0x40000000,IntPtr.Zero);if(file.IsInvalid)throw new Win32Exception();
   if(!WinUsb_Initialize(file,out usb))throw new Win32Exception();
   for(byte n=0;n<16;n++){Pipe p;if(!WinUsb_QueryPipe(usb,0,n,out p))break;if(p.Type!=3)continue;if((p.Id&0x80)!=0)input=p.Id;else output=p.Id;}
   if(input==0||output==0)throw new InvalidOperationException("Expected adapter endpoints are missing.");
   uint timeout=25;if(!WinUsb_SetPipePolicy(usb,input,3,4,ref timeout))throw new Win32Exception();
   timeout=100;if(!WinUsb_SetPipePolicy(usb,output,3,4,ref timeout))throw new Win32Exception();
   uint written;if(!WinUsb_WritePipe(usb,output,new byte[]{0x13},1,out written,IntPtr.Zero)||written!=1)throw new Win32Exception();
  }catch{Dispose();throw;}
 }
 public byte[] Read(){
  byte[] packet=new byte[37];uint size;
  if(!WinUsb_ReadPipe(usb,input,packet,37,out size,IntPtr.Zero)){int error=Marshal.GetLastWin32Error();if(error!=121)throw new Win32Exception(error);return (DateTime.UtcNow-lastAt).TotalMilliseconds<150?last:null;}
  if(size!=37||packet[0]!=0x21){last=null;return null;}last=packet;lastAt=DateTime.UtcNow;return packet;
 }
 public void Dispose(){if(usb!=IntPtr.Zero){WinUsb_Free(usb);usb=IntPtr.Zero;}if(file!=null){file.Dispose();file=null;}last=null;}
 public static List<string> Paths(){
  var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  using(var model=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\VID_057E&PID_0337")){
   if(model==null)return found.ToList();
   foreach(string instance in model.GetSubKeyNames())using(var node=model.OpenSubKey(instance)){
    if(!String.Equals(Convert.ToString(node.GetValue("Service")),"WinUSB",StringComparison.OrdinalIgnoreCase))continue;
    using(var parameters=node.OpenSubKey("Device Parameters")){
     object value=parameters==null?null:parameters.GetValue("DeviceInterfaceGUIDs");var guids=value as string[]??new[]{value as string??""};
     foreach(string text in guids){Guid guid;if(!Guid.TryParse(text,out guid))continue;
      for(int retry=0;retry<3;retry++){uint size;if(CM_Get_Device_Interface_List_Size(out size,ref guid,null,0)!=0||size<2||size>65536)break;char[] chars=new char[size];uint error=CM_Get_Device_Interface_List(ref guid,null,chars,size,0);if(error==26)continue;if(error==0)foreach(string path in new string(chars).Split('\0'))if(path.IndexOf("vid_057e&pid_0337",StringComparison.OrdinalIgnoreCase)>=0)found.Add(path);break;}
     }
    }
   }
  }
  return found.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToList();
 }
 [StructLayout(LayoutKind.Sequential)]struct Pipe{public int Type;public byte Id;public ushort MaximumPacketSize;public byte Interval;}
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
 [DllImport("winusb.dll",SetLastError=true)]static extern bool WinUsb_Initialize(SafeFileHandle file,out IntPtr usb);
 [DllImport("winusb.dll",SetLastError=true)]static extern bool WinUsb_QueryPipe(IntPtr usb,byte alt,byte index,out Pipe pipe);
 [DllImport("winusb.dll",SetLastError=true)]static extern bool WinUsb_SetPipePolicy(IntPtr usb,byte pipe,uint policy,uint size,ref uint value);
 [DllImport("winusb.dll",SetLastError=true)]static extern bool WinUsb_ReadPipe(IntPtr usb,byte pipe,byte[] data,uint length,out uint read,IntPtr overlap);
 [DllImport("winusb.dll",SetLastError=true)]static extern bool WinUsb_WritePipe(IntPtr usb,byte pipe,byte[] data,uint length,out uint written,IntPtr overlap);
 [DllImport("winusb.dll")]static extern bool WinUsb_Free(IntPtr usb);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,EntryPoint="CM_Get_Device_Interface_List_SizeW")]static extern uint CM_Get_Device_Interface_List_Size(out uint length,ref Guid guid,string device,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,EntryPoint="CM_Get_Device_Interface_ListW")]static extern uint CM_Get_Device_Interface_List(ref Guid guid,string device,[Out]char[] list,uint length,uint flags);
}
}
