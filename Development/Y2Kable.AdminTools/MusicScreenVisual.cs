using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Y2Kable.Core;

namespace Y2Kable.Presentation;

// One renderer for the channel editor's live preview and both television players.
public sealed class MusicScreenVisual : Grid
{
 readonly Grid background=new(){ClipToBounds=true};
 readonly Canvas geometry=new(){Width=1024,Height=576};
 readonly Canvas layout=new(){Width=1024,Height=576};
 readonly TextBlock station=new OverflowTextBlock(){FontSize=20,Foreground=Brushes.White,Opacity=.85,Width=650,TextTrimming=TextTrimming.CharacterEllipsis};
 readonly Image logo=new(){Width=128,Height=128,Stretch=Stretch.Uniform,Opacity=.85};
 readonly TextBlock song,artist,album,nextSong,nextArtist,nextAlbum;
 MusicAppearance? painted;
 public MusicScreenVisual(){
  ClipToBounds=true;IsHitTestVisible=false;System.Windows.Documents.TextElement.SetFontFamily(this,new FontFamily("Segoe UI"));
  Children.Add(background);background.Children.Add(new Viewbox{Child=geometry,Stretch=Stretch.Fill});
  Children.Add(new Viewbox{Child=layout,Stretch=Stretch.Uniform});
  Place(new OverflowTextBlock{Text="YOU’RE LISTENING TO",FontSize=10,Foreground=Ink(170)},58,49);
  Place(station,58,68);Place(logo,58,224);
  Label("SONG",155);song=Text(42,179,86);Label("ARTIST",284);artist=Text(29,305,52);Label("ALBUM",384);album=Text(24,405,58);
  Place(new OverflowTextBlock{Text="UP NEXT",FontSize=10,Foreground=Ink(190),Width=235,TextAlignment=TextAlignment.Right},731,474);
  nextSong=NextText(17,490);nextArtist=NextText(13,516);nextAlbum=NextText(13,537);
 }
 static Brush Ink(byte alpha=255)=>new SolidColorBrush(Color.FromArgb(alpha,255,250,252));
 static void At(Canvas canvas,UIElement element,double x,double y){Canvas.SetLeft(element,x);Canvas.SetTop(element,y);canvas.Children.Add(element);}
 void Place(UIElement element,double x,double y)=>At(layout,element,x,y);
 void Label(string text,double top)=>Place(new OverflowTextBlock{Text=text,Width=560,FontSize=10,Foreground=Ink(170),TextAlignment=TextAlignment.Center},232,top);
 TextBlock Text(double size,double top,double height){var text=new OverflowTextBlock{Width=560,Height=height,FontSize=size,Foreground=Ink(),TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Center};Place(text,232,top);return text;}
 TextBlock NextText(double size,double top){var text=new OverflowTextBlock{Width=235,Height=24,FontSize=size,Foreground=Ink(220),TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Right};Place(text,731,top);return text;}
 public void Update(MusicAppearance appearance,string channel,MusicTrack? current,MusicTrack? next,ImageSource? channelLogo){
  if(painted!=appearance){Paint(appearance);painted=appearance;}
  station.Text=channel;logo.Source=channelLogo;logo.Visibility=channelLogo is null?Visibility.Hidden:Visibility.Visible;
  song.Text=current?.Title??"Song title";artist.Text=current?.Artist??"Artist";album.Text=current?.Album??"Album";
  nextSong.Text=next?.Title??"Next song";nextArtist.Text=next?.Artist??"Artist";nextAlbum.Text=next?.Album??"Album";
 }
 void Paint(MusicAppearance appearance){
  appearance.Validate();var first=(Color)ColorConverter.ConvertFromString(appearance.Background);var last=(Color)ColorConverter.ConvertFromString(appearance.Accent);
  var (start,end)=appearance.Gradient switch {"Horizontal"=>(new Point(0,.5),new Point(1,.5)),"Vertical"=>(new Point(.5,0),new Point(.5,1)),_=>(new Point(0,.25),new Point(1,.9))};
  background.Background=new LinearGradientBrush(first,last,start,end);geometry.Children.Clear();
  if(appearance.Pattern=="Soft angles"){
   Shape(new Polygon{Points=new PointCollection{new(0,0),new(475,0),new(0,475)},Fill=Brushes.Black,Opacity=.055});
   Shape(new Polygon{Points=new PointCollection{new(550,576),new(1024,145),new(1024,576)},Fill=Brushes.White,Opacity=.075});
   Shape(new Polygon{Points=new PointCollection{new(760,576),new(1024,336),new(1024,576)},Fill=Brushes.White,Opacity=.04});
  }else if(appearance.Pattern=="Wide bands"){
   Shape(new Polygon{Points=new PointCollection{new(0,80),new(1024,0),new(1024,130),new(0,210)},Fill=Brushes.Black,Opacity=.045});
   Shape(new Polygon{Points=new PointCollection{new(0,480),new(1024,365),new(1024,485),new(0,600)},Fill=Brushes.White,Opacity=.065});
  }else{
   At(geometry,new Ellipse{Width=1100,Height=700,Fill=Brushes.White,Opacity=.05},400,225);
   At(geometry,new Ellipse{Width=800,Height=800,Fill=Brushes.Black,Opacity=.04},-500,-400);
  }
 }
 void Shape(UIElement shape)=>geometry.Children.Add(shape);
}
