using System;
using System.IO;
using System.Linq;

namespace Y2Kstation {
// Portable mode is explicit. Never silently fall back to a different library.
public static class PortableStorage {
 public static string ResolveRoot(string applicationDirectory){
  return File.Exists(Path.Combine(applicationDirectory,"portable.txt"))
   ?Path.Combine(applicationDirectory,"Data")
   :Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kstation");
 }
 // Rebase only Station's managed files. Emulator paths, command lines, shortcut
 // contents, hardware IDs and external folders must be repaired on the new PC.
 public static void Relocate(Library library,string root){
  string old=library.StorageRoot;root=Path.GetFullPath(root);
  if(!String.IsNullOrEmpty(old)&&!String.Equals(old,root,StringComparison.OrdinalIgnoreCase)){
   foreach(var game in library.Games){
    game.Target=Managed(game.Target,old,root);game.Origin=Managed(game.Origin,old,root);
    game.Art=Managed(game.Art,old,root);
    if(game.Cover!=null){game.Cover.Location=Managed(game.Cover.Location,old,root);game.Cover.Source=Managed(game.Cover.Source,old,root);}
   }
   library.Folders=library.Folders.Select(p=>Managed(p,old,root)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
  }
  library.StorageRoot=root;
 }
 public static string Managed(string path,string oldRoot,string newRoot){
  if(String.IsNullOrEmpty(path)||String.IsNullOrEmpty(oldRoot))return path;
  foreach(string folder in new[]{"Games","Artwork","Covers","Controller","Inbox","Sounds"}){
   string prefix=Path.Combine(oldRoot,folder).TrimEnd('\\','/');
   if(String.Equals(path,prefix,StringComparison.OrdinalIgnoreCase))return Path.Combine(newRoot,folder);
   if(path.StartsWith(prefix+"\\",StringComparison.OrdinalIgnoreCase)||path.StartsWith(prefix+"/",StringComparison.OrdinalIgnoreCase))
    return Path.Combine(newRoot,folder,path.Substring(prefix.Length+1));
  }
  return path;
 }
}
}
