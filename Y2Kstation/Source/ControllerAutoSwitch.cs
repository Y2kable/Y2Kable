using System;
using System.Linq;
using System.Collections.Generic;

namespace Y2Kstation {
public class ControllerHardware {
 public string Device="",Guid="",Path="",Serial="",Name="",AdapterKey=""; public int AdapterSlot;
 public static ControllerHardware From(PadState pad){return new ControllerHardware{Device=pad.Device,Guid=pad.Guid,Path=pad.Path,Serial=pad.Serial,Name=pad.Name,AdapterKey=pad.AdapterKey,AdapterSlot=pad.AdapterSlot};}
}
public sealed class ControllerAutoSwitch {
 string topology="",processed=null;DateTime stableSince;
 public void Reset(){topology="";processed=null;stableSince=DateTime.MinValue;}
 // Count enclosing adapters rather than their always-present port slots.
 public static bool Physical(PadState p){return p.Device.StartsWith("sdl:")||GameCubePads.IsPad(p);} public static bool Physical(string device){return device.StartsWith("sdl:")||device.StartsWith("gcusb:");} public static string GroupKey(PadState p){return String.IsNullOrEmpty(p.AdapterKey)?p.Device:p.AdapterKey;}
 public static List<PadState> Hardware(List<PadState> pads){return pads.Where(p=>Physical(p)).GroupBy(GroupKey).Select(g=>g.First()).ToList();}
 public static ControllerHardware Identity(ControllerProfile profile){
  if(profile.Hardware!=null)return profile.Hardware;
  var p=profile.Layout;if(p==null||!Physical(p.Device))return null;
  // Existing 0.1.28 profiles already stored the device ID, path and model GUID.
  return new ControllerHardware{Device=p.Device,Guid=p.DeviceGuid,Path=p.DevicePath,Name=p.DeviceName,AdapterSlot=ControllerAdapter.Slot(p.DevicePath)};
 }
 static bool Same(string a,string b){return !String.IsNullOrEmpty(a)&&String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
 public static int Match(ControllerHardware saved,PadState pad){
  if(saved==null)return 0;
  if(Same(saved.Device,pad.Device))return 100;
  if(!String.IsNullOrEmpty(saved.Serial)&&!String.IsNullOrEmpty(pad.Serial))return Same(saved.Serial,pad.Serial)&&Same(saved.Guid,pad.Guid)?95:0;
  if(Same(saved.Path,pad.Path)&&Same(saved.Guid,pad.Guid))return 90;
  // A controller without a serial may get a new path in a different USB port.
  // Model matching is only used after the caller establishes one connected pad.
  return Same(saved.Guid,pad.Guid)?(saved.AdapterSlot!=0&&saved.AdapterSlot==pad.AdapterSlot?75:70):0;
 }
 public static void Remember(ControllerProfile profile,PadLayout layout,List<PadState> pads){
  var physical=Hardware(pads);PadState selected=layout.Device=="auto"?(physical.Count==1?physical[0]:null):pads.FirstOrDefault(p=>p.Device==layout.Device&&Physical(p));
  if(selected==null&&physical.Count==1&&pads.Any(p=>p.Device==layout.Device))selected=physical[0];
  if(selected==null){if(profile.Hardware!=null&&layout.Device!=profile.Layout.Device)profile.Hardware=null;return;}
  profile.Hardware=ControllerHardware.From(selected);profile.LastChosenUtc=DateTime.UtcNow.Ticks;
  if(layout.Device=="auto"){layout.Device=selected.Device;layout.DeviceName=selected.Name;layout.DeviceGuid=selected.Guid;layout.DevicePath=selected.Path;}
 }
 public static ControllerProfile Candidate(Library library,List<PadState> pads,out PadLayout layout){
  layout=null;var physical=Hardware(pads);if(physical.Count!=1)return null;
  var ports=pads.Where(p=>Physical(p)).ToList();
  var candidates=(library.ControllerProfiles??new List<ControllerProfile>()).Where(p=>p!=null&&Pads.Valid(p.Layout)).SelectMany(p=>ports.Select(port=>new{Profile=p,Pad=port,Score=Match(Identity(p),port)})).Where(p=>p.Score>0).ToList();
  if(candidates.Count==0)return null;int best=candidates.Max(p=>p.Score);var matches=candidates.Where(p=>p.Score==best).ToList();
  var selected=matches.Where(p=>p.Profile.Id==library.ControllerProfileId).ToList();
  if(selected.Count==0){long newest=matches.Max(p=>p.Profile.LastChosenUtc);selected=matches.Where(p=>p.Profile.LastChosenUtc==newest).ToList();}
  // Prefer the exact saved slot; do not send a profile to an arbitrary empty port.
  if(selected.Count!=1)return null;var chosen=selected[0].Profile;var pad=selected[0].Pad;
  layout=ControllerBindings.Copy(chosen.Layout);
  if(layout.Device=="auto"||Physical(layout.Device))layout.Device=pad.Device;
  else{string backend=layout.Device.Split(':')[0]+":";var compatible=pads.Where(p=>p.Device.StartsWith(backend)).ToList();if(compatible.Count!=1){layout=null;return null;}layout.Device=compatible[0].Device;}
  return chosen;
 }
 public bool Update(Library library,List<PadState> pads,bool inventoryReady,DateTime now){
  if(!inventoryReady){processed=null;topology="";return false;}
  string key=String.Join("|",pads.Where(p=>Physical(p)).Select(p=>p.Device+"@"+GroupKey(p)).OrderBy(p=>p));
  if(key!=topology){topology=key;stableSince=now;processed=null;return false;}
  // Let hotplug settle before interpreting a brief one-device transition.
  if(processed==key||(now-stableSince).TotalMilliseconds<1200)return false;
  PadLayout layout;var profile=Candidate(library,pads,out layout);if(profile==null)return false;processed=key;
  if(profile.Id==library.ControllerProfileId&&Store.Json.Serialize(library.Controller)==Store.Json.Serialize(layout))return false;
  library.ControllerProfileId=profile.Id;library.Controller=layout;return true;
 }
}
}
