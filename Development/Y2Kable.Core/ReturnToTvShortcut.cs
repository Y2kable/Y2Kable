using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
namespace Y2Kable.Core;

public sealed record ReturnToTvShortcut(bool Enabled = true, uint Modifiers = 3, uint Key = 0x24)
{
    public void Validate()
    {
        if (Modifiers is not (3 or 5 or 6 or 7) || !(Key is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x70 and <= 0x87 or 0x13 or 0x21 or 0x22 or 0x23 or 0x24))
            throw new ArgumentException("Choose two or more of Ctrl, Alt and Shift with a letter, number, function key, Home, End, Page Up, Page Down or Pause.");
    }
    public static ReturnToTvShortcut Load(string folder)
    {
        var path = Path.Combine(folder, "return-to-tv.json");
        var value = File.Exists(path) ? JsonSerializer.Deserialize<ReturnToTvShortcut>(File.ReadAllText(path)) ?? throw new JsonException("Invalid return shortcut.") : new();
        value.Validate(); return value;
    }
    public void Save(string folder)
    {
        Validate(); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "return-to-tv.json"); var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(this)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

[SupportedOSPlatform("windows")]
public sealed class ReturnToTvHotkey : IDisposable
{
    public const int Message = 0x0312, Id = 0x5933;
    readonly nint window;
    public bool Registered { get; private set; }
    public int Error { get; private set; }
    public ReturnToTvHotkey(nint window, ReturnToTvShortcut shortcut)
    {
        this.window = window; shortcut.Validate();
        if (!shortcut.Enabled) return;
        Registered = RegisterHotKey(window, Id, shortcut.Modifiers | 0x4000, shortcut.Key);
        if (!Registered) Error = Marshal.GetLastWin32Error();
    }
    public void Dispose() { if (Registered) { UnregisterHotKey(window, Id); Registered = false; } }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint window, int id);
}
