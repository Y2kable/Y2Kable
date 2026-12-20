using System.IO;
using System.Diagnostics;
using System.Text.Json;
namespace Y2Kable.Server;

// A local player acknowledgement, separate from the requested settings. No PIN data is recorded.
public sealed record FamilyPolicyReceipt(int ProcessId, DateTimeOffset ProcessStartedAt, DateTimeOffset SeenAt,
    string ProfileId, string Revision, bool KidMode, bool BedtimeBlocked, string? Error = null)
{
    public bool? DirectPlay {get;init;}
    public string? WebRoute {get;init;}
    public string? AppliedWebOverride {get;init;}
    public string? PlaybackMode {get;init;}
    public Y2Kable.Aux3ReceiverInfo? Aux3 {get;init;}
    public static string FilePath(string settingsPath) => Path.ChangeExtension(settingsPath,"player-status.json");
    public static void Write(string settingsPath, string profileId, string revision, bool kidMode, bool bedtime, string? error=null)
    {
        using var process=Process.GetCurrentProcess();
        var receipt=new FamilyPolicyReceipt(process.Id,process.StartTime.ToUniversalTime(),DateTimeOffset.UtcNow,profileId,revision,kidMode,bedtime,error);
        var path=FilePath(settingsPath); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(receipt)); File.Move(temp,path,true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    public static FamilyPolicyReceipt? ReadLive(string settingsPath)
    {
        try
        {
            var r=JsonSerializer.Deserialize<FamilyPolicyReceipt>(File.ReadAllText(FilePath(settingsPath)));
            if(r is null || DateTimeOffset.UtcNow-r.SeenAt>TimeSpan.FromSeconds(15) || r.SeenAt>DateTimeOffset.UtcNow.AddSeconds(2))return null;
            using var p=Process.GetProcessById(r.ProcessId);
            return !p.HasExited && Math.Abs((p.StartTime.ToUniversalTime()-r.ProcessStartedAt.UtcDateTime).TotalSeconds)<1 ? r : null;
        }
        catch { return null; }
    }
}
