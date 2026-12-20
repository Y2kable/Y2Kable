using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Y2Kstation {
public class LibraryFolder {
 public string Id=Guid.NewGuid().ToString("N"),Path="",Kind="Automatic";public bool Recursive=true;
 public List<LibraryDecision> Decisions=new List<LibraryDecision>();
 public override string ToString(){return Path+" \u00b7 "+Kind;}
}
public class LibraryDecision {public string Key="",Target="",Arguments="",Directory="";public bool Skip;}
public class LibraryCandidate {
 public string Key="",Title="",Target="",Arguments="",Directory="",Install="",Backend="PC",Shortcut="";
 public bool Confident;
 public override string ToString(){return Path.GetFileName(Target)+(Arguments.Length>0?" "+Arguments:"")+"\n"+Target;}
}
public class LibraryAmbiguity {public LibraryFolder Folder;public string Key,Title;public List<LibraryCandidate> Candidates;}
public class LibraryScanResult {public int Added;public List<string> Errors=new List<string>();public List<LibraryAmbiguity> Choices=new List<LibraryAmbiguity>();}
public static class LocalLibraries {
 public static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
 public static bool Within(string path,string root){return Same(path,root)||path.StartsWith(root.TrimEnd('\\','/')+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}
 public static string Relative(string root,string path){return Within(path,root)?path.Substring(root.TrimEnd('\\','/').Length).TrimStart('\\','/'):path;}
 public static string Canonical(string p){string full=Path.GetFullPath(p);return full.Length>Path.GetPathRoot(full).Length?full.TrimEnd('\\','/'):full;}
 public static void Migrate(Library data,string root){
  if(data.Libraries==null)data.Libraries=new List<LibraryFolder>();
  foreach(var f in data.Libraries)if(f.Decisions==null)f.Decisions=new List<LibraryDecision>();
  if(data.LibraryFoldersMigrated)return;
  foreach(string path in data.SteamFolders)AddFolder(data,path,"Steam");
  foreach(string path in data.Folders)if(!Same(path,Path.Combine(root,"Games"))&&!Same(path,Path.Combine(root,"Inbox")))AddFolder(data,path,"Automatic");
  data.LibraryFoldersMigrated=true;
 }
 public static LibraryFolder AddFolder(Library data,string path,string kind="Automatic"){
  path=Canonical(path);var existing=data.Libraries.FirstOrDefault(f=>Same(Canonical(f.Path),path));if(existing!=null)return existing;
  var folder=new LibraryFolder{Path=path,Kind=kind};data.Libraries.Add(folder);return folder;
 }
 static bool Auxiliary(string name){return Regex.IsMatch(Path.GetFileNameWithoutExtension(name),@"^(unins.*|uninstall.*|setup.*|install.*|vcredist.*|vc_redist.*|dxsetup.*|directx.*|dotnet.*|crash.*|bugreport.*|.*config(?:uration)?|config.*|.*editor|redist.*|support|register.*|updat(?:e|er).*|galaxyclient.*|goggalaxy.*|gog.*helper.*|gogdosconfig|cleanup.*|diagnostic.*)$",RegexOptions.IgnoreCase);}
 static bool SkipDirectory(string name){return Regex.IsMatch(name,@"^(\.git|\.svn|_?commonredist|redist|redistributables|directx|dotnet|__installer|installer|uninstall|support|crashreporter|tools|sdk|node_modules|windows|\$recycle.bin|system volume information)$",RegexOptions.IgnoreCase);}
 // Enumeration is shared by discovery and the visual artwork picker. Artwork
 // deliberately disables the game-utility filter: users may browse any image.
 public static List<string> Files(string folder,bool recursive,List<string> errors,bool gameFilter,CancellationToken cancel){
  var files=new List<string>();var pending=new Stack<string>();pending.Push(folder);int dirs=0;
  while(pending.Count>0){cancel.ThrowIfCancellationRequested();string dir=pending.Pop();try{
   if(++dirs>20000||files.Count>250000){errors.Add("Search limit reached in "+folder+". Choose a smaller folder to scan the rest.");break;}
   files.AddRange(System.IO.Directory.GetFiles(dir));if(recursive)foreach(string child in System.IO.Directory.GetDirectories(dir))if((File.GetAttributes(child)&FileAttributes.ReparsePoint)==0&&(!gameFilter||!SkipDirectory(Path.GetFileName(child))))pending.Push(child);
  }catch(UnauthorizedAccessException){errors.Add("Access denied: "+dir);}catch(IOException e){errors.Add(dir+": "+e.Message);}}
  return files;
 }
 static string Text(Dictionary<string,object> map,string key){object value;return map.TryGetValue(key,out value)?Convert.ToString(value):"";}
 static string SafePath(string root,string relative){if(String.IsNullOrWhiteSpace(relative))return root;string full=Canonical(Path.IsPathRooted(relative)?relative:Path.Combine(root,relative));if(!Within(full,root))throw new InvalidDataException("Game metadata points outside its installation: "+relative);return full;}
 public static List<LibraryCandidate> Gog(string file){
  if(new FileInfo(file).Length>4*1024*1024)throw new InvalidDataException("GOG installation metadata is too large.");
  var json=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=4*1024*1024};var data=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(file));
  string id=Text(data,"gameId"),parent=Text(data,"rootGameId"),root=Path.GetDirectoryName(file),title=Text(data,"name");
  if(!Regex.IsMatch(id,@"^\d+$"))throw new InvalidDataException("GOG metadata has no valid game ID.");
  if(parent!=""&&parent!=id)return new List<LibraryCandidate>(); // DLC uses the parent installation.
  object value;if(!data.TryGetValue("playTasks",out value)||!(value is IEnumerable))return new List<LibraryCandidate>();
  var choices=new List<LibraryCandidate>();foreach(object item in (IEnumerable)value){var task=item as Dictionary<string,object>;if(task==null)continue;
   string category=Text(task,"category"),type=Text(task,"type"),relative=Text(task,"path");bool primary=Same(Text(task,"isPrimary"),"True");
   if(type!="FileTask"||!(category=="game"||category=="launcher"||primary)||String.IsNullOrWhiteSpace(relative))continue;
   string target=SafePath(root,relative);if(!File.Exists(target)||!new[]{".exe",".bat",".cmd",".lnk"}.Contains(Path.GetExtension(target).ToLowerInvariant())||Auxiliary(target))continue;
   choices.Add(new LibraryCandidate{Key="gog:"+id,Title=title==""?Path.GetFileName(root):title,Target=target,Arguments=Text(task,"arguments"),Directory=SafePath(root,Text(task,"workingDir")),Install=root,Backend="GOG",Confident=primary});
  }
  var primaryTasks=choices.Where(c=>c.Confident).ToList();return primaryTasks.Count==1?primaryTasks:choices;
 }
 static string Command(string target,string args,string dir){return Canonical(target).ToUpperInvariant()+"\n"+(args??"")+"\n"+Canonical(String.IsNullOrWhiteSpace(dir)?Path.GetDirectoryName(target):dir).ToUpperInvariant();}
 static string Command(Game game){var link=ShortcutInfo.ForGame(game);return Command(link.Target,link.Arguments,link.Directory);}
 static string InstallRoot(string exe,string selected){
  string dir=Path.GetDirectoryName(exe);while(!Same(dir,selected)&&Regex.IsMatch(Path.GetFileName(dir),@"^(bin|binaries|win32|win64|x86|x64|system|release|retail|shipping)$",RegexOptions.IgnoreCase))dir=Path.GetDirectoryName(dir);
  return Within(dir,selected)?dir:selected;
 }
 static string Words(string value){return Regex.Replace(value??"",@"[^a-z0-9]","",RegexOptions.IgnoreCase).ToLowerInvariant();}
 static Dictionary<string,string> RegistryTitles(string folder){
  var titles=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var hive in new[]{Registry.LocalMachine,Registry.CurrentUser})foreach(string sub in new[]{@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"})try{using(var key=hive.OpenSubKey(sub)){if(key==null)continue;foreach(string child in key.GetSubKeyNames())try{using(var entry=key.OpenSubKey(child)){string location=Convert.ToString(entry.GetValue("InstallLocation")),name=Convert.ToString(entry.GetValue("DisplayName"));if(!String.IsNullOrWhiteSpace(location)&&!String.IsNullOrWhiteSpace(name)){location=Canonical(location.Trim('"'));if(Within(location,folder)&&!Auxiliary(name))titles[location]=name;}}}catch{}}}catch{}
  return titles;
 }
 public static List<List<LibraryCandidate>> Discover(LibraryFolder folder,List<string> steam,List<string> errors,CancellationToken cancel){
  string root=Canonical(folder.Path);var files=Files(root,folder.Recursive,errors,true,cancel);var groups=new List<List<LibraryCandidate>>();var claimed=new List<string>();
  var apps=files.Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^appmanifest_\d+\.acf$",RegexOptions.IgnoreCase)).Select(Path.GetDirectoryName).Where(p=>Same(Path.GetFileName(p),"steamapps")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
  if(folder.Kind=="Steam")try{apps.Add(SteamLibrary.Folder(root));}catch(Exception e){errors.Add(e.Message);}
  foreach(string p in apps){if(!steam.Contains(p,StringComparer.OrdinalIgnoreCase))steam.Add(p);claimed.Add(p);}
  if(folder.Kind=="Steam")return groups;
  Func<string,bool> covered=p=>claimed.Any(c=>Within(p,c));
  if(folder.Kind!="Shortcuts")foreach(string file in files.Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^goggame-\d+\.info$",RegexOptions.IgnoreCase))){cancel.ThrowIfCancellationRequested();if(covered(file))continue;try{var found=Gog(file);if(found.Count>0){groups.Add(found);claimed.Add(Path.GetDirectoryName(file));}}catch(Exception e){errors.Add(file+": "+e.Message);}}
  var shortcutCommands=new HashSet<string>(StringComparer.Ordinal);
  foreach(string file in files.Where(p=>Same(Path.GetExtension(p),".lnk"))){cancel.ThrowIfCancellationRequested();if(Auxiliary(file)||covered(file))continue;var link=ShortcutInfo.Read(file);if(String.IsNullOrWhiteSpace(link.Target)||Auxiliary(link.Target)||!Store.Supported(link.Target))continue;if(!File.Exists(link.Target)){errors.Add("Shortcut target unavailable: "+file);continue;}
   string command=Command(link.Target,link.Arguments,link.Directory);if(!shortcutCommands.Add(command))continue;
   groups.Add(new List<LibraryCandidate>{new LibraryCandidate{Key="shortcut:"+command,Title=Path.GetFileNameWithoutExtension(file),Target=file,Shortcut=file,Directory=link.Directory,Arguments=link.Arguments,Install=Path.GetDirectoryName(link.Target),Backend="Existing shortcut",Confident=true}});
  }
  foreach(string file in files.Where(p=>Same(Path.GetExtension(p),".xex")||(folder.Kind=="Shortcuts"&&new[]{".bat",".cmd"}.Contains(Path.GetExtension(p).ToLowerInvariant())))){
   if(covered(file)||Auxiliary(file))continue;
   groups.Add(new List<LibraryCandidate>{new LibraryCandidate{Key="file:"+Canonical(file).ToUpperInvariant(),Title=Store.Xex(file)&&Same(Path.GetFileNameWithoutExtension(file),"default")?Path.GetFileName(Path.GetDirectoryName(file)):Path.GetFileNameWithoutExtension(file),Target=file,Directory=Path.GetDirectoryName(file),Install=Path.GetDirectoryName(file),Backend=Store.Xex(file)?"":"PC",Confident=true}});
  }
  if(folder.Kind=="Shortcuts")return groups;
  var registry=RegistryTitles(root);
  var exes=files.Where(p=>new[]{".exe",".bat",".cmd"}.Contains(Path.GetExtension(p).ToLowerInvariant())&&!covered(p)&&!Auxiliary(p)&&LaunchOptions.Emulator(p)=="").GroupBy(p=>registry.Keys.Where(r=>Within(p,r)).OrderByDescending(r=>r.Length).FirstOrDefault()??InstallRoot(p,root),StringComparer.OrdinalIgnoreCase);
  foreach(var group in exes){
   if(groups.Any(g=>g.Any(c=>c.Shortcut!=""&&Within(ShortcutInfo.Read(c.Shortcut).Target,group.Key))))continue;
   string title;bool known=registry.TryGetValue(group.Key,out title);if(!known)title=Path.GetFileName(group.Key);var options=new List<LibraryCandidate>();
   foreach(string exe in group){string name=Path.GetFileNameWithoutExtension(exe),product="";try{product=FileVersionInfo.GetVersionInfo(exe).ProductName??"";}catch{}
    bool match=Words(name).Length>3&&(Words(title).Contains(Words(name))||Words(name).Contains(Words(title)));
    bool productMatch=Words(product).Length>3&&Words(title)==Words(product);
    options.Add(new LibraryCandidate{Key="folder:"+Canonical(group.Key).ToUpperInvariant(),Title=title,Target=exe,Directory=Path.GetDirectoryName(exe),Install=group.Key,Confident=match||productMatch||known});
   }
   // Multiple plausible launchers require a choice, even if both match the title.
   if(options.Count>0)groups.Add(options);
  }return groups;
 }
 static LibraryCandidate Choose(LibraryFolder folder,List<LibraryCandidate> candidates){
  var decision=folder.Decisions.FirstOrDefault(d=>d.Key==candidates[0].Key);if(decision!=null){if(decision.Skip)return null;var chosen=candidates.FirstOrDefault(c=>Same(c.Target,decision.Target)&&c.Arguments==decision.Arguments&&Same(c.Directory,decision.Directory));if(chosen!=null)return chosen;}
  return candidates.Count==1&&(candidates[0].Confident||candidates[0].Backend=="GOG")?candidates[0]:null;
 }
 public static int Apply(Store store,LibraryFolder folder,LibraryCandidate found){
  string key="library:"+found.Key;if(store.Data.Excluded.Contains(key))return 0;
  var old=store.Data.Games.FirstOrDefault(g=>g.LibraryKey==found.Key);
  if(old==null){var link=found.Shortcut!=""?ShortcutInfo.Read(found.Shortcut):null;string command=link!=null?Command(link.Target,link.Arguments,link.Directory):Command(found.Target,found.Arguments,found.Directory);
   old=store.Data.Games.FirstOrDefault(g=>!SteamLibrary.Is(g)&&MatchCommand(g,found,command));}
  if(old!=null){
   // Adopt existing manual entries without replacing their title/artwork/launch.
   if(old.LibraryKey==""){old.LibraryKey=found.Key;old.InstallDirectory=found.Install;if(!Same(Path.GetExtension(old.Target),".lnk")){old.DiscoveredTarget=found.Target;old.DiscoveredArguments=found.Arguments;old.DiscoveredDirectory=found.Directory;}return 0;}
   if(old.Target==old.DiscoveredTarget){old.Target=found.Target;if(old.GamePath==old.DiscoveredTarget)old.GamePath=found.Target;}
   if(old.LaunchArguments==old.DiscoveredArguments)old.LaunchArguments=found.Arguments;
   if(old.WorkingDirectory==old.DiscoveredDirectory)old.WorkingDirectory=found.Directory;
   old.DiscoveredTarget=found.Target;old.DiscoveredArguments=found.Arguments;old.DiscoveredDirectory=found.Directory;old.InstallDirectory=found.Install;return 0;
  }
  if(found.Shortcut!=""&&store.Data.Excluded.Contains("manual:"+ShortcutInfo.Identity(found.Shortcut)))return 0;
  var game=found.Shortcut!=""?store.Import(found.Shortcut,Store.Detect(found.Shortcut)):new Game{Title=found.Title,Platform=Store.Xex(found.Target)?"Xbox 360":"PC",Backend=found.Backend,Target=found.Target,LaunchArguments=found.Arguments,WorkingDirectory=found.Directory,Cover=new CoverChoice()};
  game.LibraryKey=found.Key;game.InstallDirectory=found.Install;game.DiscoveredTarget=found.Target;game.DiscoveredArguments=found.Arguments;game.DiscoveredDirectory=found.Directory;
  if(found.Shortcut=="")store.Data.Games.Add(game);store.FillArtwork(game);return 1;
 }
 static bool MatchCommand(Game game,LibraryCandidate candidate,string command){try{return Command(game)==command;}catch{return false;}}
 public static LibraryScanResult Scan(Store store,CancellationToken cancel){
  var result=new LibraryScanResult();Migrate(store.Data,store.Root);
  foreach(var folder in store.Data.Libraries){cancel.ThrowIfCancellationRequested();if(!Directory.Exists(folder.Path)){result.Errors.Add("Library unavailable; saved games kept: "+folder.Path);continue;}
   try{foreach(var choices in Discover(folder,store.Data.SteamFolders,result.Errors,cancel)){
    var existing=store.Data.Games.FirstOrDefault(g=>g.LibraryKey==choices[0].Key);
    var chosen=Choose(folder,choices);if(chosen==null&&existing!=null)chosen=choices.FirstOrDefault(c=>Same(c.Target,existing.DiscoveredTarget));
    if(chosen!=null)result.Added+=Apply(store,folder,chosen);
    else if(!folder.Decisions.Any(d=>d.Key==choices[0].Key&&d.Skip))result.Choices.Add(new LibraryAmbiguity{Folder=folder,Key=choices[0].Key,Title=choices[0].Title,Candidates=choices});
   }}catch(OperationCanceledException){throw;}catch(Exception e){result.Errors.Add(folder.Path+": "+e.Message);}
  }return result;
 }
 public static void Remember(LibraryAmbiguity choice,LibraryCandidate selected,bool skip){
  choice.Folder.Decisions.RemoveAll(d=>d.Key==choice.Key);choice.Folder.Decisions.Add(new LibraryDecision{Key=choice.Key,Skip=skip,Target=selected==null?"":selected.Target,Arguments=selected==null?"":selected.Arguments,Directory=selected==null?"":selected.Directory});
 }
}
}
