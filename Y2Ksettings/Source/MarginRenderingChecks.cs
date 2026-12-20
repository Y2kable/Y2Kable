using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SenSui;

internal static class MarginRenderingChecks {
 internal static void Run() {
  var lines=new List<string>();
  void Check(bool value,string name){lines.Add((value?"PASS ":"FAIL ")+name);if(!value)throw new Exception(name);}
  Directory.CreateDirectory(AppPaths.Root);
  try {
   int[] palette={0xff00ff,0x00ffff,0xffff00,0xffffff,0x00ff00,0x0000ff,0xff0000};
   var colors=new HashSet<int>(palette);
   foreach(var size in new[]{new Size(640,480),new Size(800,600),new Size(1920,1080)}) {
    using var source=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb);
    var data=source.LockBits(new Rectangle(Point.Empty,size),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
    var pixels=new byte[data.Stride*size.Height];
    for(int y=0;y<size.Height;y++)for(int x=0;x<size.Width;x++){int rgb=palette[(x*3+y*5)%palette.Length],at=y*data.Stride+x*4;pixels[at]=(byte)rgb;pixels[at+1]=(byte)(rgb>>8);pixels[at+2]=(byte)(rgb>>16);pixels[at+3]=255;}
    Marshal.Copy(pixels,0,data.Scan0,pixels.Length);source.UnlockBits(data);
    using var output=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb);using var g=Graphics.FromImage(output);
    foreach(var margins in new[]{new Insets{Left=0},new Insets{Left=10},new Insets{Left=0,Right=37},new Insets{Left=0,Top=11},new Insets{Left=0,Bottom=23},new Insets{Left=17,Right=11,Top=7,Bottom=9},new Insets{Left=size.Width-32,Bottom=size.Height-32}}) {
     MarginRenderer.Draw(g,source,margins,MarginRendering.Sharp);g.Flush();var actual=Bytes(output);var rect=margins.Destination(size);int outside=0,blended=0,inside=0;
     for(int y=0;y<size.Height;y++)for(int x=0;x<size.Width;x++){int at=(y*size.Width+x)*4,rgb=actual[at]|actual[at+1]<<8|actual[at+2]<<16;if(rect.Contains(x,y)){inside++;if(!colors.Contains(rgb))blended++;}else if(rgb!=0)outside++;}
     Check(blended==0,$"{size}: Sharp adds no blended colors, {margins}");
     Check(outside==0&&inside==rect.Width*rect.Height,$"{size}: all four black strips have exact pixel bounds, {margins}");
     if(rect.Size==size)Check(actual.SequenceEqual(Bytes(source)),$"{size}: zero margins are a bit-exact unscaled copy");
    }
    if(size.Width==640) {
     var asym=new Insets{Left=17,Right=11,Top=7,Bottom=9};MarginRenderer.Draw(g,source,asym,MarginRendering.Smooth);g.Flush();var smooth=Bytes(output);int blended=0;
     for(int y=7;y<471;y++)for(int x=17;x<629;x++){int at=(y*640+x)*4;if(!colors.Contains(smooth[at]|smooth[at+1]<<8|smooth[at+2]<<16))blended++;}
     Check(blended>1000,"Previous smooth mode reproduces interpolation blending on the same source ("+blended+" pixels)");
     output.Save(Path.Combine(AppPaths.Root,"smooth-640.png"));MarginRenderer.Draw(g,source,asym,MarginRendering.Sharp);g.Flush();output.Save(Path.Combine(AppPaths.Root,"sharp-640.png"));
    }
   }
   bool rejected=false;try{new Insets{Left=609}.Destination(new Size(640,480));}catch(ArgumentException){rejected=true;}Check(rejected,"Invalid margin combinations are still rejected");
   var folder=Path.Combine(AppPaths.Root,"SenSuiMargin");Directory.CreateDirectory(folder);var settings=Path.Combine(folder,"settings.txt");
   const string original="Target=fixture\nLeft=13\nRight=7\nTop=3\nBottom=5\n";File.WriteAllText(settings,original);
   var renderFile=Path.Combine(folder,"rendering.txt");Check(MarginRenderer.Load(renderFile)==MarginRendering.Sharp,"Existing settings default to Sharp without changing edge values");
   MarginRenderer.Save(renderFile,MarginRendering.Smooth);Check(MarginRenderer.Load(renderFile)==MarginRendering.Smooth,"Previous rendering choice can be saved and restored");
   MarginRenderer.Save(renderFile,MarginRendering.Sharp);
   foreach(var size in new[]{new Size(640,480),new Size(800,600),new Size(1920,1080)}) {
    using var form=new MapperForm{Size=size,StartPosition=FormStartPosition.Manual,Location=new Point(0,0)};
    var tabs=form.Controls.OfType<TabControl>().Single();var page=tabs.TabPages.Cast<TabPage>().Single(p=>p.Text=="Margin settings");
    form.Show();tabs.SelectedTab=page;Application.DoEvents();
    var scroll=page.Controls.OfType<Panel>().Single(p=>p.Name=="AccessiblePageScroll");var margins=scroll.Controls.OfType<MarginControl>().Single();
    var fields=margins.Controls.OfType<NumericUpDown>().ToArray();Check(fields.Select(c=>(int)c.Value).SequenceEqual(new[]{13,7,3,5}),$"{size}: four independent saved edges retained");
    var choice=(ComboBox)margins.Controls["MarginRendering"]!;choice.SelectedIndex=1;choice.SelectedIndex=0;
    Check(File.ReadAllText(settings)==original,$"{size}: changing rendering does not rewrite original margin settings");
    var restore=(Button)margins.Controls["RestoreDesktop"]!;restore.PerformClick();
    Check(!margins.Controls.OfType<Label>().Any(l=>l.Text.StartsWith("On ")),$"{size}: restore control leaves desktop overlay off");
    using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(AppPaths.Root,$"margin-ui-{size.Width}.png"));}
    foreach(var name in new[]{"MarginRendering","ApplyMargins","RestoreDesktop","ResumeMargins"}) {
     var control=margins.Controls[name]!;scroll.AutoScrollPosition=new Point(Math.Max(0,control.Right-scroll.ClientSize.Width+8),Math.Max(0,control.Bottom-scroll.ClientSize.Height+8));Application.DoEvents();
     var bounds=scroll.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
     Check(bounds.Top>=0&&bounds.Bottom<=scroll.ClientSize.Height&&bounds.Left>=0&&bounds.Right<=scroll.ClientSize.Width,$"{size}: {name} accessible by scrolling");
    }
    Check(!margins.Controls.OfType<NumericUpDown>().Any(n=>n.Bounds.IntersectsWith(choice.Bounds)),$"{size}: fields and rendering selector do not overlap");form.Dispose();
   }
  }catch(Exception ex){lines.Add("FAIL "+ex);Environment.ExitCode=1;}
  File.WriteAllLines(Path.Combine(AppPaths.Root,"margin-results.txt"),lines);
 }
 static byte[] Bytes(Bitmap image){var data=image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);try{var bytes=new byte[data.Stride*image.Height];Marshal.Copy(data.Scan0,bytes,0,bytes.Length);return bytes;}finally{image.UnlockBits(data);}}
}
