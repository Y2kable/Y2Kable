using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Y2Kstation {
// Read-only PCSX2 metadata. Schema reference: PCSX2 GameList.cpp, cache version 34.
public static class Pcsx2Library {
 public static List<string> Folders(Store store,Game game,string kind){
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="PCSX2");
  var configs=new List<string>();
  if(source!=null&&!String.IsNullOrWhiteSpace(source.Config))configs.Add(source.Config);
  else {
   var link=ShortcutInfo.ForGame(game);
   if(!String.IsNullOrWhiteSpace(link.Target))configs.AddRange(GameSources.ConfigCandidates(new EmulatorSource{Emulator="PCSX2",Executable=link.Target}));
  }
  var folders=new List<string>();
  foreach(string config in configs.Distinct(StringComparer.OrdinalIgnoreCase)){
   string root=Path.GetDirectoryName(config);
   if(Path.GetFileName(root).Equals("inis",StringComparison.OrdinalIgnoreCase))root=Path.GetDirectoryName(root);
   string value=File.Exists(config)?GameSources.Ini(config,"Folders").Where(k=>k.Key.Equals(kind,StringComparison.OrdinalIgnoreCase)).Select(k=>k.Value).LastOrDefault():null;
   if(String.IsNullOrWhiteSpace(value))value=kind.ToLowerInvariant();
   value=Environment.ExpandEnvironmentVariables(value);
   folders.Add(Path.GetFullPath(Path.IsPathRooted(value)?value:Path.Combine(root,value)));
  }
  if(configs.Count==0){
   var link=ShortcutInfo.ForGame(game);
   if(!String.IsNullOrWhiteSpace(link.Target))folders.Add(Path.Combine(Path.GetDirectoryName(link.Target),kind.ToLowerInvariant()));
   foreach(var parent in new[]{Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ApplicationData})folders.Add(Path.Combine(Environment.GetFolderPath(parent),"PCSX2",kind.ToLowerInvariant()));
  }
  return folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
 }
 static string ReadText(BinaryReader reader){
  uint count=reader.ReadUInt32();
  if(count>1024*1024||count>reader.BaseStream.Length-reader.BaseStream.Position)throw new InvalidDataException();
  return new UTF8Encoding(false,true).GetString(reader.ReadBytes((int)count));
 }
 public static Dictionary<string,string> ReadSerials(string cache){
  var entries=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  try {
   using(var stream=new FileStream(cache,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var reader=new BinaryReader(stream)){
    if(stream.Length>64*1024*1024||reader.ReadUInt32()!=0x45434C47||reader.ReadUInt32()!=34)return entries;
    int count=0;
    while(stream.Position<stream.Length){
     if(++count>100000)throw new InvalidDataException();
     string path=ReadText(reader),serial=ReadText(reader);
     ReadText(reader);ReadText(reader);ReadText(reader); // title, sort title, English title
     byte type=reader.ReadByte(),region=reader.ReadByte();
     reader.ReadUInt64();reader.ReadUInt64();reader.ReadUInt32(); // size, modification time, CRC
     byte rating=reader.ReadByte();
     if(type>3||region>=30||rating>6)throw new InvalidDataException();
     // Match the actual launch path, never a guessed title or another region's filename.
     if(Path.IsPathRooted(path))entries[Path.GetFullPath(path)]=type!=3&&Regex.IsMatch(serial,@"^[A-Z]{4}-[0-9]{5}$")?serial:"";
    }
   }
   return entries;
  }catch {return new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);}
 }
 public static string Serial(Store store,Game game,IEnumerable<string> gamePaths){
  var paths=gamePaths.Where(p=>!String.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
  var serials=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(string folder in Folders(store,game,"Cache")){
   var entries=ReadSerials(Path.Combine(folder,"gamelist.cache"));
   foreach(string path in paths){string serial;if(entries.TryGetValue(path,out serial)&&serial.Length>0)serials.Add(serial);}
  }
  return serials.Count==1?serials.First():"";
 }
}
}
