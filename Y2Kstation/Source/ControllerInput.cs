using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Y2Kstation {
public class ControllerProfile {
 public string Id=Guid.NewGuid().ToString("N"), Name="My controller";
 public PadLayout Layout=new PadLayout(); public ControllerHardware Hardware; public long LastChosenUtc;
 public override string ToString(){return Name;}
}
public static class ControllerBindings {
 public static PadLayout Copy(PadLayout p){return Store.Json.Deserialize<PadLayout>(Store.Json.Serialize(p));}
 public static bool Held(PadState p,string binding){return p!=null&&(binding??"").Split('|').Any(p.Held.Contains);}
 public static bool Valid(PadLayout p){
  if(p==null||String.IsNullOrWhiteSpace(p.Device)||p.Deadzone<10||p.Deadzone>80)return false;
  var all=new[]{p.Up,p.Down,p.Select,p.Back}.Concat(String.IsNullOrEmpty(p.Start)?new string[0]:new[]{p.Start});var seen=new HashSet<string>();
  return all.All(x=>!String.IsNullOrEmpty(x)&&x.Split('|').All(v=>Regex.IsMatch(v,@"^(up|down|b(1|2|4|8|16|32|64|128|256|512|1024|2048|4096|8192|16384|32768)|j([1-9]|[12][0-9]|3[0-2])|[gr]b\d{1,3}|[gr]a\d{1,2}[+-]|h\d{1,2}:[1248])$")&&seen.Add(v)));
 }
 public static PadState Choose(List<PadState> pads,PadLayout layout){
  if(layout.Device=="auto")return pads.FirstOrDefault(p=>p.Standard)??pads.FirstOrDefault();
  return pads.FirstOrDefault(p=>p.Device==layout.Device);
 }
 public static string Label(string value){return String.Join(" or ",(value??"").Split('|').Select(LabelOne));}
 static string LabelOne(string s){
  string[] names={"South / A / Cross","East / B / Circle","West / X / Square","North / Y / Triangle","Back / Share","Guide","Start","Left stick click","Right stick click","Left shoulder","Right shoulder","D-pad up","D-pad down","D-pad left","D-pad right"};
  int n;if(s.StartsWith("b")&&Int32.TryParse(s.Substring(1),out n)){int[] bits={4096,8192,16384,32768,32,0,16,64,128,256,512,1,2,4,8};int index=Array.IndexOf(bits,n);if(index>=0)return names[index];}if(s.StartsWith("j"))return "Windows button "+s.Substring(1);if(s.StartsWith("gb")&&Int32.TryParse(s.Substring(2),out n))return n<names.Length?names[n]:"Gamepad button "+n;
  if(s.StartsWith("rb"))return "Button "+(Int32.Parse(s.Substring(2))+1);
  if(s.StartsWith("ga")||s.StartsWith("ra"))return (s[0]=='g'?"Gamepad axis ":"Axis ")+s.Substring(2);
  if(s.StartsWith("h"))return "Hat "+s.Substring(1);
  return s=="up"?"D-pad / stick up":s=="down"?"D-pad / stick down":s;
 }
}
// SDL is used by RMG and supports both mapped gamepads and raw joystick adapters.
// Polling runs on the WPF thread. Application actions remain gated by foreground state.
public static class SdlPads {
 const string Dll="SDL3.dll";
 static IntPtr nativeLibrary;
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
 [StructLayout(LayoutKind.Sequential)] struct SdlGuid {public ulong A,B;}
 class OpenPad {public uint Id;public int Slot;public IntPtr Joy,Gamepad;public string Device,Name,Path,Guid,Serial,AdapterKey;}
 static Dictionary<uint,OpenPad> opened=new Dictionary<uint,OpenPad>();static bool initialized,failed;static DateTime scanAt;
 public static string Error=""; public static bool InventoryReady {get{return initialized&&!failed&&inventoryComplete;}} static bool inventoryComplete;
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern byte SDL_InitSubSystem(uint flags);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern byte SDL_SetHint([MarshalAs(UnmanagedType.LPStr)]string name,[MarshalAs(UnmanagedType.LPStr)]string value);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_GetJoysticks(out int count);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_free(IntPtr memory);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_GetError();
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_PumpEvents();
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_FlushEvents(uint min,uint max);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_UpdateJoysticks();
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_UpdateGamepads();
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern byte SDL_IsGamepad(uint id);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_OpenJoystick(uint id);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_OpenGamepad(uint id);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_CloseJoystick(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_CloseGamepad(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern byte SDL_JoystickConnected(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_GetJoystickName(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_GetGamepadName(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_GetJoystickPath(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr SDL_GetJoystickSerial(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern SdlGuid SDL_GetJoystickGUID(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_GUIDToString(SdlGuid guid,StringBuilder text,int length);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern int SDL_GetNumJoystickButtons(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern int SDL_GetNumJoystickAxes(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern int SDL_GetNumJoystickHats(IntPtr pad);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern byte SDL_GetJoystickButton(IntPtr pad,int button);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern short SDL_GetJoystickAxis(IntPtr pad,int axis);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern byte SDL_GetJoystickHat(IntPtr pad,int hat);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern byte SDL_GetGamepadButton(IntPtr pad,int button);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern short SDL_GetGamepadAxis(IntPtr pad,int axis);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void SDL_QuitSubSystem(uint flags);
 [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern int SDL_AddGamepadMapping([MarshalAs(UnmanagedType.LPStr)]string mapping);
 static string Utf8(IntPtr p){if(p==IntPtr.Zero)return "";int n=0;while(Marshal.ReadByte(p,n)!=0&&n<8192)n++;byte[] b=new byte[n];Marshal.Copy(p,b,0,n);return Encoding.UTF8.GetString(b);}
 public static void Rescan(){scanAt=DateTime.MinValue;if(failed){failed=false;Error="";}}
 public static void Close(){if(!initialized)return;foreach(var p in opened.Values){if(p.Gamepad!=IntPtr.Zero)SDL_CloseGamepad(p.Gamepad);SDL_CloseJoystick(p.Joy);}opened.Clear();SDL_QuitSubSystem(0x2200);initialized=false;}
 public static List<PadState> Read(int deadzone){
  var result=new List<PadState>();if(failed)return result;
  try{
   if(!initialized){if(nativeLibrary==IntPtr.Zero){nativeLibrary=LoadLibraryEx(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Runtime","SDL3.dll"),IntPtr.Zero,0x1100);if(nativeLibrary==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS","1");if(SDL_InitSubSystem(0x2200)==0)throw new Exception(Utf8(SDL_GetError()));initialized=true;string db=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Runtime","gamecontrollerdb.txt");if(File.Exists(db))foreach(string mapping in File.ReadLines(db))if(!mapping.StartsWith("#")&&mapping.Contains("platform:Windows"))SDL_AddGamepadMapping(mapping);}
   SDL_PumpEvents();SDL_UpdateJoysticks();SDL_UpdateGamepads();SDL_FlushEvents(0x600,0x6ff);
   if(DateTime.UtcNow>=scanAt){scanAt=DateTime.UtcNow.AddSeconds(1);int count;IntPtr ids=SDL_GetJoysticks(out count);var live=new HashSet<uint>();inventoryComplete=ids!=IntPtr.Zero;
    try{for(int i=0;ids!=IntPtr.Zero&&i<count;i++){uint id=(uint)Marshal.ReadInt32(ids,i*4);live.Add(id);if(opened.ContainsKey(id))continue;IntPtr joy=SDL_OpenJoystick(id);if(joy==IntPtr.Zero){inventoryComplete=false;continue;}var p=new OpenPad{Id=id,Joy=joy,Name=Utf8(SDL_GetJoystickName(joy)),Path=Utf8(SDL_GetJoystickPath(joy)),Serial=Utf8(SDL_GetJoystickSerial(joy))};p.AdapterKey=ControllerAdapter.Key(p.Path);p.Slot=ControllerAdapter.Slot(p.Path);var guid=new StringBuilder(33);SDL_GUIDToString(SDL_GetJoystickGUID(joy),guid,33);p.Guid=guid.ToString();string identity=p.Guid+"|"+(p.Serial!=""?p.Serial:p.Path!=""?p.Path:"slot:"+i);using(var hash=System.Security.Cryptography.SHA256.Create())p.Device="sdl:"+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-","").Substring(0,24);if(SDL_IsGamepad(id)!=0)p.Gamepad=SDL_OpenGamepad(id);if(p.Gamepad!=IntPtr.Zero)p.Name=Utf8(SDL_GetGamepadName(p.Gamepad));opened.Add(id,p);}}
    finally{if(ids!=IntPtr.Zero)SDL_free(ids);}foreach(uint id in opened.Keys.Where(id=>!live.Contains(id)).ToArray()){var p=opened[id];if(p.Gamepad!=IntPtr.Zero)SDL_CloseGamepad(p.Gamepad);SDL_CloseJoystick(p.Joy);opened.Remove(id);}
   }
   int threshold=Math.Max(10,Math.Min(80,deadzone))*32767/100;
   foreach(var p in opened.Values){if(SDL_JoystickConnected(p.Joy)==0)continue;var s=new PadState{Device=p.Device,Name=p.Name,Path=p.Path,Guid=p.Guid,Serial=p.Serial,AdapterKey=p.AdapterKey,AdapterSlot=p.Slot,Standard=p.Gamepad!=IntPtr.Zero};
    for(int b=0;b<Math.Min(256,SDL_GetNumJoystickButtons(p.Joy));b++)if(SDL_GetJoystickButton(p.Joy,b)!=0)s.Held.Add("rb"+b);
    for(int a=0;a<Math.Min(32,SDL_GetNumJoystickAxes(p.Joy));a++){short v=SDL_GetJoystickAxis(p.Joy,a);s.Axes["ra"+a]=v;if(Math.Abs((int)v)>=threshold)s.Held.Add("ra"+a+(v<0?"-":"+"));}
    for(int h=0;h<Math.Min(16,SDL_GetNumJoystickHats(p.Joy));h++){byte v=SDL_GetJoystickHat(p.Joy,h);foreach(int direction in new[]{1,2,4,8})if((v&direction)!=0)s.Held.Add("h"+h+":"+direction);}
    if(s.Standard){for(int b=0;b<26;b++)if(SDL_GetGamepadButton(p.Gamepad,b)!=0)s.Held.Add("gb"+b);for(int a=0;a<6;a++){short v=SDL_GetGamepadAxis(p.Gamepad,a);s.Axes["ga"+a]=v;if(Math.Abs((int)v)>=threshold)s.Held.Add("ga"+a+(v<0?"-":"+"));}
     // Compatibility with existing default Station profiles, not captured as duplicate buttons.
     int[] bits={4096,8192,16384,32768,32,0,16,64,128,256,512,1,2,4,8};for(int b=0;b<bits.Length;b++)if(bits[b]!=0&&s.Held.Contains("gb"+b))s.Held.Add("b"+bits[b]);
     if(s.Held.Contains("gb11")||s.Held.Contains("ga1-"))s.Held.Add("up");if(s.Held.Contains("gb12")||s.Held.Contains("ga1+"))s.Held.Add("down");
    }else{if(s.Held.Contains("h0:1")||s.Held.Contains("ra1-"))s.Held.Add("up");if(s.Held.Contains("h0:4")||s.Held.Contains("ra1+"))s.Held.Add("down");}
    result.Add(s);
   }
  }catch(Exception e){Error="Controller support: "+e.Message;failed=true;}
  foreach(var group in result.Where(p=>p.AdapterKey!="").GroupBy(p=>p.AdapterKey)){var ports=group.OrderBy(p=>p.Path,StringComparer.OrdinalIgnoreCase).ToList();for(int i=0;i<ports.Count;i++){ports[i].AdapterPort=i+1;ports[i].AdapterPorts=ports.Count;}}
  return result;
 }
}
}
