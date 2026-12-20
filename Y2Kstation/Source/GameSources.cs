using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace Y2Kstation {
public class GameFolder {
 public string Path {get;set;}
 public bool Recursive {get;set;}
 public bool FromEmulator {get;set;}
 public string Kind {get{return FromEmulator?"Emulator settings":"Added here";}}
 public GameFolder(){Path="";Recursive=true;}
}
public class EmulatorSource {
 public string Id=Guid.NewGuid().ToString("N"), Emulator="DuckStation", Executable="", Config="", Platform="PlayStation";
 public bool FollowConfig=true; public string CorePath="";
 public List<GameFolder> Folders=new List<GameFolder>();
 public override string ToString(){return Emulator+" · "+Folders.Count+" folder"+(Folders.Count==1?"":"s");}
}
public class FoundGame {
 public EmulatorSource Source; public string Path; public string Title="",Platform="",CorePath="",Database="",Label="";
}
public static class GameSources {
 public static string[] Names={"DuckStation","PCSX2","RMG","RMG-K","Dolphin","xemu","RPCS3","RetroArch"};
 public static string[] Platforms={"PC","PlayStation","PlayStation 2","PlayStation 3","Nintendo 64","GameCube","Wii","Xbox","Xbox 360","Nintendo Entertainment System","Super Nintendo Entertainment System","Game Boy","Game Boy Color","Game Boy Advance","Sega Mega Drive - Genesis","Sega Saturn","Sega Dreamcast","Sony PSP","Arcade","Other"};
 public static bool IsRmg(string name){return name=="RMG"||name=="RMG-K";}
 public static string DefaultPlatform(string name){return name=="RPCS3"?"PlayStation 3":name=="RetroArch"?"Other":name=="DuckStation"?"PlayStation":name=="PCSX2"?"PlayStation 2":IsRmg(name)?"Nintendo 64":name=="xemu"?"Xbox":"GameCube";}
 public static string Normalize(string path){return System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar).ToUpperInvariant();}
 public static string EntryKey(EmulatorSource source,string path){return "scan:"+source.Id+":"+Normalize(path);}
 public static string EntryKey(Game game){if(!String.IsNullOrEmpty(game.LibraryKey)&&!System.IO.Path.GetExtension(game.Target).Equals(".lnk",StringComparison.OrdinalIgnoreCase))return "library:"+game.LibraryKey;if(SteamLibrary.Is(game))return "steam:"+game.SteamAppId;return String.IsNullOrEmpty(game.SourceId)?"manual:"+ShortcutInfo.Identity(game.Target):"scan:"+game.SourceId+":"+Normalize(game.GamePath);}
 public static List<KeyValuePair<string,string>> Ini(string file,string section){
  var list=new List<KeyValuePair<string,string>>();string group="";foreach(string line in File.ReadLines(file)){string s=line.Trim();if(s.StartsWith("[")&&s.EndsWith("]")){group=s.Substring(1,s.Length-2);continue;}if(group!=section||s.StartsWith(";")||s.StartsWith("#"))continue;int i=s.IndexOf('=');if(i<0)continue;string value=s.Substring(i+1).Trim();if(value.StartsWith("\"")&&value.EndsWith("\"")&&value.Length>=2)value=value.Substring(1,value.Length-2);list.Add(new KeyValuePair<string,string>(s.Substring(0,i).Trim(),value));}return list;
 }
 public static List<GameFolder> ReadFolders(EmulatorSource source){
  if(source.Emulator=="RPCS3")return Rpcs3Library.ReadFolders(source);
  if(source.Emulator=="RetroArch")return new List<GameFolder>(); // Playlists are read directly.
  if(!File.Exists(source.Config))throw new Exception("Emulator settings file unavailable: "+source.Config);
  if(source.Emulator=="xemu")return XemuLibrary.ReadFolders(source);
  string section=source.Emulator=="Dolphin"?"General":IsRmg(source.Emulator)?"Rosalie's Mupen GUI RomBrowser":"GameList";
  var values=Ini(source.Config,section);var folders=new List<GameFolder>();
  bool recursive=IsRmg(source.Emulator)?Value(values,"Recursive","True").Equals("True",StringComparison.OrdinalIgnoreCase):Value(values,"RecursiveISOPaths","False").Equals("True",StringComparison.OrdinalIgnoreCase);
  foreach(var kv in values){bool accept=source.Emulator=="DuckStation"||source.Emulator=="PCSX2"?kv.Key=="Paths"||kv.Key=="RecursivePaths":source.Emulator=="Dolphin"?Regex.IsMatch(kv.Key,"^ISOPath[0-9]+$"):IsRmg(source.Emulator)&&kv.Key=="Directory";if(!accept||String.IsNullOrWhiteSpace(kv.Value))continue;
   string path=Environment.ExpandEnvironmentVariables(kv.Value);if(!System.IO.Path.IsPathRooted(path))path=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source.Executable),path);
   folders.Add(new GameFolder{Path=System.IO.Path.GetFullPath(path),Recursive=(source.Emulator=="DuckStation"||source.Emulator=="PCSX2")?kv.Key=="RecursivePaths":recursive,FromEmulator=true});
  }return folders.GroupBy(f=>Normalize(f.Path)).Select(g=>new GameFolder{Path=g.First().Path,Recursive=g.Any(f=>f.Recursive),FromEmulator=true}).ToList();
 }
 static string Value(List<KeyValuePair<string,string>> values,string key,string fallback){return values.Where(v=>v.Key==key).Select(v=>v.Value).LastOrDefault()??fallback;}
 public static void SyncFolders(EmulatorSource source){var imported=ReadFolders(source);source.Folders=source.Folders.Where(f=>!f.FromEmulator).Concat(imported).GroupBy(f=>Normalize(f.Path)).Select(g=>g.First()).ToList();}
 public static List<string> ConfigCandidates(EmulatorSource source){
  if(source.Emulator=="RPCS3")return Rpcs3Library.ConfigCandidates(source);
  if(source.Emulator=="xemu")return XemuLibrary.ConfigCandidates(source.Executable);
  string exeDir=System.IO.Path.GetDirectoryName(source.Executable),local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),roam=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);var roots=new[]{exeDir,System.IO.Path.Combine(local,source.Emulator),System.IO.Path.Combine(roam,source.Emulator),System.IO.Path.Combine(docs,source.Emulator)};var list=new List<string>();
  if(source.Emulator=="DuckStation")foreach(string root in roots)list.Add(System.IO.Path.Combine(root,"settings.ini"));
  if(source.Emulator=="RetroArch")foreach(string root in roots)list.Add(System.IO.Path.Combine(root,"retroarch.cfg"));
  if(source.Emulator=="PCSX2")foreach(string root in roots){list.Add(System.IO.Path.Combine(root,"inis","PCSX2.ini"));list.Add(System.IO.Path.Combine(root,"PCSX2.ini"));}
  if(source.Emulator=="Dolphin"){list.Add(System.IO.Path.Combine(exeDir,"User","Config","Dolphin.ini"));foreach(string root in new[]{roam,docs,local})list.Add(System.IO.Path.Combine(root,"Dolphin Emulator","Config","Dolphin.ini"));}
  if(IsRmg(source.Emulator)){if(source.Emulator=="RMG-K")foreach(string root in new[]{roam,local})list.Add(System.IO.Path.Combine(root,"RMG-K","Config","mupen64plus.cfg"));list.Add(System.IO.Path.Combine(exeDir,"Config","mupen64plus.cfg"));list.Add(System.IO.Path.Combine(exeDir,"Data","mupen64plus.cfg"));foreach(string root in new[]{roam,local})list.Add(System.IO.Path.Combine(root,"RMG","Config","mupen64plus.cfg"));}
  return list.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
 }
 public static void DetectConfig(EmulatorSource source){if(source.Emulator=="RPCS3"){source.Config=ConfigCandidates(source).FirstOrDefault()??"";try{SyncFolders(source);}catch{}return;}if(source.Emulator=="xemu"){source.Config=ConfigCandidates(source).FirstOrDefault()??"";if(source.Config!="")try{SyncFolders(source);}catch{}return;}foreach(string file in ConfigCandidates(source)){source.Config=file;try{var folders=ReadFolders(source);if(folders.Count>0){source.Folders=folders;return;}}catch{}}}
 public static List<EmulatorSource> Discover(Store store){
  var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string programs=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs");
  var roots=new List<string>();foreach(string parent in new[]{programs,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)}){if(!Directory.Exists(parent))continue;try{roots.AddRange(Directory.GetDirectories(parent).Where(d=>Regex.IsMatch(System.IO.Path.GetFileName(d),"duckstation|pcsx2|dolphin|rmg|rosalie|xemu|rpcs3|retroarch",RegexOptions.IgnoreCase)));}catch{}}
  foreach(string drive in new[]{System.IO.Path.GetPathRoot(Environment.SystemDirectory)}){foreach(string name in new[]{"RetroArch-Win64","RetroArch"}){string portable=System.IO.Path.Combine(drive,name);if(Directory.Exists(portable))roots.Add(portable);}} foreach(string root in roots)try{foreach(string file in Directory.GetFiles(root,"*.exe"))paths.Add(file);}catch{}
  foreach(var game in store.Data.Games){var link=ShortcutInfo.Read(game.Target);if(File.Exists(link.Target))paths.Add(link.Target);}
  var result=new List<EmulatorSource>();foreach(string path in paths){string n=System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();string emulator=n.StartsWith("duckstation")?"DuckStation":n.StartsWith("pcsx2")?"PCSX2":n=="dolphin"?"Dolphin":n=="rmg"?"RMG":n=="rmg-k"?"RMG-K":n=="xemu"?"xemu":n=="rpcs3"?"RPCS3":n=="retroarch"?"RetroArch":null;if(emulator==null)continue;var source=new EmulatorSource{Emulator=emulator,Executable=path,Platform=DefaultPlatform(emulator)};DetectConfig(source);result.Add(source);}return result.OrderBy(s=>s.Emulator).ToList();
 }
 static HashSet<string> Extensions(string emulator){string values=emulator=="DuckStation"?".cue .chd .iso .img .bin .pbp .m3u .m3u8":emulator=="PCSX2"?".iso .chd .cso .zso .bin .gz":IsRmg(emulator)?".z64 .n64 .v64 .zip .7z":emulator=="Dolphin"?".iso .gcm .rvz .wia .wbfs .ciso .gcz .dol .elf .wad":emulator=="xemu"?".iso .xiso":".iso";return new HashSet<string>(values.Split(' '),StringComparer.OrdinalIgnoreCase);}
 public static void Walk(string folder,bool recursive,List<string> files,List<string> errors){var pending=new Stack<string>();pending.Push(folder);while(pending.Count>0){string dir=pending.Pop();try{files.AddRange(Directory.GetFiles(dir));if(recursive)foreach(string child in Directory.GetDirectories(dir))if((File.GetAttributes(child)&FileAttributes.ReparsePoint)==0)pending.Push(child);}catch(Exception e){errors.Add(dir+": "+e.Message);}}}
 public static List<FoundGame> Find(EmulatorSource source,List<string> errors){
  if(!File.Exists(source.Executable)||!System.IO.Path.GetExtension(source.Executable).Equals(".exe",StringComparison.OrdinalIgnoreCase)){errors.Add(source.Emulator+": choose its executable before scanning.");return new List<FoundGame>();}
  if(source.Emulator=="RPCS3")return Rpcs3Library.Find(source,errors);
  if(source.Emulator=="RetroArch")return RetroArchLibrary.Find(source,errors);
  if(source.FollowConfig&&!String.IsNullOrEmpty(source.Config))try{SyncFolders(source);}catch(Exception e){errors.Add(source.Emulator+": "+e.Message+" (using saved folders)");}
  var files=new List<string>();foreach(var folder in source.Folders)Walk(folder.Path,folder.Recursive,files,errors);
  var ext=Extensions(source.Emulator);var candidates=files.Where(f=>ext.Contains(System.IO.Path.GetExtension(f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();return Unreferenced(candidates,errors).Select(f=>new FoundGame{Source=source,Path=f,Title=source.Emulator=="xemu"?XemuLibrary.Title(f):""}).ToList();
 }
 public static List<string> Unreferenced(List<string> candidates,List<string> errors){
  var parts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  // Disc descriptors and playlists are launchable; their referenced tracks/discs are not extra games.
  foreach(string file in candidates.Where(f=>new[]{".cue",".m3u",".m3u8"}.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())))try{if(new FileInfo(file).Length>1024*1024)continue;foreach(string line in File.ReadLines(file)){string relative="";if(System.IO.Path.GetExtension(file).Equals(".cue",StringComparison.OrdinalIgnoreCase)){var m=Regex.Match(line,"^\\s*FILE\\s+(?:\"([^\"]+)\"|(\\S+))",RegexOptions.IgnoreCase);if(m.Success)relative=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value;}else if(!line.TrimStart().StartsWith("#"))relative=line.Trim().Trim('"');if(relative.Length>0)parts.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file),relative)));}}catch(Exception e){errors.Add("Could not read disc list "+file+": "+e.Message);}
  return candidates.Where(f=>!parts.Contains(f)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToList();
 }
 public static string Quote(string path){return "\""+path.Replace("\"","\\\"")+"\"";}
 public static string Arguments(EmulatorSource source,string game){if(source.Emulator=="RPCS3")return Rpcs3Library.Arguments(game);if(source.Emulator=="xemu")return XemuLibrary.Arguments(source,game);if(source.Emulator=="RetroArch")return RetroArchLibrary.Arguments(source,RetroArchLibrary.Core(source,source.CorePath),game);string quoted=Quote(game);return source.Emulator=="DuckStation"||source.Emulator=="PCSX2"?"-batch -- "+quoted:source.Emulator=="Dolphin"?"-b -e "+quoted:source.Emulator=="xemu"?"-dvd_path "+quoted:"-q "+quoted;}
 public static void WriteShortcut(string path,string executable,string arguments){object shell=null,link=null;try{shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));link=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{path});Action<string,object> set=(key,value)=>link.GetType().InvokeMember(key,BindingFlags.SetProperty,null,link,new object[]{value});set("TargetPath",executable);set("Arguments",arguments);set("WorkingDirectory",System.IO.Path.GetDirectoryName(executable));link.GetType().InvokeMember("Save",BindingFlags.InvokeMethod,null,link,null);}finally{if(link!=null&&Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);if(shell!=null&&Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);}}
 public static string Platform(EmulatorSource source,string path){
  if(source.Emulator!="Dolphin")return source.Platform;string ext=System.IO.Path.GetExtension(path).ToLowerInvariant();if(ext==".wad"||ext==".wbfs")return "Wii";if(ext==".gcm")return "GameCube";
  try{using(var stream=File.OpenRead(path)){byte[] header=new byte[32];if(stream.Read(header,0,32)==32){if(header[24]==0x5D&&header[25]==0x1C&&header[26]==0x9E&&header[27]==0xA3)return "Wii";if(header[28]==0xC2&&header[29]==0x33&&header[30]==0x9F&&header[31]==0x3D)return "GameCube";}}}catch{}return source.Platform;
 }
 public static int AddFound(Store store,IEnumerable<FoundGame> found,List<string> errors){
  int added=0;var items=found.ToList();var stamps=items.ToDictionary(i=>i,i=>GameRelocation.Stamp(i.Path));
  foreach(var item in items)try{
   string key=EntryKey(item.Source,item.Path);if(store.Data.Excluded.Contains(key))continue;
   string stamp=stamps[item];var existing=store.Data.Games.FirstOrDefault(g=>g.SourceId==item.Source.Id&&String.Equals(g.GamePath,item.Path,StringComparison.OrdinalIgnoreCase));
   if(existing==null&&stamp!=""&&stamps.Values.Count(v=>v==stamp)==1){
    var moved=store.Data.Games.Where(g=>g.SourceId==item.Source.Id&&g.ContentStamp==stamp&&!File.Exists(g.GamePath)&&String.Equals(System.IO.Path.GetFileName(g.GamePath),System.IO.Path.GetFileName(item.Path),StringComparison.OrdinalIgnoreCase)).ToList();
    if(moved.Count==1)existing=moved[0];
   }
   if(existing!=null){
    string previousPath=existing.GamePath;bool generated=existing.LaunchArguments==(String.IsNullOrEmpty(existing.DiscoveredArguments)?Arguments(item.Source,previousPath):existing.DiscoveredArguments);
    if(existing.Origin==previousPath)existing.Origin=item.Path;existing.GamePath=item.Path;existing.ContentStamp=stamp;
    if(existing.Target==existing.SourceExecutable){string oldEmulator=LaunchOptions.Emulator(existing.SourceExecutable);if(existing.Backend==oldEmulator)existing.Backend=item.Source.Emulator;if(existing.Cover!=null&&existing.Cover.Mode=="auto"&&existing.Cover.Emulator==oldEmulator)existing.Cover.Emulator=item.Source.Emulator;existing.Target=item.Source.Executable;existing.SourceExecutable=item.Source.Executable;
     if(item.Source.Emulator=="RetroArch")RetroArchLibrary.Apply(existing,item);else if(generated)existing.LaunchArguments=Arguments(item.Source,item.Path);
    }
    existing.DiscoveredArguments=Arguments(item.Source,item.Path);continue;
   }
   var game=new Game{Title=System.IO.Path.GetFileNameWithoutExtension(item.Path),Platform=Platform(item.Source,item.Path),Backend=item.Source.Emulator,SourceId=item.Source.Id,GamePath=item.Path,Origin=item.Path,Target=item.Source.Executable,SourceExecutable=item.Source.Executable,LaunchArguments=Arguments(item.Source,item.Path),Cover=new CoverChoice{Emulator=item.Source.Emulator},ContentStamp=stamp,DiscoveredArguments=Arguments(item.Source,item.Path)};
   if(item.Source.Emulator=="RPCS3"){game.Title=item.Title;game.Platform="PlayStation 3";}
   if(item.Source.Emulator=="xemu")game.Title=XemuLibrary.Title(item.Path);
   if(item.Source.Emulator=="RetroArch"){game.Title=item.Title;game.Platform=item.Platform;RetroArchLibrary.Apply(game,item);game.DiscoveredArguments=game.LaunchArguments;}
   store.FillArtwork(game);store.Data.Games.Add(game);added++;
  }catch(Exception e){errors.Add(item.Path+": "+e.Message);}return added;
 }
 public static int Scan(Store store,List<string> errors){int n=0;foreach(var source in store.Data.Sources)n+=AddFound(store,Find(source,errors),errors);return n;}
}

