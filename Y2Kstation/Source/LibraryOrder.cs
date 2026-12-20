using System;
using System.Collections.Generic;
using System.Linq;

namespace Y2Kstation {
public static class LibraryOrder {
 public static string SourceLabel(Game game,Library library){return SteamLibrary.Is(game)?"Steam":Group(game,library)=="PC"?"PC game":game.Backend;}
 // Group by system, not emulator installation: RMG and RMG-K belong together.
 // Keep saved labels/metadata unchanged; aliases affect only the ordering key.
 public static string Platform(string value){
  string s=(value??"").Trim();
  switch(s.ToLowerInvariant()){
   case "pc":case "windows":case "windows pc":case "windows game":case "pc game":case "steam":return "PC";
   case "ps1":case "psx":case "playstation 1":case "playstation":return "PlayStation";
   case "ps2":case "playstation 2":return "PlayStation 2";
   case "ps3":case "playstation 3":return "PlayStation 3";
   case "n64":case "nintendo 64":return "Nintendo 64";
   case "gc":case "gamecube":case "nintendo gamecube":return "GameCube";
   case "wii":case "nintendo wii":return "Wii";
   case "":case "other":case "unknown":return "Other";
   default:return s;
  }
 }
 public static string Group(Game game,Library library){
  if(SteamLibrary.Is(game))return "PC";
  string platform=Platform(game.Platform);if(platform!="Other")return platform;
  var source=library.Sources.FirstOrDefault(s=>s.Id==game.SourceId);
  if(source!=null&&Platform(source.Platform)!="Other")return Platform(source.Platform);
  string emulator=source==null?game.Backend:source.Emulator;
  switch((emulator??"").ToLowerInvariant()){
   case "duckstation":return "PlayStation";
   case "rpcs3":return "PlayStation 3";
   case "pcsx2":return "PlayStation 2";
   case "rmg":case "rmg-k":return "Nintendo 64";
   case "xemu":return "Xbox";
   case "xenia":return "Xbox 360";
   case "steam":return "PC";
   default:return "Other"; // Multi-system emulators need the per-game platform.
  }
 }
 public static List<Game> Games(Library library){
  return library.Games.OrderBy(g=>Group(g,library)=="Other"?1:0)
   .ThenBy(g=>Group(g,library),StringComparer.OrdinalIgnoreCase)
   .ThenBy(g=>g.Title,StringComparer.OrdinalIgnoreCase)
   .ThenBy(g=>g.Id,StringComparer.Ordinal).ToList();
 }
}
}
