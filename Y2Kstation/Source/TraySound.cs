using System.IO;

namespace Y2Kstation {
public static class TraySound {
 public const string FileName="step-windup-click-v2-035.wav";
 public static void Ensure(string root){
  string path=Path.Combine(root,FileName);if(File.Exists(path))return;
  using(var source=typeof(TraySound).Assembly.GetManifestResourceStream("Y2Kstation.WheelTurn.wav")){
   if(source==null)throw new FileNotFoundException("The wheel click sound is missing from this build.");
   using(var target=File.Create(path))source.CopyTo(target);
  }
 }
}
}
