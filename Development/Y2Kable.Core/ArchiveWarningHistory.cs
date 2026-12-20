using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Y2Kable.Core;

public sealed record ArchiveWarning(Guid EventId, string ChannelId, string Channel, string MediaId,
    string Kind, string Title, string Url, DateTimeOffset Started, string Outcome = "Warning shown",
    DateTimeOffset? Ended = null)
{
    public bool Manual {get;init;}
    public bool Local {get;init;}
    // Episodes belong to a channel. A library ad can air on several channels.
    public string EntryKey => Local ? "local/"+MediaId : (Kind == "commercial" ? "filler" : ChannelId + "/" + Kind) + "/" + MediaId + "/" + Url;

    public void Validate()
    {
        if (Manual || Local || EventId == Guid.Empty || !Guid.TryParse(ChannelId, out _) || Channel is not {Length: >0 and <=1024}
            || MediaId is not {Length: >0 and <=128} || Title is not {Length: >0 and <=4096}
            || Url is not {Length: >0 and <=8192} || !ArchiveMedia.TryFrom(Url, out _)
            || Kind is not ("program" or "commercial" or "bumper")
            || Outcome is not ("Warning shown" or "Playback resumed" or "Left channel" or "Slot ended" or "Player closed")
            || (Ended is null) != (Outcome == "Warning shown") || Started == default)
            throw new ArgumentException("Invalid Internet Archive warning.");
    }
}
public sealed record RecordedArchiveWarning(string DeviceId, string PC, ArchiveWarning Warning);

public sealed class ArchiveWarningHistory(string settingsRoot)
{
    readonly string directory = Path.Combine(Path.GetFullPath(settingsRoot), "Maintenance", "Archive warnings");

    T Locked<T>(Func<T> action)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())));
        using var gate = new Mutex(false, "Local\\Y2Kable.ArchiveWarnings." + key);
        try { if (!gate.WaitOne(TimeSpan.FromSeconds(8))) throw new IOException("Warning history is busy. Try again."); }
        catch (AbandonedMutexException) { }
        try { return action(); } finally { gate.ReleaseMutex(); }
    }

    RecordedArchiveWarning Read(string path) => JsonSerializer.Deserialize<RecordedArchiveWarning>(File.ReadAllText(path))
        ?? throw new IOException("An Archive warning record could not be read.");
    IEnumerable<string> Paths() => Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.json") : [];

    public RecordedArchiveWarning[] List() => Locked(() => Paths().Select(Read).OrderByDescending(r => r.Warning.Started).ToArray());

    public void Record(string device, string pc, ArchiveWarning report)
    {
        report.Validate();
        Locked(() =>
        {
            var path = Path.Combine(directory, report.EventId.ToString("N") + ".json");
            if (File.Exists(path))
            {
                var prior = Read(path);
                if (prior.DeviceId != device || prior.Warning.EntryKey != report.EntryKey ||
                    prior.Warning.Started != report.Started || prior.Warning.Ended != null || report.Ended == null) return false;
                report = prior.Warning with { Outcome = report.Outcome, Ended = report.Ended };
                pc = prior.PC;
            }
            else if (report.Ended != null) return false; // Cleared while the warning was on screen.
            Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new RecordedArchiveWarning(device, pc, report)));
            File.Move(temp, path, true);
            return true;
        });
    }
    public bool Toggle(string device,string computer,ArchiveWarning file)=>Locked(()=>{
        if(!file.Manual||file.Outcome!="Marked for review")throw new ArgumentException("Invalid mark.");
        var token=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.EntryKey)));
        Directory.CreateDirectory(directory);
        var target=Path.Combine(directory,"mark-"+token+".json");
        if(File.Exists(target)){File.Delete(target);return false;}
        var temp=target+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(new RecordedArchiveWarning(device,computer,file)));
        File.Move(temp,target);return true;
    });
    public void Clear(string? entryKey) => Locked(() =>
    {
        foreach (var path in Paths().ToArray())
            if (entryKey == null || Read(path).Warning.EntryKey == entryKey) File.Delete(path);
        return true;
    });
}
