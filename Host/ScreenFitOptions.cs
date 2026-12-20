using System.IO;
using System.Text.Json;
using System.Windows;

namespace Y2Kable;

public sealed record ScreenFitOptions(int Sides = 0, int TopBottom = 0, int? Left = null, int? Right = null, int? Top = null, int? Bottom = null)
{
    public ScreenFitOptions Normalize() => new(Math.Clamp(Sides, 0, 12), Math.Clamp(TopBottom, 0, 12),
        Math.Clamp(Left ?? Sides,0,12),Math.Clamp(Right ?? Sides,0,12),Math.Clamp(Top ?? TopBottom,0,12),Math.Clamp(Bottom ?? TopBottom,0,12));
    public Thickness Inset(bool fullscreen, double width, double height)
    {
        var value = Normalize();
        return fullscreen ? new Thickness(width * value.Left!.Value / 100, height * value.Top!.Value / 100,
            width * value.Right!.Value / 100, height * value.Bottom!.Value / 100) : new Thickness(0);
    }
    public static ScreenFitOptions Load(string path, string legacyPath)
    {
        try {
            if (File.Exists(path) && JsonSerializer.Deserialize<ScreenFitOptions>(File.ReadAllText(path)) is { } saved)
                return saved.Normalize();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        try {
            if (int.TryParse(File.ReadAllText(legacyPath), out var old)) return new ScreenFitOptions(old, old).Normalize();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new();
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temporary, JsonSerializer.Serialize(Normalize()));
            File.Move(temporary, path, true);
        } finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
