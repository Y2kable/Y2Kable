using System.IO;
using System.Text.Json;

namespace Y2Kable;

// Local viewing preferences only. Never changes a channel's programming or media.
public sealed record ViewerMemory(int Volume = 50, bool Muted = false, string? ChannelId = null,
    bool? Manual43 = null, bool HideBug = false)
{
    public static ViewerMemory Load(string path)
    {
        try { return (JsonSerializer.Deserialize<ViewerMemory>(File.ReadAllText(path)) ?? new()).Normalize(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public ViewerMemory Normalize() => this with { Volume = Math.Clamp(Volume, 0, 100) };
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(Normalize())); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public int ChannelIndex(IReadOnlyList<string> available)
    {
        for (int i=0;i<available.Count;i++) if (available[i]==ChannelId) return i;
        return 0;
    }
}
