using System.Windows;using System.Windows.Controls;using System.Windows.Media;using System.Windows.Media.Imaging;using Y2Kable.Core;using Y2Kable.Presentation;
namespace Y2Kable.AdminTools;
public sealed class UpNextEditor:StackPanel
{
 readonly CheckBox ten=new(){Content="10 minutes before the program ends"},one=new(){Content="2 minutes before the program ends"},bgHalf=new(){Content="Banner at 50% opacity"},textHalf=new(){Content="Text at 50% opacity"};
 readonly ComboBox style=new(){ItemsSource=new[]{"Classic","Oversized logo"},Foreground=Brushes.Black,Width=210,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,0,0,8)};
 double bugOpacity=100;
 string background,text;ImageSource? logo;readonly Viewbox preview=new(){Stretch=Stretch.Uniform,MaxHeight=150,HorizontalAlignment=HorizontalAlignment.Left};readonly WrapPanel bgColors=new(),textColors=new();
 public UpNextOptions Value=>new(ten.IsChecked==true,false,background,text,bgHalf.IsChecked==true,textHalf.IsChecked==true){TwoMinutes=one.IsChecked==true,Style=style.SelectedIndex==1?"oversized":"classic"};
 readonly bool blockBanner;
 public UpNextEditor(UpNextOptions value,bool block=false){blockBanner=block;background=value.Background;text=value.Text;ten.IsChecked=value.TenMinutes;one.IsChecked=value.TwoMinuteReminder;bgHalf.IsChecked=value.HalfBackground;textHalf.IsChecked=value.HalfText;Children.Add(new TextBlock{Text=block?"PROGRAM BLOCK UP NEXT BANNER":"PROGRAM UP NEXT BANNER",FontWeight=FontWeights.Bold,Margin=new(0,20,0,10)});Children.Add(new TextBlock{Text="Banner style",Margin=new(0,0,0,4)});style.SelectedIndex=value.Style=="oversized"?1:0;Children.Add(style);style.SelectionChanged+=(_,_)=>Render();foreach(var b in new[]{ten,one,bgHalf,textHalf}){b.Foreground=Brushes.White;b.Margin=new(0,4,0,4);b.Click+=(_,_)=>Render();Children.Add(b);}foreach(var (label,panel,back) in new[]{("Banner color",bgColors,true),("Text color",textColors,false)}){Children.Add(new TextBlock{Text=label,Margin=new(0,8,0,4)});Children.Add(panel);var custom=new Button{Content="Color wheel…",Foreground=Brushes.Black,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,4,0,4)};custom.Click+=(_,_)=>{var w=new BannerColorWheel(back?background:text){Owner=Window.GetWindow(this)};if(w.ShowDialog()==true){if(back)background=w.Selected;else text=w.Selected;Render();}};Children.Add(custom);}Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(25,45,65)),Padding=new(12),Margin=new(0,12,0,8),Child=preview});Children.Add(new TextBlock{Text="Static preview updates here. On TV it slides in for 15 seconds. Both reminders are off by default.",Foreground=Brushes.LightSteelBlue,TextWrapping=TextWrapping.Wrap});SetLogo(null);}
 public void SetLogo(BitmapSource? image){logo=image;var colors=new List<string>{"#A7ADB1","#F4F09A","#FFFFFF","#000000","#173B68","#343A40"};colors.AddRange(SampleLogoColors(image));foreach(var (panel,back) in new[]{(bgColors,true),(textColors,false)}){panel.Children.Clear();foreach(var color in colors.Distinct()){var b=new Button{Width=27,Height=25,Margin=new(2),Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),ToolTip=color};b.Click+=(_,_)=>{if(back)background=color;else text=color;Render();};panel.Children.Add(b);}}Render();}
 internal static string[] SampleLogoColors(BitmapSource? image)
 {
  if(image is null)return [];
  // Straight RGB preserves the logo's colors even when its PNG already has
  // reduced alpha. Weight by visibility rather than discarding translucent art.
  var b=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
  var stride=b.PixelWidth*4;var pixels=new byte[stride*b.PixelHeight];b.CopyPixels(pixels,stride,0);
  var groups=new Dictionary<int,(long Weight,long R,long G,long B)>();
  for(int i=0;i<pixels.Length;i+=4){
   int alpha=pixels[i+3];if(alpha<8)continue;
   int red=pixels[i+2],green=pixels[i+1],blue=pixels[i];
   int key=(red/32<<6)|(green/32<<3)|(blue/32);
   var sum=groups.GetValueOrDefault(key);
   groups[key]=(sum.Weight+alpha,sum.R+red*alpha,sum.G+green*alpha,sum.B+blue*alpha);
  }
  return groups.OrderByDescending(x=>x.Value.Weight).ThenBy(x=>x.Key).Take(6)
   .Select(x=>$"#{x.Value.R/x.Value.Weight:X2}{x.Value.G/x.Value.Weight:X2}{x.Value.B/x.Value.Weight:X2}").ToArray();
 }
 public void SetBugOpacity(double value){bugOpacity=value;Render();}
 void Render()=>preview.Child=UpNextVisual.Create(Value,"Naruto","7:55PM–8:20PM",logo,bugOpacity);
}
public sealed class BannerColorWheel:MetadataEditorWindow
{
 public string Selected {get;private set;}
 readonly Image wheel=new(){Width=240,Height=240};
 readonly Slider brightness=new(){Name="BrightnessSlider",Minimum=0,Maximum=100,SmallChange=1,LargeChange=5,TickFrequency=10,IsSnapToTickEnabled=false,IsMoveToPointEnabled=true};
 readonly TextBlock brightnessLabel=new(){Text="Brightness"};
 double hue,saturation;
 readonly Border swatch=new(){Height=28,Margin=new(0,8,0,8)};
 public BannerColorWheel(string initial):base("Choose color","Select a color and brightness",520,560)
 {
  Selected=initial;
  var color=(Color)ColorConverter.ConvertFromString(initial);
  var red=color.R/255d;var green=color.G/255d;var blue=color.B/255d;
  var max=Math.Max(red,Math.Max(green,blue));var min=Math.Min(red,Math.Min(green,blue));var delta=max-min;
  saturation=max==0?0:delta/max;
  hue=delta==0?0:max==red?60*((green-blue)/delta%6):max==green?60*((blue-red)/delta+2):60*((red-green)/delta+4);
  hue=(hue+360)%360;brightness.Value=max*100;
  var panel=new StackPanel();panel.Children.Add(wheel);panel.Children.Add(brightnessLabel);panel.Children.Add(brightness);panel.Children.Add(swatch);Body.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
  wheel.MouseDown+=(_,e)=>{var p=e.GetPosition(wheel);var x=p.X-120;var y=p.Y-120;saturation=Math.Min(1,Math.Sqrt(x*x+y*y)/120);hue=(Math.Atan2(y,x)*180/Math.PI+360)%360;Pick();};
  brightness.ValueChanged+=(_,_)=>{Draw();Pick();};Draw();Pick();
  foreach(var button in Footer.Children.OfType<Button>())button.SetResourceReference(StyleProperty,"AdminSilverButton");
  var use=Button("Use color",()=>DialogResult=true);use.SetResourceReference(StyleProperty,"AdminSilverButton");Footer.Children.Add(use);
 }
 static Color Hsv(double h,double s,double v){var c=v*s;var x=c*(1-Math.Abs(h/60%2-1));var m=v-c;var (r,g,b)=h switch{<60=>(c,x,0d),<120=>(x,c,0d),<180=>(0d,c,x),<240=>(0d,x,c),<300=>(x,0d,c),_=>(c,0d,x)};return Color.FromRgb((byte)Math.Round((r+m)*255),(byte)Math.Round((g+m)*255),(byte)Math.Round((b+m)*255));}
 void Pick(){var c=Hsv(hue,saturation,brightness.Value/100);Selected=$"#{c.R:X2}{c.G:X2}{c.B:X2}";swatch.Background=new SolidColorBrush(c);brightnessLabel.Text=$"Brightness: {brightness.Value:0}%";}
 void Draw(){var pixels=new byte[240*240*4];for(int y=0;y<240;y++)for(int x=0;x<240;x++){var a=x-120;var b=y-120;var s=Math.Sqrt(a*a+b*b)/120;if(s>1)continue;var c=Hsv((Math.Atan2(b,a)*180/Math.PI+360)%360,s,brightness.Value/100);var i=(y*240+x)*4;pixels[i]=c.B;pixels[i+1]=c.G;pixels[i+2]=c.R;pixels[i+3]=255;}wheel.Source=BitmapSource.Create(240,240,96,96,PixelFormats.Bgra32,null,pixels,960);}
}
