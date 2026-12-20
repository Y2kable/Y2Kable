using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Y2Kstation {
public class RetroPlaylist {
 public string default_core_path="",base_content_directory="";
 public List<RetroItem> items=new List<RetroItem>();
}
public class RetroItem {
 public string path="",label="",core_path="",db_name="";
 public string subsystem_ident="";
}
public class RetroCore {
 public string Path {get;set;} public string Name {get;set;}
 public override string ToString(){return Name;}
}
public static class RetroArchLibrary {
 public static string Root(EmulatorSource s){return System.IO.Path.GetDirectoryName(s.Executable);}
 public static Dictionary<string,string> Settings(EmulatorSource s){
  string path=String.IsNullOrEmpty(s.Config)?System.IO.Path.Combine(Root(s),"retroarch.cfg"):s.Config;
  return File.Exists(path)?GameSources.Ini(path,"").GroupBy(v=>v.Key).ToDictionary(g=>g.Key,g=>g.Last().Value):new Dictionary<string,string>();
 }
 public static string ResolvePath(EmulatorSource s,string value){
  if(String.IsNullOrWhiteSpace(value)||value=="default"||value=="DETECT")return "";
  value=Environment.ExpandEnvironmentVariables(value).Replace('/',System.IO.Path.DirectorySeparatorChar);
  if(value.StartsWith(":\\"))value=System.IO.Path.Combine(Root(s),value.Substring(2));
  return System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(value)?value:System.IO.Path.Combine(Root(s),value));
 }
 public static string Folder(EmulatorSource s,string key,string fallback){var cfg=Settings(s);string value;return ResolvePath(s,cfg.TryGetValue(key,out value)&&value!="default"&&!String.IsNullOrWhiteSpace(value)?value:fallback);}
 public static string Core(EmulatorSource s,string value){
  if(String.IsNullOrWhiteSpace(value)||value=="DETECT")return "";
  string candidate=ResolvePath(s,value);
  if(File.Exists(candidate)&&candidate.EndsWith("_libretro.dll",StringComparison.OrdinalIgnoreCase))return candidate;
  candidate=System.IO.Path.Combine(Folder(s,"libretro_directory","cores"),System.IO.Path.GetFileName(value.Replace('/', '\\')));
  return File.Exists(candidate)&&candidate.EndsWith("_libretro.dll",StringComparison.OrdinalIgnoreCase)?candidate:"";
 }
 public static List<RetroCore> Cores(EmulatorSource s){
  string folder=Folder(s,"libretro_directory","cores");if(!Directory.Exists(folder))return new List<RetroCore>();
  return Directory.GetFiles(folder,"*_libretro.dll").Select(p=>new RetroCore{Path=p,Name=Info(s,p,"display_name",System.IO.Path.GetFileNameWithoutExtension(p))}).OrderBy(c=>c.Name).ToList();
 }
 static string Info(EmulatorSource s,string core,string key,string fallback){
  if(String.IsNullOrEmpty(core))return fallback;
  string path=System.IO.Path.Combine(Folder(s,"libretro_info_path","info"),System.IO.Path.GetFileNameWithoutExtension(core)+".info");
  if(!File.Exists(path))return fallback;return GameSources.Ini(path,"").Where(v=>v.Key==key).Select(v=>v.Value).LastOrDefault()??fallback;
 }
 public static string Platform(EmulatorSource s,string database,string core){
  string system=System.IO.Path.GetFileNameWithoutExtension(database??"");
  if(String.IsNullOrEmpty(system)||system.StartsWith("content_"))system=Info(s,core,"systemname",s.Platform);
  if(system=="Sony - PlayStation"||system=="Sony PlayStation")return "PlayStation";
  if(system=="Sony - PlayStation 2")return "PlayStation 2";
  if(system=="Nintendo - Nintendo 64")return "Nintendo 64";
  if(system.StartsWith("Nintendo - "))return system.Substring(11);
  if(system.StartsWith("Sega - "))return "Sega "+system.Substring(7);
  return String.IsNullOrWhiteSpace(system)?"Other":system;
 }
 public static string PhysicalPath(string content){if(File.Exists(content))return content;int hash=(content??"").IndexOf('#');return hash<0?content:content.Substring(0,hash);}
 public static bool ContentExists(string content){return File.Exists(PhysicalPath(content));}
 public static string Arguments(EmulatorSource s,string core,string content){
  return (File.Exists(s.Config)?"-c "+GameSources.Quote(s.Config)+" ":"")+"-L "+GameSources.Quote(core)+" "+GameSources.Quote(content);
 }
 static string Content(EmulatorSource s,string path,string oldBase){
  int split=path.IndexOf('#');string member=split<0?"":path.Substring(split),file=split<0?path:path.Substring(0,split);
  string resolved=ResolvePath(s,file);var cfg=Settings(s);string browser;
  if(!String.IsNullOrEmpty(oldBase)&&cfg.TryGetValue("rgui_browser_directory",out browser)&&browser!="default"){
   string old=ResolvePath(s,oldBase).TrimEnd('\\')+"\\",current=ResolvePath(s,browser);
   if(!String.IsNullOrEmpty(current)&&resolved.StartsWith(old,StringComparison.OrdinalIgnoreCase))resolved=System.IO.Path.Combine(current,resolved.Substring(old.Length));
  }
  return resolved+member;
 }
 static RetroPlaylist ReadPlaylist(string file){
  if(new FileInfo(file).Length>16*1024*1024)throw new Exception("Playlist is larger than 16 MB.");
  string text=File.ReadAllText(file);if(text.TrimStart('\uFEFF',' ','\r','\n','\t').StartsWith("{"))return new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=16*1024*1024}.Deserialize<RetroPlaylist>(text);
  string[] lines=File.ReadAllLines(file);if(lines.Length%6!=0)throw new Exception("Unrecognized playlist format.");var result=new RetroPlaylist();
  for(int i=0;i<lines.Length;i+=6)result.items.Add(new RetroItem{path=lines[i],label=lines[i+1],core_path=lines[i+2],db_name=lines[i+5]});return result;
 }
 public static List<FoundGame> Find(EmulatorSource source,List<string> errors){
  var files=new List<string>();var result=new List<FoundGame>();string folder=Folder(source,"playlist_directory","playlists");
  if(Directory.Exists(folder))files.AddRange(Directory.GetFiles(folder,"*.lpl"));else errors.Add("RetroArch playlist folder unavailable: "+folder);
  var cfg=Settings(source);foreach(string key in new[]{"content_history_path","content_favorites_path"}){string value;if(cfg.TryGetValue(key,out value)){string p=ResolvePath(source,value);if(File.Exists(p))files.Add(p);}}
  foreach(var extra in source.Folders){var extraFiles=new List<string>();GameSources.Walk(extra.Path,extra.Recursive,extraFiles,errors);files.AddRange(extraFiles.Where(p=>System.IO.Path.GetExtension(p).Equals(".lpl",StringComparison.OrdinalIgnoreCase)));}
  foreach(string file in files.Distinct(StringComparer.OrdinalIgnoreCase))try{
   var list=ReadPlaylist(file);if(list==null||list.items==null)throw new Exception("Playlist has no items array.");
   foreach(var item in list.items)try{
    if(item==null||String.IsNullOrWhiteSpace(item.path))continue;
    if(!String.IsNullOrEmpty(item.subsystem_ident)){errors.Add("RetroArch multi-file subsystem entry needs a manual shortcut: "+item.label);continue;}
    if(item.path=="DETECT"||item.core_path=="builtin"||item.core_path=="virtual")continue;
    string content=Content(source,item.path,list.base_content_directory);
    if(!ContentExists(content)){errors.Add("RetroArch game unavailable: "+item.path);continue;}
    string core=Core(source,item.core_path);if(core=="")core=Core(source,list.default_core_path);if(core=="")core=Core(source,source.CorePath);
    string db=String.IsNullOrEmpty(item.db_name)?System.IO.Path.GetFileName(file):item.db_name;
    result.Add(new FoundGame{Source=source,Path=content,Title=String.IsNullOrEmpty(item.label)?System.IO.Path.GetFileNameWithoutExtension(content):item.label,Platform=Platform(source,db,core),CorePath=core,Database=db,Label=item.label});
   }catch(Exception e){errors.Add("RetroArch playlist entry: "+e.Message);}
  }catch(Exception e){errors.Add(System.IO.Path.GetFileName(file)+": "+e.Message);}
  // Optional manual game folders use the explicitly selected core and its extensions.
  string folderCore=Core(source,source.CorePath);
  if(source.Folders.Count>0&&folderCore!=""){
   var extensions=new HashSet<string>(Info(source,folderCore,"supported_extensions","").Split('|').Where(e=>e.Length>0).Select(e=>"."+e),StringComparer.OrdinalIgnoreCase);
   if(extensions.Count==0)errors.Add("RetroArch core information is missing; add games individually with Add RetroArch Game.");
   else {extensions.Add(".zip");extensions.Add(".7z");var candidates=new List<string>();foreach(var f in source.Folders)GameSources.Walk(f.Path,f.Recursive,candidates,errors);
    foreach(string path in GameSources.Unreferenced(candidates.Where(p=>extensions.Contains(System.IO.Path.GetExtension(p))).ToList(),errors))result.Add(new FoundGame{Source=source,Path=path,Title=System.IO.Path.GetFileNameWithoutExtension(path),Platform=Platform(source,"",folderCore),CorePath=folderCore});
   }
  }else if(source.Folders.Count>0)errors.Add("Choose a default RetroArch core to scan game folders; playlists use their assigned cores.");
  var unique=result.GroupBy(g=>g.Path,StringComparer.OrdinalIgnoreCase).Select(g=>g.FirstOrDefault(i=>!String.IsNullOrEmpty(i.CorePath))??g.First()).ToList();
  int unassigned=unique.Count(g=>String.IsNullOrEmpty(g.CorePath));if(unassigned>0)errors.Add(unassigned+" RetroArch game(s) need a core. Use Edit selected game to choose one.");
  return unique;
 }
 public static void Apply(Game game,FoundGame item){
  game.RetroDatabase=item.Database??"";game.RetroLabel=item.Label??item.Title??"";
  if(!game.CoreOverride)game.CorePath=item.CorePath??"";
  game.LaunchArguments=Arguments(item.Source,game.CorePath,item.Path);
 }
 public static void Prepare(Store store,Game game){
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="RetroArch");if(source==null)return;
  string core=Core(source,game.CorePath);if(core==""&&!game.CoreOverride)core=Core(source,source.CorePath);
  if(core=="")throw new Exception("Choose an installed RetroArch core in Library → Edit selected game. Cores can be installed in RetroArch's Core Downloader.");
  if(!ContentExists(game.GamePath))throw new Exception("The game file is missing: "+game.GamePath);
  game.CorePath=core;game.LaunchArguments=Arguments(source,core,game.GamePath);
 }
 static string ThumbnailName(string value){foreach(char c in "&*/:`<>?\\|\"")value=value.Replace(c,'_');return value;}
 public static CoverResult Cover(Store store,Game game,CoverChoice choice){
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="RetroArch");
  if(source==null)return new CoverResult{Emulator="RetroArch",Message="Choose a RetroArch image manually or use Y2Kstation Covers."};
  string root=Folder(source,"thumbnails_directory","thumbnails"),db=System.IO.Path.GetFileNameWithoutExtension(game.RetroDatabase??"");
  if(String.IsNullOrEmpty(db)||db=="."||db=="..")return new CoverResult{Emulator="RetroArch",Message="No playlist artwork category is known. Choose the image manually or use Y2Kstation Covers."};
  string filename=System.IO.Path.GetFileNameWithoutExtension(game.GamePath??"");
  var keys=new[]{choice.MatchKey,filename,game.RetroLabel,game.Title}.Where(k=>!String.IsNullOrWhiteSpace(k)).Select(ThumbnailName).Distinct().ToList();
  foreach(string kind in new[]{"Named_Boxarts","Named_Snaps","Named_Titles"})foreach(string key in keys)foreach(string ext in new[]{".png",".jpg",".jpeg",".bmp"}){
   string path=System.IO.Path.Combine(root,db,kind,key+ext);if(File.Exists(path))try{ArtFinder.Decode(path);return new CoverResult{Path=path,Emulator="RetroArch",Message="Matched RetroArch artwork."};}catch{}
  }
  return new CoverResult{Emulator="RetroArch",Message="No downloaded RetroArch thumbnail matched. Choose an image manually or use Y2Kstation Covers."};
 }
}
}
