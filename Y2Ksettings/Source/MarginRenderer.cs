using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

namespace SenSui {
internal enum MarginRendering { Sharp, Smooth }
internal static class MarginRenderer {
 // Operates on the entire selected-display capture, not a viewer surface.
 // Integer destination coordinates and Half pixel centers avoid fractional
 // positioning. Shrinking still discards samples; it is not lossless 1:1.
 internal static void Draw(Graphics graphics,Bitmap desktop,Insets margins,MarginRendering rendering) {
  Rectangle destination=margins.Destination(desktop.Size);
  graphics.Clear(Color.Black);
  if(destination==new Rectangle(Point.Empty,desktop.Size)) {
   graphics.DrawImageUnscaled(desktop,0,0);return;
  }
  graphics.InterpolationMode=rendering==MarginRendering.Smooth
   ?InterpolationMode.HighQualityBilinear:InterpolationMode.NearestNeighbor;
  graphics.PixelOffsetMode=PixelOffsetMode.Half;
  graphics.DrawImage(desktop,destination,new Rectangle(Point.Empty,desktop.Size),GraphicsUnit.Pixel);
 }
 internal static MarginRendering Load(string path) {
  try{return File.Exists(path)&&File.ReadAllText(path).Trim()=="Smooth"?MarginRendering.Smooth:MarginRendering.Sharp;}
  catch(IOException){return MarginRendering.Sharp;}
  catch(UnauthorizedAccessException){return MarginRendering.Sharp;}
 }
 internal static void Save(string path,MarginRendering rendering) {
  Directory.CreateDirectory(Path.GetDirectoryName(path)!);
  var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{File.WriteAllText(temp,rendering.ToString());File.Move(temp,path,true);}
  finally{if(File.Exists(temp))File.Delete(temp);}
 }
}
}
