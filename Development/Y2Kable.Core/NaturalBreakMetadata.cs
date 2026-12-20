using System.Text.Json;
namespace Y2Kable.Core;

public sealed record NaturalBreakCandidate(double PositionMs,double Confidence,double BlackSeconds,double SilenceSeconds);
public sealed record NaturalBreakMetadata(int Version,long Size,long ModifiedTicks,double DurationMs,NaturalBreakCandidate[] Candidates)
{
    public const int CurrentVersion=1;
    public static string Sidecar(string media)=>media+".y2kable-breaks.json";
    public static NaturalBreakMetadata? Load(string media)
    {
        try {
            var info=new FileInfo(media);
            var path=Sidecar(media);
            if(!info.Exists || !File.Exists(path) || new FileInfo(path).Length>1024*1024)return null;
            var value=JsonSerializer.Deserialize<NaturalBreakMetadata>(File.ReadAllText(path));
            return value is not null && value.Version==CurrentVersion && value.Size==info.Length && value.ModifiedTicks==info.LastWriteTimeUtc.Ticks
                && double.IsFinite(value.DurationMs) && value.DurationMs>0 && value.Candidates is not null
                && value.Candidates.All(c=>c is not null&&double.IsFinite(c.PositionMs)&&c.PositionMs>0&&c.PositionMs<value.DurationMs&&double.IsFinite(c.Confidence)&&c.Confidence>=0&&c.Confidence<=1) ? value : null;
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException){return null;}
    }
    public double[] Suitable()=>Candidates.Where(c=>c.Confidence>=.8).OrderBy(c=>c.PositionMs).Select(c=>c.PositionMs).ToArray();
    public void Save(string media)
    {
        var path=Sidecar(media);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(this));File.Move(temp,path,true); }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
