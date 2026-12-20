using System.IO;

namespace Y2Kstation {
public static class MenuSounds {
 public const string SelectFile="select-steel-v1.wav",BackFile="back-steel-v1.wav";
 public static void Ensure(string root){
  Extract(root,SelectFile,"SelectMenu");Extract(root,BackFile,"BackMenu");
 }
 static void Extract(string root,string file,string resource){
  string path=Path.Combine(root,file);if(File.Exists(path))return;
  using(var source=typeof(MenuSounds).Assembly.GetManifestResourceStream("Y2Kstation."+resource+".wav")){
   if(source==null)throw new FileNotFoundException("A menu sound is missing from this build.");
   using(var target=File.Create(path))source.CopyTo(target);
  }
 }
}
}
