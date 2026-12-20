using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Y2Kstation {
public static class LibraryReconcile {
 public static bool ManagedShortcut(Store store,string path){
  try{return Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase)&&
   String.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(Path.Combine(store.Root,"Games")),StringComparison.OrdinalIgnoreCase);
  }catch{return false;}
 }
 static string TitleKey(string title){
  // Ignore region labels only. Disc numbers, revisions and distinct editions stay distinct.
  return Regex.Replace(Regex.Replace(title??"",@"\s*\((USA|Europe|Japan|World|Australia|Canada|Korea)\)","",RegexOptions.IgnoreCase),@"\s+"," ").Trim();
 }
 static bool ExplicitCover(Game game){return game.Cover!=null&&(game.Cover.Mode!="auto"||!String.IsNullOrWhiteSpace(game.Cover.MatchKey));}
 static Game Replacement(Store store,Game missing){
  var candidates=store.Data.Games.Where(g=>!String.IsNullOrEmpty(g.SourceId)&&File.Exists(g.Target)&&File.Exists(g.GamePath)).ToList();
  if(!String.IsNullOrEmpty(missing.GamePath))candidates=candidates.Where(g=>String.Equals(g.GamePath,missing.GamePath,StringComparison.OrdinalIgnoreCase)).ToList();
  else {
   var names=new[]{TitleKey(missing.Title),TitleKey(Path.GetFileNameWithoutExtension(missing.Target))};
   candidates=candidates.Where(g=>g.Platform==missing.Platform&&names.Any(n=>n.Length>0&&(String.Equals(n,TitleKey(g.Title),StringComparison.OrdinalIgnoreCase)||String.Equals(n,TitleKey(Path.GetFileNameWithoutExtension(g.GamePath)),StringComparison.OrdinalIgnoreCase)))).ToList();
  }
  return candidates.Count==1?candidates[0]:null;
 }
 public static int Run(Store store,List<string> errors){
  // Enumerate successfully before deciding anything is deleted. An unavailable folder
  // must not empty the library. External launchers and missing ROMs remain repairable.
  HashSet<string> files;
  try{files=new HashSet<string>(Directory.GetFiles(Path.Combine(store.Root,"Games")).Select(Path.GetFullPath),StringComparer.OrdinalIgnoreCase);}
  catch(Exception e){errors.Add("Could not check deleted shortcuts: "+e.Message);return 0;}
  int removed=0;
  foreach(var game in store.Data.Games.Where(g=>String.IsNullOrEmpty(g.SourceId)&&ManagedShortcut(store,g.Target)&&!files.Contains(Path.GetFullPath(g.Target))).ToList()){
   var replacement=Replacement(store,game);
   if(replacement!=null){
    if(ExplicitCover(game)&&!ExplicitCover(replacement)){replacement.Cover=game.Cover.Copy();replacement.Art=game.Art;}
    if(store.Data.Selected==game.Id)store.Data.Selected=replacement.Id;
   }
   store.Data.Games.Remove(game);removed++;
   if(store.Data.Selected==game.Id)store.Data.Selected="";
  }
  // Removing a shortcut is not an exclusion of its emulator-discovered game.
  return removed;
 }
}
}
