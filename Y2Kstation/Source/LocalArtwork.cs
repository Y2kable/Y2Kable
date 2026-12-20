using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Y2Kstation {
public class ArtworkItem {
 public string Path{get;set;}public string Name{get;set;}public string Location{get;set;}public string Size{get;set;}public BitmapSource Thumbnail{get;set;}
 public int Width,Height,Score;
}
public static class LocalArtwork {
 public const string Filter="Images|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.ico;*.gif;*.tif;*.tiff;*.wdp|All files|*.*";
 public static bool Supported(string path){return new[]{".png",".jpg",".jpeg",".bmp",".webp",".ico",".gif",".tif",".tiff",".wdp"}.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());}
 public static string InitialFolder(Store store,Game game){
  if(game!=null){foreach(string path in new[]{game.InstallDirectory,game.SteamInstallDirectory,game.GamePath,game.WorkingDirectory}){if(Directory.Exists(path))return InstallationRoot(path);if(File.Exists(path))return InstallationRoot(Path.GetDirectoryName(path));}
   var link=ShortcutInfo.ForGame(game);if(File.Exists(link.Target)){string dir=Path.GetDirectoryName(link.Target);for(int i=0;i<4&&dir!=null;i++,dir=Path.GetDirectoryName(dir))try{if(Directory.GetFiles(dir,"goggame-*.info").Length>0)return dir;}catch{}}if(Directory.Exists(link.Directory))return link.Directory;if(File.Exists(link.Target))return Path.GetDirectoryName(link.Target);
  }return Path.Combine(store.Root,"Covers");
 }
 static string InstallationRoot(string folder){string dir=folder;for(int i=0;i<4&&!String.IsNullOrEmpty(dir);i++,dir=Path.GetDirectoryName(dir))try{if(Directory.GetFiles(dir,"goggame-*.info").Length>0)return dir;}catch{}return folder;}
 public static ArtworkItem Read(string file,string root){
  // DelayCreation reads metadata without expanding the full-size source. The
  // second decoder bounds thumbnail memory even for large promotional images.
  int width,height;using(var stream=File.OpenRead(file)){var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);var frame=decoder.Frames.OrderByDescending(f=>(long)f.PixelWidth*f.PixelHeight).First();width=frame.PixelWidth;height=frame.PixelHeight;}
  if(width<=0||height<=0||(long)width*height>100000000)throw new InvalidDataException("Image dimensions are too large or invalid.");
  BitmapSource thumb;if(Path.GetExtension(file).Equals(".ico",StringComparison.OrdinalIgnoreCase)){
   var frame=ArtFinder.Decode(file);double scale=Math.Min(1,160.0/Math.Max(frame.PixelWidth,frame.PixelHeight));
   thumb=scale<1?new TransformedBitmap(frame,new System.Windows.Media.ScaleTransform(scale,scale)):frame;thumb.Freeze();
  }else using(var stream=File.OpenRead(file)){
   var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.DecodePixelWidth=160;bitmap.EndInit();bitmap.Freeze();thumb=bitmap;
  }
  return new ArtworkItem{Path=file,Name=Path.GetFileName(file),Location=LocalLibraries.Relative(root,Path.GetDirectoryName(file)),Size=width+" \u00d7 "+height,Width=width,Height=height,Thumbnail=thumb,Score=Score(file,root,width,height)};
 }
 public static int NameScore(string file){string name=Path.GetFileNameWithoutExtension(file);int score=0;
  if(Regex.IsMatch(name,"cover|box.?art|poster",RegexOptions.IgnoreCase))score+=70;
  else if(Regex.IsMatch(name,"artwork|splash|banner|header|capsule",RegexOptions.IgnoreCase))score+=55;
  else if(Regex.IsMatch(name,"logo|title|goggame-",RegexOptions.IgnoreCase))score+=25;
  if(Regex.IsMatch(file,@"[\\/](textures?|icons?|ui|buttons?|cursors?)[\\/]|uninstall|support|gog\.ico",RegexOptions.IgnoreCase))score-=70;return score;
 }
 public static int Score(string file,string root,int width,int height){
  int score=NameScore(file);double ratio=(double)width/height;
  if(width<160||height<100)return score-100;
  if(width>=300&&height>=200)score+=25;if(width>=600&&height>=400)score+=15;
  if(ratio>=.45&&ratio<=3)score+=15;else score-=40;
  if(LocalLibraries.Same(Path.GetDirectoryName(file),root))score+=10;
  if(Path.GetExtension(file).Equals(".ico",StringComparison.OrdinalIgnoreCase))score-=45;
  return score;
 }
 public static List<string> ImageFiles(string folder,List<string> errors,CancellationToken cancel){return LocalLibraries.Files(folder,true,errors,false,cancel).Where(Supported).OrderByDescending(NameScore).ThenBy(p=>p,StringComparer.OrdinalIgnoreCase).ToList();}
 public static CoverResult Find(Store store,Game game){
  string root=InitialFolder(store,game);bool emulator=!String.IsNullOrEmpty(Covers.Detect(game))&&!SteamLibrary.Is(game);
  // Don't treat arbitrary emulator program assets as the selected game's art.
  if(emulator)return new CoverResult{Message="No artwork found. Browse a folder or choose an image."};
  if(Directory.Exists(root)){
   var errors=new List<string>();var files=ImageFiles(root,errors,CancellationToken.None);ArtworkItem best=null;
   // Only automatic suggestions are bounded. Browse Folder can page through
   // all discovered image files regardless of names or automatic scores.
   foreach(string file in files.Take(400))try{var item=Read(file,root);if(item.Score>=60&&(best==null||item.Score>best.Score))best=item;}catch{}
   if(best!=null)return new CoverResult{Path=best.Path,Message="Found artwork in the game installation."};
   // ICO files are valid game artwork even when they have no storefront ID or
   // cover-style filename. Prefer them after larger artwork, before EXE icons.
   var icons=new List<ArtworkItem>();
   foreach(string icon in files.Where(f=>Path.GetExtension(f).Equals(".ico",StringComparison.OrdinalIgnoreCase)&&!Regex.IsMatch(Path.GetFileNameWithoutExtension(f),@"^(unins.*|uninstall.*|setup.*|install.*|support.*|gog|galaxy.*|config.*|crash.*|updat.*)$",RegexOptions.IgnoreCase)).Take(400))try{icons.Add(Read(icon,root));}catch{}
   var chosen=icons.OrderByDescending(i=>IconRank(i,game,root)).FirstOrDefault();
   if(chosen!=null)return new CoverResult{Path=chosen.Path,Message="Using the installed game icon."};
  }
  string extracted=Icon(store,game);return extracted==""?new CoverResult{Message="No local artwork found. Browse a folder or choose an image."}:new CoverResult{Path=extracted,Message="Using the game's application icon."};
 }
 static int IconRank(ArtworkItem icon,Game game,string root){
  string name=Regex.Replace(Path.GetFileNameWithoutExtension(icon.Path),@"[^a-z0-9]","",RegexOptions.IgnoreCase).ToLowerInvariant();
  string title=Regex.Replace(game.Title??"",@"[^a-z0-9]","",RegexOptions.IgnoreCase).ToLowerInvariant();
  int rank=Math.Min(256,Math.Min(icon.Width,icon.Height));
  if(name.Length>2&&title.Contains(name))rank+=600;
  if(Regex.IsMatch(Path.GetFileName(icon.Path),@"^goggame-\d+\.ico$",RegexOptions.IgnoreCase))rank+=500;
  if(LocalLibraries.Same(Path.GetDirectoryName(icon.Path),root))rank+=100;
  return rank;
 }
 static string Icon(Store store,Game game){
  var link=ShortcutInfo.ForGame(game);string file=link.Target;int index=0;
  if(!String.IsNullOrWhiteSpace(link.Icon)){var m=Regex.Match(link.Icon,@"^(.*),\s*(-?\d+)$");file=m.Success?m.Groups[1].Value.Trim().Trim('"'):link.Icon.Trim('"');if(m.Success)Int32.TryParse(m.Groups[2].Value,out index);if(!File.Exists(file))file=link.Target;}
  if(!File.Exists(file))return "";
  if(Supported(file))try{ArtFinder.Decode(file);return file;}catch{return "";}
  string key=file+"|"+new FileInfo(file).LastWriteTimeUtc.Ticks+"|"+index;string hash;using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","");
  string output=Path.Combine(store.Root,"Artwork","icon-"+hash+".png");if(File.Exists(output))return output;
  var large=new IntPtr[1];var small=new IntPtr[1];try{if(ExtractIconEx(file,index,large,small,1)==0||large[0]==IntPtr.Zero)return "";
   var bitmap=Imaging.CreateBitmapSourceFromHIcon(large[0],Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(output))encoder.Save(stream);return output;
  }catch{return "";}finally{if(large[0]!=IntPtr.Zero)DestroyIcon(large[0]);if(small[0]!=IntPtr.Zero)DestroyIcon(small[0]);}
 }
 [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern uint ExtractIconEx(string file,int index,IntPtr[] large,IntPtr[] small,uint count);
 [DllImport("user32.dll")]static extern bool DestroyIcon(IntPtr icon);
}
}
