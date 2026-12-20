using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Y2Kstation {
// Read only the scalar path settings written by xemu. Never rewrite its TOML,
// BIOS, HDD, EEPROM, graphics settings or controller configuration.
public static class XemuLibrary {
 public static List<string> ConfigPaths(string executable,string roaming){
  return new List<string>{Path.Combine(Path.GetDirectoryName(executable),"xemu.toml"),Path.Combine(roaming,"xemu","xemu","xemu.toml")};
 }
 public static List<string> ConfigCandidates(string executable){
  // Portable configuration wins even when it contains no games directory.
  return ConfigPaths(executable,Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)).Where(File.Exists).Take(1).ToList();
 }
 public static string ReadString(string file,string section,string key){
  string group="",result="";
  foreach(string line in File.ReadLines(file)){
   string s=line.Trim();if(s.Length==0||s[0]=='#')continue;
   var header=Regex.Match(s,@"^\[([^\]]+)\]\s*(?:#.*)?$");
   if(header.Success){group=header.Groups[1].Value.Trim();continue;}
   if(group!=section)continue;int equals=s.IndexOf('=');if(equals<0||s.Substring(0,equals).Trim()!=key)continue;
   result=StringValue(s.Substring(equals+1).Trim());
  }
  return result;
 }
 static string StringValue(string value){
  if(value.Length<2||(value[0]!='\''&&value[0]!='"'))throw new FormatException("Expected a quoted path in xemu settings.");
  char quote=value[0];var text=new StringBuilder();
  for(int i=1;i<value.Length;i++){
   char c=value[i];if(c==quote){string rest=value.Substring(i+1).Trim();if(rest.Length>0&&!rest.StartsWith("#"))throw new FormatException("Unsupported xemu path setting.");return text.ToString();}
   if(c=='\\'&&quote=='"'){
    if(++i>=value.Length)break;c=value[i];
    switch(c){case '"':case '\\':text.Append(c);break;case 'b':text.Append('\b');break;case 't':text.Append('\t');break;case 'n':text.Append('\n');break;case 'f':text.Append('\f');break;case 'r':text.Append('\r');break;
     case 'u':case 'U':int digits=c=='u'?4:8;if(i+digits>=value.Length)throw new FormatException("Incomplete xemu path escape.");int code=Int32.Parse(value.Substring(i+1,digits),System.Globalization.NumberStyles.HexNumber);text.Append(Char.ConvertFromUtf32(code));i+=digits;break;
     default:throw new FormatException("Unsupported escape in xemu path setting.");}
   }else text.Append(c);
  }
  throw new FormatException("Unclosed xemu path setting.");
 }
 static string ResolvePath(EmulatorSource source,string value){
  // Station launches from the emulator directory, matching relative CLI paths.
  return Path.GetFullPath(Path.IsPathRooted(value)?value:Path.Combine(Path.GetDirectoryName(source.Executable),value));
 }
 public static List<GameFolder> ReadFolders(EmulatorSource source){
  string folder=ReadString(source.Config,"general","games_dir");
  if(String.IsNullOrWhiteSpace(folder)){
   // Older xemu versions only remember the inserted disc. Use its containing
   // folder; never scan the BIOS/HDD paths as a game library.
   string disc=ReadString(source.Config,"sys.files","dvd_path");
   if(!String.IsNullOrWhiteSpace(disc))folder=Path.GetDirectoryName(ResolvePath(source,disc));
  }
  return String.IsNullOrWhiteSpace(folder)?new List<GameFolder>():new List<GameFolder>{new GameFolder{Path=ResolvePath(source,folder),Recursive=true,FromEmulator=true}};
 }
 public static string Arguments(EmulatorSource source,string game){
  return (String.IsNullOrWhiteSpace(source.Config)?"":"-config_path "+LaunchOptions.Quote(source.Config)+" ")+"-dvd_path "+LaunchOptions.Quote(game);
 }
 public static string Title(string file){string title=Path.GetFileNameWithoutExtension(file);return title.EndsWith(".xiso",StringComparison.OrdinalIgnoreCase)?title.Substring(0,title.Length-5):title;}
 public static void Validate(Store store,Game game){
  var source=store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="xemu");
  if(source!=null&&String.Equals(game.Target,source.Executable,StringComparison.OrdinalIgnoreCase)&&!String.IsNullOrWhiteSpace(source.Config)&&!File.Exists(source.Config))throw new Exception("The selected xemu settings file is missing. Repair it in Library → Game Sources: "+source.Config);
 }
}
}
