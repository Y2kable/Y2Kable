using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Y2Kstation {
// Read-only adapters for RPCS3's games.yml, vfs.yml and PS3 PARAM.SFO.
// Never pass a library file as --config: that would bypass per-game settings.
public static class Rpcs3Library {
 static string Root(EmulatorSource s){return Path.GetDirectoryName(s.Executable);}
 public static List<string> ConfigCandidates(EmulatorSource s){
  return new[]{"config", ""}.SelectMany(d=>new[]{"vfs.yml","games.yml","config.yml"}.Select(n=>Path.Combine(Root(s),d,n))).Where(File.Exists).ToList();
 }
 static string ConfigFile(EmulatorSource s,string name){
  if(!String.IsNullOrWhiteSpace(s.Config)){
   if(!File.Exists(s.Config))throw new FileNotFoundException("RPCS3 library/settings file is missing",s.Config);
   string sibling=Path.Combine(Path.GetDirectoryName(s.Config),name);if(File.Exists(sibling))return sibling;
  }
  return new[]{Path.Combine(Root(s),"config",name),Path.Combine(Root(s),name)}.FirstOrDefault(File.Exists);
 }
 // Only top-level scalar mappings are relevant. Reject unsupported path syntax
 // instead of interpreting YAML aliases/tags as filesystem paths.
 public static Dictionary<string,string> Mapping(string file){
  var result=new Dictionary<string,string>(StringComparer.Ordinal);
  if(String.IsNullOrEmpty(file))return result;
  if(new FileInfo(file).Length>8*1024*1024)throw new InvalidDataException("RPCS3 library file is too large.");
  foreach(string line in File.ReadLines(file)){
   if(String.IsNullOrWhiteSpace(line)||Char.IsWhiteSpace(line[0]))continue;
   string text=line.Trim();if(text.StartsWith("#")||text=="---"||text=="..."||text=="{}")continue;
   char quote='\0';int colon=-1;
   for(int i=0;i<text.Length;i++){char c=text[i];if(quote!='\0'){if(c=='\\'&&quote=='"'){i++;continue;}if(c==quote){if(quote=='\''&&i+1<text.Length&&text[i+1]=='\''){i++;continue;}quote='\0';}}else if(c=='\''||c=='"')quote=c;else if(c==':'&&(i+1==text.Length||Char.IsWhiteSpace(text[i+1]))){colon=i;break;}}
   if(colon<0)throw new InvalidDataException("Unsupported RPCS3 library mapping.");
   string value=text.Substring(colon+1).Trim();if(value.Length==0)continue;
   result[Scalar(text.Substring(0,colon).Trim())]=Scalar(value);
  }return result;
 }
 static string Scalar(string text){
  if(text.Length==0)return "";
  if(text[0]!='\''&&text[0]!='"'){
   if("&*!|>{[".IndexOf(text[0])>=0)throw new InvalidDataException("Unsupported YAML path value.");
   for(int i=0;i<text.Length;i++)if(text[i]=='#'&&(i==0||Char.IsWhiteSpace(text[i-1])))return text.Substring(0,i).TrimEnd();
   return text;
  }
  char quote=text[0];var value=new StringBuilder();
  for(int i=1;i<text.Length;i++){
   char c=text[i];if(c==quote){if(quote=='\''&&i+1<text.Length&&text[i+1]=='\''){value.Append('\'');i++;continue;}string rest=text.Substring(i+1).Trim();if(rest.Length>0&&!rest.StartsWith("#"))throw new InvalidDataException("Unsupported YAML path suffix.");return value.ToString();}
   if(c=='\\'&&quote=='"'){
    if(++i>=text.Length)break;c=text[i];switch(c){case '\\':case '"':case '/':value.Append(c);break;case 'n':value.Append('\n');break;case 'r':value.Append('\r');break;case 't':value.Append('\t');break;case 'x':case 'u':case 'U':int n=c=='x'?2:c=='u'?4:8;if(i+n>=text.Length)throw new InvalidDataException("Incomplete YAML escape.");value.Append(Char.ConvertFromUtf32(Int32.Parse(text.Substring(i+1,n),System.Globalization.NumberStyles.HexNumber)));i+=n;break;default:throw new InvalidDataException("Unsupported YAML escape.");}
   }else value.Append(c);
  }throw new InvalidDataException("Unclosed YAML string.");
 }
 static string Value(Dictionary<string,string> map,string key,string fallback){string value;return map.TryGetValue(key,out value)&&!String.IsNullOrWhiteSpace(value)?value:fallback;}
 static string Resolve(EmulatorSource source,string path,string emuDir){
  path=path.Replace("$(EmulatorDir)",emuDir.TrimEnd('\\','/')+Path.DirectorySeparatorChar);
  string full=Path.GetFullPath(Path.IsPathRooted(path)?path:Path.Combine(Root(source),path));
  return full.Length>Path.GetPathRoot(full).Length?full.TrimEnd('\\','/'):full;
 }
 public static List<GameFolder> ReadFolders(EmulatorSource source){
  var vfs=Mapping(ConfigFile(source,"vfs.yml"));string root=Root(source),emuDir=Resolve(source,Value(vfs,"$(EmulatorDir)",root),root);
  string games=Resolve(source,Value(vfs,"/games/","$(EmulatorDir)games/"),emuDir),hdd=Resolve(source,Value(vfs,"/dev_hdd0/","$(EmulatorDir)dev_hdd0/"),emuDir);
  var paths=new List<string>();
  // Missing default directories are normal in a new installation. Explicit
  // missing paths remain in the list so the scan can report them.
  if(Directory.Exists(games)||vfs.ContainsKey("/games/"))paths.Add(games);
  foreach(string child in new[]{"game","disc"}){string p=Path.Combine(hdd,child);if(Directory.Exists(p))paths.Add(p);}
  if(!Directory.Exists(hdd)&&vfs.ContainsKey("/dev_hdd0/"))paths.Add(Path.Combine(hdd,"game"));
  foreach(string entry in Mapping(ConfigFile(source,"games.yml")).Values){if(String.IsNullOrWhiteSpace(entry))continue;string path=Resolve(source,entry,emuDir);if(Path.GetFileName(path).Equals("EBOOT.BIN",StringComparison.OrdinalIgnoreCase))path=GameRoot(path);paths.Add(path);}
  return paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(p=>new GameFolder{Path=p,Recursive=true,FromEmulator=true}).ToList();
 }
 public static string GameRoot(string boot){return Path.GetDirectoryName(Path.GetDirectoryName(boot));}
 public static Dictionary<string,string> Metadata(string file){
  if(!File.Exists(file))return new Dictionary<string,string>();
  if(new FileInfo(file).Length>1024*1024)throw new InvalidDataException("PS3 metadata is too large.");
  return Metadata(File.ReadAllBytes(file));
 }
 public static Dictionary<string,string> Metadata(byte[] data){
  var result=new Dictionary<string,string>();
  using(var stream=new MemoryStream(data))using(var reader=new BinaryReader(stream)){
   if(data.Length<20||reader.ReadUInt32()!=0x46535000||reader.ReadUInt32()!=0x101)throw new InvalidDataException("Invalid PS3 metadata header.");
   long keys=reader.ReadUInt32(),values=reader.ReadUInt32(),count=reader.ReadUInt32();
   if(count>4096||20+count*16>keys||keys>values||values>data.Length)throw new InvalidDataException("Invalid PS3 metadata offsets.");
   for(int i=0;i<count;i++){
    stream.Position=20+i*16;long key=keys+reader.ReadUInt16();int format=reader.ReadUInt16();long size=reader.ReadUInt32(),capacity=reader.ReadUInt32(),offset=values+reader.ReadUInt32();
    if(key<keys||key>=values||size>capacity||offset<values||offset+capacity>data.Length)throw new InvalidDataException("Invalid PS3 metadata entry.");
    int end=(int)key;while(end<values&&data[end]!=0)end++;if(end>=values)throw new InvalidDataException("Unterminated PS3 metadata key.");
    if(format==0x204)result[Encoding.UTF8.GetString(data,(int)key,end-(int)key)]=Encoding.UTF8.GetString(data,(int)offset,(int)size).TrimEnd('\0');
   }
  }return result;
 }
 public static List<FoundGame> Find(EmulatorSource source,List<string> errors){
  if(source.FollowConfig)try{GameSources.SyncFolders(source);}catch(Exception e){errors.Add("RPCS3: "+e.Message+" (using saved folders)");}
  var result=new List<FoundGame>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var folder in source.Folders){
   var pending=new Stack<string>();pending.Push(folder.Path);
   while(pending.Count>0){string dir=pending.Pop();try{
    if(File.Exists(dir)&&Path.GetExtension(dir).Equals(".iso",StringComparison.OrdinalIgnoreCase)){AddIso(source,dir,seen,result);continue;}
    if(!Directory.Exists(dir)){errors.Add("RPCS3 game folder unavailable: "+dir);continue;}
    // A root may be scanned again recursively after a nonrecursive overlap.
    if(!visited.Add(GameSources.Normalize(dir)+"|"+folder.Recursive))continue;
    string boot=Path.Combine(dir,"USRDIR","EBOOT.BIN");
    if(File.Exists(boot)){
     var metadata=Metadata(Path.Combine(dir,"PARAM.SFO"));string category=Value(metadata,"CATEGORY","");
     if(category=="DG"||category=="HG"){
      string path=Path.GetFullPath(boot);if(seen.Add(path))result.Add(new FoundGame{Source=source,Path=path,Platform="PlayStation 3",Title=Value(metadata,"TITLE",Path.GetFileName(dir))});
     }
     continue; // Game updates/DLC are not separate launchable entries.
    }
    foreach(string file in Directory.GetFiles(dir,"*.iso"))AddIso(source,file,seen,result);
    foreach(string child in Directory.GetDirectories(dir))if((File.GetAttributes(child)&FileAttributes.ReparsePoint)==0){
     if(folder.Recursive||String.Equals(dir,folder.Path,StringComparison.OrdinalIgnoreCase)||Path.GetFileName(child).Equals("PS3_GAME",StringComparison.OrdinalIgnoreCase))pending.Push(child);
    }
   }catch(Exception e){errors.Add("RPCS3: "+dir+": "+e.Message);}}
  }return result.OrderBy(g=>g.Title,StringComparer.OrdinalIgnoreCase).ToList();
 }
 static void AddIso(EmulatorSource source,string file,HashSet<string> seen,List<FoundGame> found){
  string path=Path.GetFullPath(file);if(seen.Add(path))found.Add(new FoundGame{Source=source,Path=path,Platform="PlayStation 3",Title=Path.GetFileNameWithoutExtension(file)});
 }
 public static string Arguments(string path){return "--no-gui "+LaunchOptions.Quote(path);}
 public static string BootPath(Game game){
  if(!String.IsNullOrWhiteSpace(game.GamePath))return game.GamePath;
  var link=ShortcutInfo.ForGame(game);
  foreach(string arg in LaunchOptions.Split(link.Arguments??"")){
   if(Path.GetExtension(arg).Equals(".iso",StringComparison.OrdinalIgnoreCase)&&File.Exists(arg))return arg;
   if(Path.GetFileName(arg).Equals("EBOOT.BIN",StringComparison.OrdinalIgnoreCase)&&File.Exists(arg))return arg;
   if(Directory.Exists(arg)){foreach(string relative in new[]{"USRDIR/EBOOT.BIN","PS3_GAME/USRDIR/EBOOT.BIN"}){string file=Path.Combine(arg,relative);if(File.Exists(file))return file;}}
  }return "";
 }
 public static string Serial(Game game){string boot=BootPath(game);if(String.IsNullOrEmpty(boot)||!Path.GetFileName(boot).Equals("EBOOT.BIN",StringComparison.OrdinalIgnoreCase))return "";return Value(Metadata(Path.Combine(GameRoot(boot),"PARAM.SFO")),"TITLE_ID","");}
 public static string Serial(Store store,Game game){
  string id=Serial(game),boot=BootPath(game);if(id.Length>0||String.IsNullOrWhiteSpace(boot))return id;
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="RPCS3");
  if(source==null){var link=ShortcutInfo.ForGame(game);if(LaunchOptions.Emulator(link.Target)!="RPCS3")return "";source=new EmulatorSource{Emulator="RPCS3",Executable=link.Target};}
  // ISO metadata stays inside the disc; RPCS3's registered title ID can still
  // identify its custom icon without extracting or modifying the image.
  var ids=Mapping(ConfigFile(source,"games.yml")).Where(kv=>!String.IsNullOrWhiteSpace(kv.Value)&&String.Equals(Resolve(source,kv.Value,Root(source)),Path.GetFullPath(boot),StringComparison.OrdinalIgnoreCase)).Select(kv=>kv.Key).Distinct().ToList();
  return ids.Count==1?ids[0]:"";
 }
 public static CoverResult Cover(Store store,Game game,CoverChoice choice){
  string boot=BootPath(game),id=String.IsNullOrWhiteSpace(choice.MatchKey)?Serial(store,game):choice.MatchKey.Trim();
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId);var link=ShortcutInfo.ForGame(game);string root=Path.GetDirectoryName(source==null?link.Target:source.Executable);
  var candidates=new List<string>();if(!String.IsNullOrWhiteSpace(id)&&Regex.IsMatch(id,@"^[A-Za-z0-9_-]+$"))candidates.Add(Path.Combine(root,"Icons","game_icons",id,"ICON0.PNG"));
  if(!String.IsNullOrEmpty(boot)&&Path.GetFileName(boot).Equals("EBOOT.BIN",StringComparison.OrdinalIgnoreCase))candidates.Add(Path.Combine(GameRoot(boot),"ICON0.PNG"));
  foreach(string file in candidates.Where(File.Exists))try{ArtFinder.Decode(file);return new CoverResult{Path=file,Emulator="RPCS3",Message="Using RPCS3 game icon."};}catch{}
  return new CoverResult{Emulator="RPCS3",Message="No RPCS3 game icon found. Choose an image manually or use Y2Kstation Covers. ISO images may need a title ID or manual cover."};
 }
}
}