public class GameSourcesWindow:Window {
 readonly MainWindow owner;readonly Store store;ObservableCollection<EmulatorSource> sources;ListBox list;ComboBox emulator,platform;TextBox executable,config,retroCore;StackPanel retroPanel;CheckBox follow;DataGrid folders;TextBlock status;EmulatorSource current;bool loading,restore;
 public GameSourcesWindow(MainWindow parent){owner=parent;store=parent.Store;Title="Game Sources · Y2Kstation";Width=1040;Height=750;MinWidth=850;MinHeight=610;MaxHeight=SystemParameters.WorkArea.Height;Owner=parent;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Wheel.Brush("#D9DFE3");
  sources=new ObservableCollection<EmulatorSource>(Store.Json.Deserialize<List<EmulatorSource>>(Store.Json.Serialize(store.Data.Sources)));
  var root=new DockPanel{Margin=new Thickness(22),Background=Background};Content=root;var heading=new StackPanel();DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);heading.Children.Add(new TextBlock{Text="Game Sources",FontSize=27,FontWeight=FontWeights.SemiBold,Foreground=Wheel.Brush("#173B68")});heading.Children.Add(new TextBlock{Text="Use the emulator's game folders, add your own folders, or keep using manual shortcuts.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,16)});
  var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);status=new TextBlock{Text="Changes are saved when you choose Save & Scan.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,8)};bottom.Children.Add(status);var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};bottom.Children.Add(actions);actions.Children.Add(Button("Allow removed games on next scan",()=>{restore=true;status.Text="Removed entries can return on the next scan after saving.";}));actions.Children.Add(Button("Cancel",()=>Close()));actions.Children.Add(Button("Save & Scan",SaveScan));
  var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(240)});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(grid);
  var left=new DockPanel{Margin=new Thickness(0,0,18,0)};grid.Children.Add(left);var leftButtons=new StackPanel();DockPanel.SetDock(leftButtons,Dock.Bottom);left.Children.Add(leftButtons);leftButtons.Children.Add(Button("Find installed emulators",Discover));leftButtons.Children.Add(Button("Add emulator…",()=>{Commit();var s=new EmulatorSource();sources.Add(s);list.SelectedItem=s;}));leftButtons.Children.Add(Button("Remove source",()=>{if(current==null)return;sources.Remove(current);list.SelectedItem=sources.FirstOrDefault();status.Text="Source removed from this setup. Existing game entries stay in your library.";}));list=new ListBox{ItemsSource=sources,FontSize=15};left.Children.Add(list);
  var form=new StackPanel();var scroll=new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetColumn(scroll,1);grid.Children.Add(scroll);
  form.Children.Add(Label("Emulator"));emulator=new ComboBox{ItemsSource=GameSources.Names,Padding=new Thickness(6)};form.Children.Add(emulator);
  form.Children.Add(Label("Emulator application (.exe)"));executable=new TextBox{Padding=new Thickness(6)};form.Children.Add(executable);form.Children.Add(Button("Choose emulator application…",ChooseExe));
  form.Children.Add(Label("Emulator settings / library file (optional; xemu also uses this at launch)"));config=new TextBox{Padding=new Thickness(6)};form.Children.Add(config);var configButtons=new WrapPanel();form.Children.Add(configButtons);configButtons.Children.Add(Button("Find settings",FindConfig));configButtons.Children.Add(Button("Choose settings…",ChooseConfig));configButtons.Children.Add(Button("Read game folders",ReadFolders));
  follow=new CheckBox{Content="Keep folders from emulator settings in sync when rescanning",Margin=new Thickness(0,10,0,5)};form.Children.Add(follow);
  retroPanel=new StackPanel{Visibility=Visibility.Collapsed};form.Children.Add(retroPanel);retroPanel.Children.Add(Label("Default RetroArch core (optional)"));
  retroCore=new TextBox{Padding=new Thickness(6)};retroPanel.Children.Add(retroCore);
  retroPanel.Children.Add(Button("Choose core…",()=>{Commit();if(!File.Exists(current.Executable))throw new Exception("Choose RetroArch first.");string chosen=RetroArchWindows.ChooseCore(this,current,retroCore.Text);if(chosen!=null)retroCore.Text=chosen;}));
  retroPanel.Children.Add(new TextBlock{Text="RetroArch playlists are read automatically. Their assigned cores take priority. Choose a default core for added game folders or unassigned playlist entries.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)});
  form.Children.Add(Label("Game folders"));folders=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,Height=155,SelectionMode=DataGridSelectionMode.Single,Margin=new Thickness(0,3,0,0)};folders.Columns.Add(new DataGridTextColumn{Header="Folder",Binding=new Binding("Path"),Width=new DataGridLength(1,DataGridLengthUnitType.Star),MinWidth=300});folders.Columns.Add(new DataGridCheckBoxColumn{Header="Subfolders",Width=85,Binding=new Binding("Recursive")});folders.Columns.Add(new DataGridTextColumn{Header="From",Width=120,Binding=new Binding("Kind"),IsReadOnly=true});form.Children.Add(folders);
  var folderButtons=new WrapPanel();form.Children.Add(folderButtons);folderButtons.Children.Add(Button("Add game folder…",AddFolder));folderButtons.Children.Add(Button("Remove folder",()=>{var f=folders.SelectedItem as GameFolder;if(f==null)return;Commit();current.Folders.Remove(f);current.FollowConfig=false;follow.IsChecked=false;RefreshFolders();status.Text="Folder removed. Automatic folder sync is off so it stays removed.";}));
  form.Children.Add(Label("Platform if the game type cannot be detected"));platform=new ComboBox{ItemsSource=GameSources.Platforms,IsEditable=true,Padding=new Thickness(6)};form.Children.Add(platform);form.Children.Add(new TextBlock{Text="RPCS3 scans registered games, installed games and disc folders. Install PKG games in RPCS3 first. Scans link to games where they already live. Emulator settings and game files are left in place. Add Game and Add RetroArch Game remain available for manual entries.",TextWrapping=TextWrapping.Wrap,Foreground=Wheel.Brush("#455C70"),Margin=new Thickness(0,12,0,0)});
  folders.CellEditEnding+=delegate{if(loading||current==null)return;follow.IsChecked=false;status.Text="Folder list edited. Automatic folder sync is off so your changes are kept.";};
  list.SelectionChanged+=delegate{if(loading)return;Commit();current=list.SelectedItem as EmulatorSource;loading=true;form.IsEnabled=current!=null;if(current!=null){emulator.SelectedItem=current.Emulator;executable.Text=current.Executable;config.Text=current.Config;follow.IsChecked=current.FollowConfig;platform.Text=current.Platform;retroCore.Text=current.CorePath;retroPanel.Visibility=current.Emulator=="RetroArch"?Visibility.Visible:Visibility.Collapsed;follow.Visibility=current.Emulator=="RetroArch"?Visibility.Collapsed:Visibility.Visible;RefreshFolders();}loading=false;};
  emulator.SelectionChanged+=delegate{if(loading||current==null)return;string oldEmulator=current.Emulator;current.Emulator=(string)emulator.SelectedItem;if(GameSources.IsRmg(oldEmulator)&&GameSources.IsRmg(current.Emulator))return;platform.Text=GameSources.DefaultPlatform(current.Emulator);retroPanel.Visibility=current.Emulator=="RetroArch"?Visibility.Visible:Visibility.Collapsed;follow.Visibility=current.Emulator=="RetroArch"?Visibility.Collapsed:Visibility.Visible;retroCore.Text="";config.Text="";current.Folders.Clear();RefreshFolders();};
  if(sources.Count==0)Discover();list.SelectedItem=sources.FirstOrDefault();form.IsEnabled=current!=null;
 }
 static TextBlock Label(string s){return new TextBlock{Text=s,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,9,0,5)};}
 static Button Button(string s,Action action){var b=new Button{Content=s,Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,5,7,0)};b.Click+=delegate{try{action();}catch(Exception e){MessageBox.Show(e.Message,"Game Sources",MessageBoxButton.OK,MessageBoxImage.Warning);}};return b;}
 void Commit(){if(current==null||loading)return;folders.CommitEdit(DataGridEditingUnit.Cell,true);folders.CommitEdit(DataGridEditingUnit.Row,true);current.Emulator=(string)emulator.SelectedItem??current.Emulator;current.Executable=executable.Text.Trim().Trim('"');current.Config=config.Text.Trim().Trim('"');current.Platform=String.IsNullOrWhiteSpace(platform.Text)?current.Platform:platform.Text.Trim();current.CorePath=retroCore.Text.Trim().Trim('"');current.FollowConfig=follow.IsChecked==true;}
 void RefreshFolders(){folders.ItemsSource=null;folders.ItemsSource=current==null?null:current.Folders;list.Items.Refresh();}
 void Discover(){Commit();int n=0;foreach(var s in GameSources.Discover(store)){if(sources.Any(old=>String.Equals(old.Executable,s.Executable,StringComparison.OrdinalIgnoreCase)))continue;sources.Add(s);n++;}if(current==null)list.SelectedItem=sources.FirstOrDefault();status.Text=n+" emulator(s) found. Review their game folders, then Save & Scan.";}
 void ChooseExe(){var d=new OpenFileDialog{Title="Choose the emulator you use",Filter="Emulator application|*.exe"};if(d.ShowDialog(this)!=true)return;executable.Text=d.FileName;string detected=LaunchOptions.Emulator(d.FileName);if(GameSources.Names.Contains(detected))emulator.SelectedItem=detected;FindConfig();}
 void FindConfig(){Commit();GameSources.DetectConfig(current);config.Text=current.Config;RefreshFolders();status.Text=current.Config==""?"No known settings file found. Add game folders yourself.":"Found settings: "+current.Config;}
 void ChooseConfig(){var d=new OpenFileDialog{Title="Choose emulator settings (read only)",Filter="Settings|*.ini;*.cfg;*.toml;*.yml;*.yaml|All files|*.*"};if(d.ShowDialog(this)!=true)return;config.Text=d.FileName;ReadFolders();}
 void ReadFolders(){Commit();GameSources.SyncFolders(current);follow.IsChecked=true;current.FollowConfig=true;RefreshFolders();status.Text="Read "+current.Folders.Count+" game folder(s). You can add more folders below.";}
 void AddFolder(){string initial=current.Folders.Count>0?current.Folders[0].Path:System.IO.Path.GetDirectoryName(executable.Text);string selected=FolderPicker.Show(this,"Choose a game folder for "+current.Emulator,initial);if(selected==null)return;Commit();if(!current.Folders.Any(f=>GameSources.Normalize(f.Path)==GameSources.Normalize(selected)))current.Folders.Add(new GameFolder{Path=selected});RefreshFolders();}
 void SaveScan(){Commit();foreach(var s in sources){if(GameSources.IsRmg(s.Emulator)&&GameSources.IsRmg(LaunchOptions.Emulator(s.Executable))&&s.Emulator!=LaunchOptions.Emulator(s.Executable))throw new Exception("Choose "+s.Emulator+".exe for this source, or change the emulator choice to match the application.");if(!File.Exists(s.Executable)||!System.IO.Path.GetExtension(s.Executable).Equals(".exe",StringComparison.OrdinalIgnoreCase))throw new Exception("Choose an emulator application for "+s.Emulator+".");if(s.Emulator=="RetroArch"&&!String.IsNullOrEmpty(s.CorePath)&&RetroArchLibrary.Core(s,s.CorePath)=="")throw new Exception("Choose an installed default RetroArch core or leave it blank.");foreach(var f in s.Folders){if(String.IsNullOrWhiteSpace(f.Path)||!System.IO.Path.IsPathRooted(f.Path))throw new Exception("Choose a full game-folder path for "+s.Emulator+".");}}
  var previous=store.Data.Sources;var excluded=store.Data.Excluded;try{store.Data.Sources=sources.ToList();if(restore)store.Data.Excluded=new List<string>();store.Save();}catch{store.Data.Sources=previous;store.Data.Excluded=excluded;throw;}
  string errors;int n=store.Scan(out errors);owner.Reload();owner.Surface.ClearArt();MessageBox.Show(this,"Added "+n+" game(s).\n\n"+(errors==""?"Your sources are saved. Rescan Library checks them again.":errors),"Game Sources",MessageBoxButton.OK,errors==""?MessageBoxImage.Information:MessageBoxImage.Warning);DialogResult=true;
 }
}
}
