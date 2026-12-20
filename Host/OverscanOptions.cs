using System.IO;
using System.Text.Json;
namespace Y2Kable;
public sealed record OverscanOptions(int ZoomPercent = 0, bool CompensateBug = false)
{
    public OverscanOptions Normalize() => this with { ZoomPercent = Math.Clamp(ZoomPercent, 0, 100) };
    public static OverscanOptions Load(string path)
    {
        try { return (JsonSerializer.Deserialize<OverscanOptions>(File.ReadAllText(path)) ?? new()).Normalize(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(Normalize())); File.Move(temp, path, true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    // The picture and logo share a zoom scale of one percent per three steps.
    public static double ZoomFactor(int zoom) => 1 + Math.Clamp(zoom, 0, 100) / 300d;
    public static double NativeScale(double width, double height, double videoWidth, double videoHeight, int zoom)
    {
        if(zoom <= 0 || width <= 0 || height <= 0 || videoWidth <= 0 || videoHeight <= 0)return 0;
        return Math.Min(width/videoWidth, height/videoHeight) * ZoomFactor(zoom);
    }
    public double BugOffset(double width, double height, double aspect, double topInset = 0, double bottomInset = 0)
    {
        if(!CompensateBug || ZoomPercent<=0 || aspect<=0 || width<=0 || height<=0)return 0;
        var ph=Math.Min(height,width/aspect);
        // Native video is centered in the expanded output surface. Follow its
        // visible bottom edge, including Screen Fit's lower margin.
        topInset=Math.Max(0,topInset);bottomInset=Math.Max(0,bottomInset);
        var outputHeight=height+topInset+bottomInset;
        var originalBottom=topInset+(height+ph)/2;
        var zoomedBottom=Math.Min(outputHeight,(outputHeight+ph*ZoomFactor(ZoomPercent))/2);
        return Math.Max(0,zoomedBottom-originalBottom);
    }
}
