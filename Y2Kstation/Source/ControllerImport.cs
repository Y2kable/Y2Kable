using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Y2Kstation {
public class ControllerSuggestion {
 public string Name,File,DeviceName="",DevicePath="",Note="";public PadLayout Layout;public bool Matched;
 public override string ToString(){return (Matched?"● ":"")+Name+(DeviceName==""?"":" · "+DeviceName);}
}
public static class ControllerImport {
 public static Dictionary<string,Dictionary<string,string>> ReadIni(string path){
  var result=new Dictionary<string,Dictionary<string,string>>(StringComparer.OrdinalIgnoreCase);string section="";result[section]=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  if(new FileInfo(path).Length>8*1024*1024)throw new IOException("Settings file is too large.");
  foreach(string line in File.ReadLines(path)){string s=line.Trim();if(s.StartsWith("#")||s.StartsWith(";"))continue;if(s.StartsWith("[")&&s.EndsWith("]")){section=s.Substring(1,s.Length-2);if(!result.ContainsKey(section))result[section]=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);continue;}int equals=s.IndexOf('=');if(equals<0)continue;result[section][s.Substring(0,equals).Trim()]=s.Substring(equals+1).Trim().Trim('"');}return result;
 }
 static string V(Dictionary<string,string> d,string key){string value;return d.TryGetValue(key,out value)?value:"";}
 static string Rmg(Dictionary<string,string> d,string action){
  string[] types=V(d,action+"_InputType").Split(','),data=V(d,action+"_Data").Split(','),extra=V(d,action+"_ExtraData").Split(',');var controls=new List<string>();
  for(int i=0;i<Math.Min(types.Length,Math.Min(data.Length,extra.Length));i++){int t,n,e;if(!Int32.TryParse(types[i],out t)||!Int32.TryParse(data[i],out n)||!Int32.TryParse(extra[i],out e)||n<0)continue;string token=t==0?"gb"+n:t==1?"ga"+n+(e==0?"-":"+"):t==2?"rb"+n:t==3?"ra"+n+(e==0?"-":"+"):t==4&&new[]{1,2,4,8}.Contains(e)?"h"+n+":"+e:null;if(token!=null)controls.Add(token);}
  return String.Join("|",controls.Distinct());
 }
 public static string Standard(string s){
  var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{"A","gb0"},{"B","gb1"},{"X","gb2"},{"Y","gb3"},{"FaceSouth","gb0"},{"FaceEast","gb1"},{"FaceWest","gb2"},{"FaceNorth","gb3"},{"DPadUp","gb11"},{"DPadDown","gb12"},{"DPadLeft","gb13"},{"DPadRight","gb14"},{"+LeftY","ga1+"},{"-LeftY","ga1-"},{"+LeftX","ga0+"},{"-LeftX","ga0-"},{"LeftShoulder","gb9"},{"RightShoulder","gb10"},{"Start","gb6"},{"Back","gb4"}};string token;return map.TryGetValue(s,out token)?token:"";
 }
 static string Ps(string binding,out string device){device="";if(binding.Contains("&"))return "";var tokens=new List<string>();foreach(string part in binding.Split('&')){var m=Regex.Match(part.Trim(),@"^(SDL-\d+)/(.+)$");if(!m.Success)return "";if(device!=""&&device!=m.Groups[1].Value)return "";device=m.Groups[1].Value;string token=Standard(m.Groups[2].Value);if(token=="")return "";tokens.Add(token);}return String.Join("|",tokens);}
 static string Retro(Dictionary<string,string> d,string prefix,string action){string b=V(d,prefix+action+"_btn"),a=V(d,prefix+action+"_axis");int n;if(Int32.TryParse(b,out n)&&n>=0&&n<256)return "rb"+n;var hat=Regex.Match(b,@"^h(\d+)(up|down|left|right)$");if(hat.Success)return "h"+hat.Groups[1]+":"+(hat.Groups[2].Value=="up"?1:hat.Groups[2].Value=="down"?4:hat.Groups[2].Value=="left"?8:2);if(Regex.IsMatch(a,@"^[+-]\d+$"))return "ra"+a.Substring(1)+a[0];return "";}
 static string Dolphin(string value){string s=value.Trim('`',' ');var m=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{"Button A","gb0"},{"Button B","gb1"},{"Button X","gb2"},{"Button Y","gb3"},{"Pad N","gb11"},{"Pad S","gb12"},{"Button S","gb0"},{"Button E","gb1"},{"Button W","gb2"},{"Button N","gb3"},{"Left Y+","ga1-"},{"Left Y-","ga1+"}};string token;if(m.TryGetValue(s,out token))return token;var axis=Regex.Match(s,@"^Axis (\d+)([+-])$");if(axis.Success)return "ra"+axis.Groups[1]+axis.Groups[2];var hat=Regex.Match(s,@"^Hat (\d+) ([NESW])$");if(hat.Success)return "h"+hat.Groups[1]+":"+(1<<"NESW".IndexOf(hat.Groups[2].Value));return "";}
 public static List<ControllerSuggestion> Parse(string file,string emulator){
  var found=new List<ControllerSuggestion>();var ini=ReadIni(file);
  foreach(var section in ini){var d=section.Value;PadLayout p=null;string device="",path="",note="";
   if(section.Key.StartsWith("Rosalie's Mupen GUI - Input Plugin Profile ")&&V(d,"PluggedIn").Equals("True",StringComparison.OrdinalIgnoreCase)){
    if(section.Key.Contains(" Game ")&&!V(d,"UseGameProfile").Equals("True",StringComparison.OrdinalIgnoreCase))continue;
    device=V(d,"DeviceName");if(device=="None"||device=="Keyboard")continue;path=V(d,"DevicePath");p=new PadLayout{Up=Rmg(d,"DpadUp"),Down=Rmg(d,"DpadDown"),Select=Rmg(d,"A"),Back=Rmg(d,"B")};p.Up=String.Join("|",(p.Up+"|"+Rmg(d,"AnalogStickUp")).Split('|').Where(x=>x!="").Distinct());p.Down=String.Join("|",(p.Down+"|"+Rmg(d,"AnalogStickDown")).Split('|').Where(x=>x!="").Distinct());int dz;if(Int32.TryParse(V(d,"Deadzone"),out dz))p.Deadzone=Math.Max(10,Math.Min(80,dz));note="N64 A → Select; N64 B → Back.";
   }else if(Regex.IsMatch(section.Key,@"^Pad\d*$")){
    string u,v,a,b;string up=Ps(V(d,"Up"),out u),down=Ps(V(d,"Down"),out v),select=Ps(V(d,"Cross"),out a),back=Ps(V(d,"Triangle"),out b);if(u!=""&&u==v&&v==a&&a==b)p=new PadLayout{Up=up,Down=down,Select=select,Back=back};device=u;note="Emulator device numbers can change. Choose the matching controller and test these controls.";
   }else if(emulator=="RetroArch"&&section.Key==""){
    string driver=V(d,"input_driver");if(driver!="sdl2"&&driver!="sdl3")continue;device=V(d,"input_device");p=new PadLayout{Up=Retro(d,"input_","up"),Down=Retro(d,"input_","down"),Select=Retro(d,"input_","a"),Back=Retro(d,"input_","b")};note="SDL joystick mapping. RetroArch A → Select; B → Back. Test raw button numbers before saving.";
   }else if(emulator=="Dolphin"&&(section.Key.StartsWith("GCPad")||section.Key=="Profile")){
    device=V(d,"Device");if(!device.StartsWith("SDL/"))continue;device=Regex.Replace(device,@"^SDL/\d+/","");p=new PadLayout{Up=Dolphin(V(d,"D-Pad/Up")),Down=Dolphin(V(d,"D-Pad/Down")),Select=Dolphin(V(d,"Buttons/A")),Back=Dolphin(V(d,"Buttons/B"))};note="Dolphin SDL controls: A → Select; B → Back. Expressions and other input backends need manual mapping.";
   }
   if(p!=null&&Pads.Valid(p))found.Add(new ControllerSuggestion{Name=emulator+" / "+(section.Key==""?Path.GetFileNameWithoutExtension(file):section.Key.Replace("Rosalie's Mupen GUI - Input Plugin ","")),File=file,DeviceName=device,DevicePath=path,Layout=p,Note=note});
  }return found;
 }
 public static PadState Match(ControllerSuggestion suggestion,List<PadState> pads){
  var sdl=pads.Where(ControllerAutoSwitch.Physical).ToList();var exact=sdl.Where(p=>suggestion.DevicePath!=""&&String.Equals(p.Path,suggestion.DevicePath,StringComparison.OrdinalIgnoreCase)).ToList();if(exact.Count==1)return exact[0];
  var names=sdl.Where(p=>suggestion.DeviceName!=""&&String.Equals(p.Name,suggestion.DeviceName,StringComparison.OrdinalIgnoreCase)).ToList();return names.Count==1?names[0]:null;
 }
 public static List<ControllerSuggestion> Scan(Store store,string selected,List<PadState> pads,out string report){
  var errors=new List<string>();var sources=new List<EmulatorSource>();
  if(selected!=null){var link=ShortcutInfo.Read(selected);string exe=link.Target;if(!File.Exists(exe))throw new IOException("That shortcut's application could not be found.");string name=LaunchOptions.Emulator(exe);if(!GameSources.Names.Contains(name))throw new IOException("This emulator's controller format is not supported yet. Select your device and map its four controls instead.");sources.Add(new EmulatorSource{Emulator=name,Executable=exe});}
  else{sources.AddRange(store.Data.Sources);sources.AddRange(GameSources.Discover(store));}
  var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var source in sources)try{
   var configs=GameSources.ConfigCandidates(source);if(File.Exists(source.Config))configs.Insert(0,source.Config);
   foreach(string config in configs){files[config]=source.Emulator;string dir=Path.GetDirectoryName(config);if(source.Emulator=="Dolphin"){foreach(string file in new[]{"GCPadNew.ini","WiimoteNew.ini"})if(File.Exists(Path.Combine(dir,file)))files[Path.Combine(dir,file)]=source.Emulator;}
    foreach(string profileDir in new[]{Path.Combine(dir,"inputprofiles"),Path.Combine(dir,"..","inputprofiles"),Path.Combine(dir,"Profiles","GCPad"),Path.Combine(dir,"Profiles","Wiimote"),Path.Combine(dir,"autoconfig","sdl2"),Path.Combine(dir,"autoconfig","sdl3")})if(Directory.Exists(profileDir))foreach(string file in Directory.EnumerateFiles(profileDir).Where(p=>new[]{".ini",".cfg"}.Contains(Path.GetExtension(p).ToLowerInvariant())).Take(1000))files[file]=source.Emulator;
   }
  }catch(Exception e){errors.Add(source.Emulator+": "+e.Message);}
  var result=new List<ControllerSuggestion>();foreach(var file in files)try{foreach(var item in Parse(file.Key,file.Value)){var match=Match(item,pads);item.Matched=match!=null;if(match!=null){item.Layout.Device=match.Device;item.Layout.DeviceName=match.Name;item.Layout.DevicePath=match.Path;item.Layout.DeviceGuid=match.Guid;}result.Add(item);}}catch(Exception e){errors.Add(Path.GetFileName(file.Key)+": "+e.Message);}
  foreach(var pad in pads.Where(GameCubePads.IsPad))result.Add(new ControllerSuggestion{Name="GameCube adapter / Port "+pad.AdapterPort,File="Direct USB adapter; Dolphin configuration stays unchanged.",DeviceName=pad.Name,DevicePath=pad.Path,Layout=GameCubePads.Layout(pad),Matched=true,Note="A selects; B cancels; stick or D-pad browses. Start is available in Station. Dolphin needs exclusive adapter access during gameplay; use F11 for the in-game overlay."}); report="Read "+files.Count+" settings/profile files. Found "+result.Count+" usable layouts; "+result.Count(s=>s.Matched)+" match a connected controller.\nUnsupported backends or incomplete layouts are skipped. You can always map the four controls here."+(errors.Count>0?"\n"+String.Join("\n",errors.Take(3)):"");return result.OrderByDescending(s=>s.Matched).ThenBy(s=>s.Name).ToList();
 }
}
}
