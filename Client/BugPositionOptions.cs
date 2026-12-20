using System.IO;
using System.Text.Json;
namespace Y2Kable;
public sealed record BugPositionOptions(string Anchor="channel",double HorizontalInset=2,double VerticalInset=2,double VerticalOffset=0) {
    public static readonly string[] Anchors=["channel","bottom-right","bottom-left","top-right","top-left"];
    public BugPositionOptions Normalize()=>this with{Anchor=Anchors.Contains(Anchor)?Anchor:"channel",HorizontalInset=double.IsFinite(HorizontalInset)?Math.Clamp(HorizontalInset,0,40):2,VerticalInset=double.IsFinite(VerticalInset)?Math.Clamp(VerticalInset,0,40):2,VerticalOffset=double.IsFinite(VerticalOffset)?Math.Clamp(VerticalOffset,-40,40):0};
    public static System.Windows.Rect Move(System.Windows.Rect logo,System.Windows.Rect screen,double downPercent){
        if(logo.IsEmpty||screen.IsEmpty)return logo;
        var down=double.IsFinite(downPercent)?Math.Clamp(downPercent,-40,40):0;
        return new(Math.Clamp(logo.X,screen.Left,Math.Max(screen.Left,screen.Right-logo.Width)),Math.Clamp(logo.Y+screen.Height*down/100,screen.Top,Math.Max(screen.Top,screen.Bottom-logo.Height)),logo.Width,logo.Height);
    }
    public static BugPositionOptions Load(string path){try{return (JsonSerializer.Deserialize<BugPositionOptions>(File.ReadAllText(path))??new()).Normalize();}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){return new();}}
    public void Save(string path){Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{File.WriteAllText(temp,JsonSerializer.Serialize(Normalize()));File.Move(temp,path,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
}
