using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Y2Kable.Core;
namespace Y2Kable.Presentation;
public static class UpNextVisual
{
 public static FrameworkElement Create(UpNextOptions options,string title,string time,ImageSource? bug,double bugOpacity=100)
 {
  if(options.Style=="oversized" && bug is BitmapSource bitmap && PrepareLogo(bitmap) is {} prepared)
   return Oversized(options,title,time,prepared,bugOpacity);
  var body=new Border{Width=520,Height=100,CornerRadius=new(20),Background=Background(options),Padding=new(22,8,18,8)};
  var row=new DockPanel();body.Child=row;
  if(bug is not null){var logo=new Image{Source=bug,Width=85,Height=80,Stretch=Stretch.Uniform,Opacity=Math.Clamp(bugOpacity/100,0,1),Margin=new(15,0,0,0)};DockPanel.SetDock(logo,Dock.Right);row.Children.Add(logo);}
  row.Children.Add(Text(options,title,time));return body;
 }
 static SolidColorBrush Background(UpNextOptions options)=>new((Color)ColorConverter.ConvertFromString(options.Background)){Opacity=options.HalfBackground?.5:1};
 static StackPanel Text(UpNextOptions options,string title,string time){
  var stack=new StackPanel{Opacity=options.HalfText?.5:1};
  foreach(var (text,size) in new[]{("UP NEXT",17d),(title,26d),(time,19d)})stack.Children.Add(new OverflowTextBlock{Text=text,FontFamily=new("Arial"),FontWeight=FontWeights.Bold,FontSize=size,Foreground=new SolidColorBrush((Color)ColorConverter.ConvertFromString(options.Text)),TextTrimming=TextTrimming.CharacterEllipsis});
  return stack;
 }
 // Trim transparent padding so the visible emblem, not the file's rectangle,
 // determines its size. Retain the original alpha for the displayed artwork.
 static BitmapSource? PrepareLogo(BitmapSource source){
  var image=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
  var pixels=new byte[image.PixelWidth*image.PixelHeight*4];image.CopyPixels(pixels,image.PixelWidth*4,0);
  int left=image.PixelWidth,top=image.PixelHeight,right=-1,bottom=-1;
  for(int y=0;y<image.PixelHeight;y++)for(int x=0;x<image.PixelWidth;x++)if(pixels[(y*image.PixelWidth+x)*4+3]>0){left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);}
  if(right<left)return null;
  var crop=new CroppedBitmap(image,new Int32Rect(left,top,right-left+1,bottom-top+1));crop.Freeze();return crop;
 }
 static FrameworkElement Oversized(UpNextOptions options,string title,string time,BitmapSource logo,double opacity){
  const double width=560,height=165,bodyWidth=475,bodyHeight=100,bodyTop=25;
  var canvas=new Canvas{Width=width,Height=height,ClipToBounds=false};
  double scale=Math.Min(170d/logo.PixelWidth,height/logo.PixelHeight);
  var rect=new Rect(390+(170-logo.PixelWidth*scale)/2,(height-logo.PixelHeight*scale)/2,logo.PixelWidth*scale,logo.PixelHeight*scale);
  var body=new Border{Width=bodyWidth,Height=bodyHeight,CornerRadius=new(20),Background=Background(options),OpacityMask=Cutout(logo,rect,bodyTop,bodyWidth,bodyHeight)};
  Canvas.SetTop(body,bodyTop);canvas.Children.Add(body);
  var text=Text(options,title,time);text.Width=345;Canvas.SetLeft(text,22);Canvas.SetTop(text,bodyTop+12);canvas.Children.Add(text);
  var image=new Image{Source=logo,Width=rect.Width,Height=rect.Height,Stretch=Stretch.Fill,Opacity=Math.Clamp(opacity/100,0,1)};
  RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
  Canvas.SetLeft(image,rect.X);Canvas.SetTop(image,rect.Y);canvas.Children.Add(image);return canvas;
 }
 static ImageBrush Cutout(BitmapSource logo,Rect rect,double bodyTop,double bodyWidth,double bodyHeight){
  var pixels=new byte[logo.PixelWidth*logo.PixelHeight*4];logo.CopyPixels(pixels,logo.PixelWidth*4,0);
  // Shape coverage is independent of PNG or user-selected opacity. Near-zero
  // alpha gets a narrow soft edge; translucent interiors fully remove banner.
  for(int i=0;i<pixels.Length;i+=4){byte a=(byte)Math.Min(255,pixels[i+3]*255/8);pixels[i]=pixels[i+1]=pixels[i+2]=pixels[i+3]=a;}
  var silhouette=BitmapSource.Create(logo.PixelWidth,logo.PixelHeight,96,96,PixelFormats.Pbgra32,null,pixels,logo.PixelWidth*4);
  var drawing=new DrawingVisual();RenderOptions.SetBitmapScalingMode(drawing,BitmapScalingMode.HighQuality);
  using(var dc=drawing.RenderOpen()){dc.PushTransform(new ScaleTransform(2,2));dc.DrawImage(silhouette,new Rect(rect.X,rect.Y-bodyTop,rect.Width,rect.Height));dc.Pop();}
  int width=(int)(bodyWidth*2),height=(int)(bodyHeight*2);
  var rendered=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);rendered.Render(drawing);
  var mask=new byte[width*height*4];rendered.CopyPixels(mask,width*4,0);
  for(int i=0;i<mask.Length;i+=4){byte a=(byte)(255-mask[i+3]);mask[i]=mask[i+1]=mask[i+2]=mask[i+3]=a;}
  var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,mask,width*4);bitmap.Freeze();
  var brush=new ImageBrush(bitmap){Stretch=Stretch.Fill};brush.Freeze();return brush;
 }
}
