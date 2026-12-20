using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Y2Kstation {
public class CoverChoice {
 public string Mode="auto", Emulator="Auto-detect", Location="", MatchKey="", Source="", Fingerprint="";
 public CoverChoice Copy(){return (CoverChoice)MemberwiseClone();}
}
public class CoverResult {
 public string Path="", Emulator="", Message="";
 public bool Found {get{return !String.IsNullOrEmpty(Path);}}
}
public static class Covers {
 public static readonly string[] Emulators={"Auto-detect","Steam","DuckStation","PCSX2","RMG","RMG-K","Dolphin","xemu","RPCS3","RetroArch"};
 static readonly string[] Extensions={".jpg",".jpeg",".png",".webp",".bmp",".ico"};
 public static void Migrate(Game game){
  if(game.Cover!=null)return;
  game.Cover=new CoverChoice();
  // Existing explicit choices must not be replaced by a new automatic lookup.
  if(!String.IsNullOrEmpty(game.Art)) {game.Cover.Mode="local";game.Cover.Location=game.Art;}
 }
 static string ValidName(string name){foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');return name;}
 static IEnumerable<string> GamePaths(ShortcutInfo link){
  if(!String.IsNullOrEmpty(link.Target)&&!IsExecutable(link.Target))yield return link.Target;
  foreach(Match m in Regex.Matches(link.Arguments??"","\"([^\"]+)\"|([^\\s]+)")){string p=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value;if(File.Exists(p)&&!IsExecutable(p))yield return p;}
 }
 static bool IsExecutable(string path){return new[]{".exe",".bat",".cmd",".lnk"}.Contains(Path.GetExtension(path).ToLowerInvariant());}
 public static string Detect(Game game){if(SteamLibrary.Is(game))return "Steam";var l=ShortcutInfo.ForGame(game);string exact=LaunchOptions.Emulator(l.Target);if(GameSources.IsRmg(exact))return exact;string text=(l.Target+" "+l.Arguments+" "+game.Backend).ToLowerInvariant();if(text.Contains("rpcs3"))return "RPCS3";if(text.Contains("retroarch"))return "RetroArch";if(text.Contains("duckstation"))return "DuckStation";if(text.Contains("pcsx2"))return "PCSX2";if(text.Contains("dolphin"))return "Dolphin";if(text.Contains("rmg-k"))return "RMG-K";if(text.Contains("rmg")||text.Contains("rosalie"))return "RMG";if(text.Contains("xemu"))return "xemu";return "";}
 static string IniValue(string file,string section,string key){if(!File.Exists(file))return "";string group="";foreach(string line in File.ReadLines(file)){string s=line.Trim();if(s.StartsWith("[")){group=s.Trim('[',']');continue;}if(!String.Equals(group,section,StringComparison.OrdinalIgnoreCase))continue;int equal=s.IndexOf('=');if(equal>=0&&String.Equals(s.Substring(0,equal).Trim(),key,StringComparison.OrdinalIgnoreCase))return s.Substring(equal+1).Trim().Trim('"');}return "";}
 static string ResolveFolder(string root,string value,string fallback){if(String.IsNullOrWhiteSpace(value))value=fallback;value=Environment.ExpandEnvironmentVariables(value);return Path.GetFullPath(Path.IsPathRooted(value)?value:Path.Combine(root,value));}
 static IEnumerable<string> Parents(string path){if(String.IsNullOrEmpty(path))yield break;string dir=Path.GetDirectoryName(path);for(int i=0;i<7&&!String.IsNullOrEmpty(dir);i++){yield return dir;dir=Path.GetDirectoryName(dir);}}
 static bool EmulatorRoot(string path,string emulator){string expected=emulator.ToLowerInvariant();if(Path.GetFileName(path).IndexOf(expected,StringComparison.OrdinalIgnoreCase)>=0)return true;try{return Directory.GetFiles(path,emulator=="Dolphin"?"Dolphin.exe":emulator=="RMG"?"RMG.exe":expected+"*.exe").Length>0;}catch{return false;}}
 public static List<string> AutomaticFolders(Game game,string emulator){
  var link=ShortcutInfo.ForGame(game);var roots=Parents(link.Target).Where(p=>EmulatorRoot(p,emulator)).ToList();
  string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),roam=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
  foreach(string parent in new[]{local,roam,docs})roots.Add(Path.Combine(parent,emulator=="Dolphin"?"Dolphin Emulator":emulator));
  if(emulator=="RMG-K")foreach(string parent in new[]{local,roam,docs})roots.Add(Path.Combine(parent,"RMG"));
  var folders=new List<string>();foreach(string root in roots.Distinct(StringComparer.OrdinalIgnoreCase)){
   if(!Directory.Exists(root))continue;
   if(emulator=="DuckStation"||emulator=="PCSX2"){
    string config=emulator=="DuckStation"?Path.Combine(root,"settings.ini"):Path.Combine(root,"inis","PCSX2.ini");
    if(emulator=="PCSX2"&&!File.Exists(config))config=Path.Combine(root,"PCSX2.ini");
    folders.Add(ResolveFolder(root,IniValue(config,"Folders","Covers"),"covers"));
   }else if(GameSources.IsRmg(emulator)) {folders.Add(Path.Combine(root,"Covers"));folders.Add(Path.Combine(root,"Data","Covers"));}
   else if(emulator=="Dolphin") {folders.Add(Path.Combine(root,"Cache","GameCovers"));folders.Add(Path.Combine(root,"User","Cache","GameCovers"));}
  }
  return folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
 }
 static List<string> Keys(Store store,Game game,CoverChoice choice,string emulator){if(SteamLibrary.Is(game))return new[]{choice.MatchKey,game.SteamAppId,game.Title}.Where(k=>!String.IsNullOrWhiteSpace(k)).Select(ValidName).ToList();
  var link=ShortcutInfo.ForGame(game);var paths=GamePaths(link).ToList();var keys=new List<string>();
  if(!String.IsNullOrWhiteSpace(game.GamePath))paths.Add(game.GamePath);
  paths=paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
  if(!String.IsNullOrWhiteSpace(choice.MatchKey))keys.Add(choice.MatchKey.Trim());
  if(emulator=="PCSX2"){
   string serial=Pcsx2Library.Serial(store,game,paths);
   if(serial.Length>0)keys.Add(serial);
  }
  if(emulator=="Dolphin"){
   foreach(string file in paths){string id=DolphinDisc.GameId(file);if(id.Length>0)keys.Add(id);}
  }
  if(emulator=="RPCS3"){string serial=Rpcs3Library.Serial(store,game);if(serial.Length>0)keys.Add(serial);}
  keys.AddRange(paths.Select(Path.GetFileNameWithoutExtension));keys.Add(game.Title);
  if(!String.IsNullOrEmpty(game.Origin))keys.Add(Path.GetFileNameWithoutExtension(game.Origin));
  keys.Add(game.Id);
  return keys.Where(k=>!String.IsNullOrWhiteSpace(k)).Select(ValidName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
 }
 static CoverResult MatchFolder(string folder,List<string> keys,string emulator){
  if(!Directory.Exists(folder))return new CoverResult{Emulator=emulator,Message="This artwork folder is unavailable."};
  foreach(string key in keys)foreach(string extension in Extensions){string p=Path.Combine(folder,key+extension);if(File.Exists(p)){try{ArtFinder.Decode(p);return new CoverResult{Path=p,Emulator=emulator,Message="Matched artwork in "+folder};}catch{}}}
  return new CoverResult{Emulator=emulator,Message="No matching image in this folder. You can choose the image directly or enter its game ID / filename below."};
 }
 static List<string> DolphinFolders(Store store,Game game){
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="Dolphin");
  if(source!=null&&!String.IsNullOrWhiteSpace(source.Config)){
   string configFolder=Path.GetDirectoryName(source.Config);
   if(Path.GetFileName(configFolder).Equals("Config",StringComparison.OrdinalIgnoreCase)){
    string covers=Path.Combine(Path.GetDirectoryName(configFolder),"Cache","GameCovers");
    if(Directory.Exists(covers))return new List<string>{covers};
   }
  }
  return AutomaticFolders(game,"Dolphin");
 }
 public static CoverResult Resolve(Store store,Game game,CoverChoice choice){
  var found=ResolveSource(store,game,choice);if(found.Found||choice.Mode!="auto")return found;
  var local=ResolveSource(store,game,new CoverChoice{Mode="local",Emulator=choice.Emulator,MatchKey=choice.MatchKey});if(local.Found)return local;
  try{return LocalArtwork.Find(store,game);}catch(Exception e){return new CoverResult{Message="Could not search local artwork: "+e.Message};}
 }
 public static CoverResult ResolveSource(Store store,Game game,CoverChoice choice){
  try {
   string emulator=choice.Emulator=="Auto-detect"?Detect(game):choice.Emulator;
   if(choice.Mode=="auto"){ if(SteamLibrary.Is(game))return SteamLibrary.Cover(game);if(emulator=="RetroArch")return RetroArchLibrary.Cover(store,game,choice);if(emulator=="RPCS3")return Rpcs3Library.Cover(store,game,choice);
    if(String.IsNullOrEmpty(emulator))return new CoverResult{Message="The emulator could not be identified from this shortcut. Choose it above, or use the manual emulator option."};
    if(emulator=="xemu")return new CoverResult{Emulator=emulator,Message="Automatic xemu artwork lookup is not available. Choose an emulator image manually or use Y2Kstation Covers."};
    var folders=emulator=="PCSX2"?Pcsx2Library.Folders(store,game,"Covers"):emulator=="Dolphin"?DolphinFolders(store,game):AutomaticFolders(game,emulator);
    var keys=Keys(store,game,choice,emulator);var found=folders.Select(f=>MatchFolder(f,keys,emulator)).Where(r=>r.Found).ToList();
    if(found.Count==1)return found[0];
    if(found.Count>1)return new CoverResult{Emulator=emulator,Message="More than one emulator artwork location matches. Use the manual emulator option to choose the one you use."};
    return new CoverResult{Emulator=emulator,Message=folders.Count==0?"No "+emulator+" cover folder found. Use the manual emulator option to locate it.":"No matching "+emulator+" cover found. Try the game's serial / ID, or choose the image manually."};
   }
   string location=choice.Location;
   if(choice.Mode=="local"&&String.IsNullOrWhiteSpace(location))location=Path.Combine(store.Root,"Covers");
   if(String.IsNullOrWhiteSpace(location))return new CoverResult{Message="Choose the emulator's artwork folder or an image from it."};
   if(File.Exists(location)){ArtFinder.Decode(location);return new CoverResult{Path=location,Emulator=emulator,Message=choice.Mode=="local"?"Selected for Y2Kstation Covers.":"Using the image you selected from the emulator."};}
   return MatchFolder(location,Keys(store,game,choice,emulator),emulator);
  }catch(Exception e){return new CoverResult{Message="Could not read artwork: "+e.Message};}
 }
 public static string Fingerprint(string path){using(var sha=System.Security.Cryptography.SHA256.Create())using(var f=File.OpenRead(path))return Convert.ToBase64String(sha.ComputeHash(f));}
 public static string ImportLocal(Store store,Game game,string source){string folder=Path.GetFullPath(Path.Combine(store.Root,"Covers"))+Path.DirectorySeparatorChar;if(Path.GetFullPath(source).StartsWith(folder,StringComparison.OrdinalIgnoreCase))return source;Directory.CreateDirectory(folder);string target=Path.Combine(folder,ValidName(game.Title)+"-"+game.Id+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+Path.GetExtension(source));File.Copy(source,target);return target;}
 public static bool Refresh(Store store,Game game){
  Migrate(game);if(game.Cover.Mode!="auto"&&File.Exists(game.Art))return false;var result=Resolve(store,game,game.Cover);if(!result.Found)return false;
  string hash=Fingerprint(result.Path);if(game.Cover.Source==result.Path&&game.Cover.Fingerprint==hash&&File.Exists(game.Art))return false;
  game.Art=store.CopyArt(result.Path,game.Id);game.Cover.Source=result.Path;game.Cover.Fingerprint=hash;return true;
 }
 public static void Apply(Store store,Game game,CoverChoice draft,CoverResult result){
  var previous=game.Cover;string previousArt=game.Art;
  try {var choice=draft.Copy();if(result.Found){if(choice.Mode!="auto"){choice.Mode="image";choice.Location=ImportLocal(store,game,result.Path);result=Resolve(store,game,choice);}choice.Source=result.Path;choice.Fingerprint=Fingerprint(result.Path);game.Art=store.CopyArt(result.Path,game.Id);}else{choice.Source="";choice.Fingerprint="";game.Art="";}game.Cover=choice;store.Save();}
  catch{game.Cover=previous;game.Art=previousArt;throw;}
 }
}

}
