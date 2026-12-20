using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal sealed record ClockPanelOptions(bool Enabled = true, string Serial = "", double ChannelSeconds = 3, string ClientId = "this-pc",
    bool ManualTime = false, double ManualSeconds = 0, DateTimeOffset? ManualSetUtc = null)
{
    internal void Validate()
    {
        if (!double.IsFinite(ManualSeconds) || ManualSeconds < 0 || ManualSeconds >= 86400 || (ManualTime && ManualSetUtc is null))
            throw new ArgumentException("Choose a valid manual panel time.");
        if (Serial is null || !Regex.IsMatch(Serial, "\\A[A-Za-z0-9]*\\z")) throw new ArgumentException("Choose a valid panel serial number.");
        if (!double.IsFinite(ChannelSeconds) || ChannelSeconds < .5 || ChannelSeconds > 30) throw new ArgumentException("Channel display time must be between 0.5 and 30 seconds.");
        if (ClientId is null || !Regex.IsMatch(ClientId, "\\A[A-Za-z0-9_-]{1,64}\\z")) throw new ArgumentException("Invalid clock client profile.");
    }
}

// PC mode follows wall-clock/time-zone changes immediately. Manual mode uses a
// monotonic clock while running; the saved UTC anchor carries elapsed time over restarts.
internal sealed class ClockPanelTime
{
    private DateTimeOffset? _setUtc;
    private double _seconds, _baseSeconds;
    private long _started;
    internal DateTime Read(ClockPanelOptions options, DateTime local, DateTimeOffset utc, long milliseconds)
    {
        if (!options.ManualTime) { _setUtc = null; return local; }
        if (_setUtc != options.ManualSetUtc || _seconds != options.ManualSeconds) {
            _setUtc = options.ManualSetUtc; _seconds = options.ManualSeconds;
            _baseSeconds = _seconds + (utc - _setUtc!.Value).TotalSeconds;
            _started = milliseconds;
        }
        var seconds = (_baseSeconds + (milliseconds - _started) / 1000d) % 86400;
        if (seconds < 0) seconds += 86400;
        return new DateTime(2000, 1, 1).AddSeconds(seconds);
    }
}

internal static class ClockPanelStore
{
    internal static ClockPanelOptions Load(string settingsRoot, string bridgeRoot)
    {
        var file = Path.Combine(settingsRoot, "clock-panel.json");
        if (File.Exists(file)) {
            var options = JsonSerializer.Deserialize<ClockPanelOptions>(File.ReadAllText(file)) ?? throw new InvalidDataException("Clock settings are empty.");
            options.Validate(); return options;
        }
        // Read the legacy settings for the client selected in bridge.json.
        var client = "this-pc";
        var bridge = Path.Combine(bridgeRoot, "bridge.json");
        if (File.Exists(bridge)) try {
            using var json = JsonDocument.Parse(File.ReadAllText(bridge));
            client = json.RootElement.GetProperty("client_id").GetString() ?? client;
        } catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException) { }
        if (!Regex.IsMatch(client, "\\A[A-Za-z0-9_-]{1,64}\\z")) client = "this-pc";
        var legacy = Path.Combine(bridgeRoot, client, "settings.json");
        if (File.Exists(legacy)) try {
            using var json = JsonDocument.Parse(File.ReadAllText(legacy));
            var options = new ClockPanelOptions(true, json.RootElement.GetProperty("serial").GetString() ?? "", json.RootElement.GetProperty("channel_seconds").GetDouble(), client);
            options.Validate(); return options;
        } catch (Exception ex) when (ex is IOException or JsonException or ArgumentException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException) { }
        return new ClockPanelOptions(ClientId: client);
    }

    internal static void Save(string settingsRoot, string bridgeRoot, ClockPanelOptions options)
    {
        options.Validate();
        AtomicWrite(Path.Combine(settingsRoot, "clock-panel.json"), JsonSerializer.Serialize(options, new JsonSerializerOptions { WriteIndented = true }));
        AtomicWrite(Path.Combine(bridgeRoot, "bridge.json"), JsonSerializer.Serialize(new { enabled = options.Enabled, client_id = options.ClientId }));
    }

    private static void AtomicWrite(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, json, new UTF8Encoding(false)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal sealed class ClockPanelState
{
    private string? _channel;
    private long _until;
    internal bool Select(string? channel, long milliseconds, double seconds)
    {
        if (channel is null || !Regex.IsMatch(channel, "\\A[0-9]{1,4}\\z")) return false;
        _channel = channel; _until = milliseconds + (long)(seconds * 1000); return true;
    }
    internal string Frame(DateTime local, long milliseconds) =>
        _channel is not null && milliseconds < _until ? _channel.PadLeft(4) :
        ((local.Hour % 12 == 0 ? 12 : local.Hour % 12).ToString().PadLeft(2) + "." + local.Minute.ToString("00"));
}

internal sealed class ClockPanelEvents
{
    private readonly string _path;
    private long _offset;
    private string _identity = "";
    private byte[] _pending = Array.Empty<byte>();
    internal ClockPanelEvents(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        _offset = file.Length; _identity = Identity(file);
    }
    internal string? Poll(string client)
    {
        if (!File.Exists(_path)) return null;
        using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var identity = Identity(file);
        if (identity != _identity || file.Length < _offset) { _offset = 0; _pending = Array.Empty<byte>(); }
        _identity = identity; file.Position = _offset;
        var buffer = new byte[65536]; var count = file.Read(buffer, 0, buffer.Length); _offset = file.Position;
        var data = new byte[_pending.Length + count];
        Buffer.BlockCopy(_pending, 0, data, 0, _pending.Length); Buffer.BlockCopy(buffer, 0, data, _pending.Length, count);
        string? latest = null; int start = 0;
        for (int i = 0; i < data.Length; i++) if (data[i] == (byte)'\n') {
            try {
                using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(data, start, i - start).TrimStart('\uFEFF'));
                var json = doc.RootElement;
                if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("type", out var type) && type.GetString() == "channel_changed" &&
                    json.TryGetProperty("client_id", out var id) && id.GetString() == client && json.TryGetProperty("channel", out var channel) &&
                    channel.ValueKind == JsonValueKind.String && Regex.IsMatch(channel.GetString()!, "\\A[0-9]{1,4}\\z")) latest = channel.GetString();
            } catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            start = i + 1;
        }
        _pending = data.Length - start <= 65536 ? data[start..] : Array.Empty<byte>();
        return latest;
    }
    private static string Identity(FileStream file)
    {
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var info)) throw new IOException("Cannot identify the event file.");
        return info.Volume + ":" + info.IndexHigh + ":" + info.IndexLow;
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileInfoNative {
        internal uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);
}

internal sealed class ClockPanelOwnership : IDisposable
{
    private readonly FileStream _file;
    internal ClockPanelOwnership(string root, string serial)
    {
        Directory.CreateDirectory(root);
        _file = new FileStream(Path.Combine(root, "panel-" + serial + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        try { _file.Lock(0, 1); }
        catch { _file.Dispose(); throw; }
    }
    public void Dispose() => _file.Dispose();
}
