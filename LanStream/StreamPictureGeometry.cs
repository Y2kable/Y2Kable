namespace Y2Kable.LanStream;
public readonly record struct StreamPictureRect(int X,int Y,int Width,int Height);
public static class StreamPictureGeometry {
 public static StreamPictureRect Crop(StreamProfile p,bool crop43){
  if(!crop43)return new(0,0,p.Width,p.Height);
  int width=p.ContentWidth>0?p.ContentWidth:p.Width,height=p.ContentHeight>0?p.ContentHeight:p.Height;
  width=Math.Clamp(width,1,p.Width);height=Math.Clamp(height,1,p.Height);
  int x=(p.Width-width)/2,y=(p.Height-height)/2;
  if(width*3>height*4){int next=Math.Max(1,height*4/3);x+=(width-next)/2;width=next;}
  else{int next=Math.Max(1,width*3/4);y+=(height-next)/2;height=next;}
  return new(x,y,width,height);
 }
}
