using System.Text.Json;

namespace Y2Kable.Core;

public sealed record PlaybackSettings(bool DirectPlay = false, int ChannelSettleMilliseconds = 1000)
{
    // Null preserves legacy Normal/Direct choices. New host installs prefer Local.
    public string? Mode { get; init; }
    public string ResolvedMode => Mode ?? (DirectPlay ? "Direct" : "Normal");
    // Explicit PC Controls choices win; local preferences are only the inheritance fallback.
    public static string ResolveHostMode(Y2Kable.AdminTools.ClientFamilyPolicy? policy, string? localMode, bool legacyDirect)
        => policy?.LocalPlayback == true ? "Local"
            : policy?.DirectPlay is bool direct ? (direct ? "Direct" : "Normal")
            : localMode is "Local" or "Direct" or "Normal" ? localMode : legacyDirect ? "Direct" : "Normal";
    public void Validate()
    {
        if (Mode is not (null or "Local" or "Direct" or "Normal")) throw new InvalidDataException("Unknown playback mode.");
        if (ChannelSettleMilliseconds is not (0 or 500 or 1000))
            throw new InvalidDataException("Choose Off, 0.5 seconds, or 1 second for channel changes.");
    }
}

// Separate shared settings file: saving playback choices never rewrites installation paths or the PIN.
public sealed class PlaybackSettingsStore(string? path = null)
{
    private readonly string _path = path ?? Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!, "playback-settings.json");
    public PlaybackSettings Load()
    {
        if (!File.Exists(_path)) return new() { Mode = "Local" };
        var settings = JsonSerializer.Deserialize<PlaybackSettings>(File.ReadAllText(_path))
            ?? throw new InvalidDataException("Playback settings could not be read. The saved file was left untouched.");
        settings.Validate(); return settings;
    }
    public void Save(PlaybackSettings value, PlaybackSettings expected)
    {
        value.Validate();
        using var mutex = new Mutex(false, @"Local\Y2Kable.PlaybackSettings");
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(3)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Playback settings are busy. Try saving again.");
            if (Load() != expected) throw new IOException("Playback settings changed in another window. Reload them before saving.");
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
                if (File.Exists(_path)) File.Replace(temporary, _path, _path + ".bak");
                else File.Move(temporary, _path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
}
