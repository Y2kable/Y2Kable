using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Y2Kstation {
public class LaunchReadiness {
 public bool Ready,Preview;public string Detail="";
 public string Color {get{return Preview?"#9BB9D0":Ready?"#79F0AA":"#FF8C8C";}}
 public string GlowColor {get{return Preview?"9BB9D0":Ready?"43E885":"FF4F61";}}
}
public class LaunchHealth {
 readonly Store store;readonly Dictionary<string,string> failures=new Dictionary<string,string>();
 string cachedId="";LaunchReadiness cached;DateTime expires=DateTime.MinValue;
 public LaunchHealth(Store value){store=value;}
 public void Invalidate(){expires=DateTime.MinValue;}
 public void Clear(){failures.Clear();Invalidate();}
 public void Clear(Game game){failures.Remove(game.Id);Invalidate();}
 public void Failed(Game game,string message){failures[game.Id]=message;Invalidate();}
 public LaunchReadiness Get(Game game){
  if(cached!=null&&cachedId==game.Id&&DateTime.UtcNow<expires)return cached;
  cachedId=game.Id;expires=DateTime.UtcNow.AddSeconds(1);cached=Inspect(store,game);
  string error;if(!game.Demo&&failures.TryGetValue(game.Id,out error))cached=new LaunchReadiness{Detail="Last launch failed: "+error};return cached;
 }
 public bool Refresh(Game game){var before=cached;var after=Get(game);return before==null||before.Color!=after.Color||before.Detail!=after.Detail;}
 [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]static extern int AssocQueryString(uint flags,uint kind,string association,string extra,StringBuilder output,ref uint length);
 public static string AssociatedApplication(string extension){uint length=32768;var buffer=new StringBuilder((int)length);return AssocQueryString(0,2,extension,"open",buffer,ref length)==0?buffer.ToString():"";}
 static string ContentError(string path,HashSet<string> seen,int depth){
  path=RetroArchLibrary.PhysicalPath(path);
  if(!File.Exists(path))return "Game file missing: "+path;
  if(depth>4||!seen.Add(Path.GetFullPath(path)))return "";
  string ext=Path.GetExtension(path).ToLowerInvariant();if(ext!=".cue"&&ext!=".m3u"&&ext!=".m3u8")return "";
  if(new FileInfo(path).Length>1024*1024)return "";
  foreach(string line in File.ReadLines(path)){
   string relative="";if(ext==".cue"){var m=Regex.Match(line,"^\\s*FILE\\s+(?:\"([^\"]+)\"|(\\S+))",RegexOptions.IgnoreCase);if(m.Success)relative=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value;}
   else if(!line.TrimStart().StartsWith("#"))relative=line.Trim().Trim('"');
   if(relative.Length==0)continue;string error=ContentError(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path),relative)),seen,depth+1);if(error!="")return error;
  }
  return "";
 }
 public static LaunchReadiness Inspect(Store store,Game game){try{
  XemuLibrary.Validate(store,game);
  if(game.Demo)return new LaunchReadiness{Preview=true,Detail="Sample entry; no game installed."};
  if(SteamLibrary.Is(game))return SteamLibrary.Health(game);if(!File.Exists(game.Target))return new LaunchReadiness{Detail="Launch target missing: "+game.Target};
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="RetroArch");
  if(source!=null){
   if(!String.IsNullOrEmpty(source.Config)&&!File.Exists(source.Config))return new LaunchReadiness{Detail="RetroArch settings file is missing."};
   string core=RetroArchLibrary.Core(source,game.CorePath);if(core==""&&!game.CoreOverride)core=RetroArchLibrary.Core(source,source.CorePath);
   if(core=="")return new LaunchReadiness{Detail="RetroArch core missing or not selected. Use Edit selected game to choose one."};
  }
  var contents=new List<string>();if(!String.IsNullOrEmpty(game.GamePath))contents.Add(game.GamePath);
  string target=game.Target;
  if(Path.GetExtension(target).Equals(".lnk",StringComparison.OrdinalIgnoreCase)){
   var link=ShortcutInfo.Read(target);target=Environment.ExpandEnvironmentVariables(link.Target);
   if(String.IsNullOrWhiteSpace(target)||!File.Exists(target))return new LaunchReadiness{Detail="Shortcut target missing: "+target};
   string directory=String.IsNullOrEmpty(link.Directory)?Path.GetDirectoryName(target):link.Directory;
   var extensions=new HashSet<string>(".cue .m3u .m3u8 .chd .iso .img .bin .pbp .cso .zso .z64 .n64 .v64 .zip .7z .gcm .rvz .wia .wbfs .ciso .gcz .wad .xiso .xex .nes .sfc .smc .gb .gbc .gba .dll".Split(' '),StringComparer.OrdinalIgnoreCase);
   foreach(Match m in Regex.Matches(link.Arguments??"","\"([^\"]+)\"|(\\S+)")){
    string arg=Environment.ExpandEnvironmentVariables(m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value);
    if(arg.StartsWith("-")||!extensions.Contains(Path.GetExtension(arg)))continue;
    contents.Add(Path.GetFullPath(Path.IsPathRooted(arg)?arg:Path.Combine(directory,arg)));
   }
  }
  if(Store.Xex(target)){
   string app=AssociatedApplication(".xex");if(String.IsNullOrEmpty(app)||!File.Exists(app))return new LaunchReadiness{Detail="No available Windows application is assigned to open .xex files."};
  }
  foreach(string content in contents){string error=ContentError(content,new HashSet<string>(StringComparer.OrdinalIgnoreCase),0);if(error!="")return new LaunchReadiness{Detail=error};}
  return new LaunchReadiness{Ready=true,Detail="Launch files available."};
 }catch(Exception e){return new LaunchReadiness{Detail="Could not check launch setup: "+e.Message};}}
}
}
