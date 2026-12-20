using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Y2Kstation {
// Frozen drawing reused while the carousel moves; no idle rendering timer.
public sealed class ConsoleBackdrop {
 DrawingGroup scene;
 double sceneHeight;

 public void Draw(DrawingContext target, double height) {
  if(scene==null || Math.Abs(sceneHeight-height)>.01) {
   sceneHeight=height;
   scene=Build(height);
  }
  target.DrawDrawing(scene);
 }

 static SolidColorBrush Ink(string color) { return Wheel.Brush(color); }
 static void Mist(DrawingContext d, double x, double y, double rx, double ry, string color) {
  var glow=new RadialGradientBrush();
  glow.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(color),0));
  glow.GradientStops.Add(new GradientStop(Colors.Transparent,1));
  d.DrawEllipse(glow,null,new Point(x,y),rx,ry);
 }

 static Geometry Curve(Point start, Point a, Point b, Point end) {
  var path=new StreamGeometry();
  using(var g=path.Open()) { g.BeginFigure(start,false,false);g.BezierTo(a,b,end,true,false); }
  path.Freeze();return path;
 }

 static void Plasma(DrawingContext d, Geometry path, string color, double strength) {
  // Wide translucent strokes form a soft halo around a fine liquid contour.
  int[] widths={46,30,18,8,2};
  double[] opacity={.018,.027,.044,.09,.28};
  for(int i=0;i<widths.Length;i++) {
   d.PushOpacity(opacity[i]*strength);
   var pen=new Pen(Ink(color),widths[i]){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
   d.DrawGeometry(null,pen,path);d.Pop();
  }
 }

 static double Lattice(int x,int y) {
  unchecked {uint n=(uint)(x*374761393+y*668265263+2000);n=(n^(n>>13))*1274126177;n^=n>>16;return (n&65535)/65535.0;}
 }
 static double Noise(double x,double y) {
  int ix=(int)Math.Floor(x),iy=(int)Math.Floor(y);
  double u=x-ix,v=y-iy;u=u*u*(3-2*u);v=v*v*(3-2*v);
  double a=Lattice(ix,iy)*(1-u)+Lattice(ix+1,iy)*u;
  double b=Lattice(ix,iy+1)*(1-u)+Lattice(ix+1,iy+1)*u;
  return a*(1-v)+b*v;
 }
 static double Clouds(double x,double y) {
  double sum=0,weight=.54;
  for(int i=0;i<5;i++){sum+=Noise(x,y)*weight;x=x*2.07+13.6;y=y*2.07-9.2;weight*=.48;}
  return sum;
 }
 // Soft, irregular smoke, generated once and retained with the background drawing.
 static readonly BitmapSource smoke=CreateSmoke();
 static BitmapSource CreateSmoke() {
  const int width=480,height=360;byte[] pixels=new byte[width*height*4];
  for(int y=0;y<height;y++)for(int x=0;x<width;x++) {
   double u=x/(double)width,v=y/(double)height;
   double warpX=Noise(u*3+7,v*3+2),warpY=Noise(u*3-4,v*3+11);
   double cloud=Clouds(u*5+warpX*2.8,v*5+warpY*2.8);
   double density=Math.Pow(Math.Max(0,Math.Min(1,(cloud-.26)/.48)),1.7);
   int p=(y*width+x)*4;
   pixels[p]=166;pixels[p+1]=112;pixels[p+2]=76;pixels[p+3]=(byte)(density*34);
  }
  var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);bitmap.Freeze();return bitmap;
 }

 static DrawingGroup Build(double height) {
  var group=new DrawingGroup();
  using(var d=group.Open()) {
   var bounds=new Rect(0,0,1280,height);
   d.PushClip(new RectangleGeometry(bounds));
   d.DrawRectangle(Wheel.Gradient("#0C253F","#030B1B"),null,bounds);
   Mist(d,460,height*.42,710,height*.85,"#405786A3");
   Mist(d,1200,height*.16,410,230,"#2B7956B3");
   Mist(d,1150,height*.84,390,260,"#484069A0");
   Mist(d,990,height*.93,360,170,"#25416BAC");

   d.DrawImage(smoke,new Rect(480,86,800,height-150));

   // Organic contours wrap around the outer edges of the quieter information area.
   Plasma(d,Curve(new Point(805,90),new Point(960,234),new Point(1210,-36),new Point(1360,228)),"#8C91DE",.85);
   Plasma(d,Curve(new Point(851,89),new Point(1028,210),new Point(1220,27),new Point(1360,269)),"#618EBB",.8);
   Plasma(d,Curve(new Point(1300,height*.35),new Point(1070,height*.50),new Point(1415,height*.79),new Point(962,height-76)),"#6DA9D5",1);
   Plasma(d,Curve(new Point(1330,height*.42),new Point(1090,height*.59),new Point(1290,height*.86),new Point(832,height-51)),"#777CC4",.8);
   Plasma(d,Curve(new Point(1310,height*.61),new Point(1130,height*.75),new Point(1310,height*.92),new Point(1000,height+30)),"#558EB8",.7);

   // Dark mist keeps the text and launch button readable over the atmosphere.
   Mist(d,899,height/2,360,280,"#82071224");
   var random=new Random(2000);
   for(int i=0;i<90;i++) {
    double x=690+random.NextDouble()*590,y=90+random.NextDouble()*(height-170);
    d.DrawEllipse(Ink(i%4==0?"#248CB4D9":"#106080A1"),null,new Point(x,y),i%4==0?.9:.55,i%4==0?.9:.55);
   }
   const int size=96;byte[] pixels=new byte[size*size*4];
   for(int i=0;i<pixels.Length;i+=4){byte shade=(byte)(random.Next(2)==0?255:0);pixels[i]=pixels[i+1]=pixels[i+2]=shade;pixels[i+3]=(byte)random.Next(3,10);}
   var noise=BitmapSource.Create(size,size,96,96,PixelFormats.Bgra32,null,pixels,size*4);noise.Freeze();
   var grain=new ImageBrush(noise){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,size,size),Stretch=Stretch.Fill,Opacity=.42};
   d.DrawRectangle(grain,null,bounds);
   d.Pop();
  }
  group.Freeze();return group;
 }
}
}
