using System;
using System.IO;
using System.Text.Json;
namespace Y2Kable.Core;
// Local to the selected viewer, deliberately separate from host policy and picture settings.
public sealed record ExternalStreamingSettings(string Route = "host")
{
    public static string Resolve(string path,string? requested) => requested switch {
        "host" or "direct" => requested,
        null => Load(path).Route,
        _ => throw new InvalidDataException("Unknown web content playback route.")
    };
    public static string? Report(string path,string? requested)
    {
        try { return Resolve(path,requested); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return null; }
    }
    public void Validate() { if (Route is not ("host" or "direct")) throw new InvalidDataException("Choose an external streaming route in Y2Ksettings."); }
    public static ExternalStreamingSettings Load(string path)
    {
        var value = File.Exists(path) ? JsonSerializer.Deserialize<ExternalStreamingSettings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("External streaming settings could not be read.") : new();
        value.Validate(); return value;
    }
    public void Save(string path)
    {
        Validate(); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(this)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
