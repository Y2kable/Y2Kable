using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Y2Kable;

// Optional per-PC bridge. No USB calls or filesystem work on the viewer UI thread.
internal sealed class ClockPanelPublisher : IDisposable, IAsyncDisposable
{
    private readonly string _root;
    private readonly string _source;
    private readonly Channel<Selection> _pending = Channel.CreateBounded<Selection>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly Task _worker;
    private Selection? _last;
    private readonly object _gate = new();
    private sealed record Selection(string Id, string Number);

    internal ClockPanelPublisher(string? root = null, string source = "Y2Kable.Client")
    {
        _source = source;
        _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Y2Kable.ClockController");
        _worker = Task.Run(RunAsync);
    }

    internal void ChannelSelected(string id, string number, bool recall = false)
    {
        if (string.IsNullOrWhiteSpace(id) || number is null || !Regex.IsMatch(number, "\\A[0-9]{1,4}\\z")) return;
        lock (_gate)
        {
            var next = new Selection(id, number);
            // Info explicitly recalls the channel; reconnects and program-boundary retunes do not.
            if (!recall && next == _last) return;
            _last = next;
            _pending.Writer.TryWrite(next);
        }
    }

    private async Task RunAsync()
    {
        await foreach (var selection in _pending.Reader.ReadAllAsync())
        {
            try
            {
                var settingsPath = Path.Combine(_root, "bridge.json");
                if (!File.Exists(settingsPath)) continue;
                using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(settingsPath));
                var json = settings.RootElement;
                if (!json.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.True) continue;
                if (!json.TryGetProperty("client_id", out var clientValue) || clientValue.ValueKind != JsonValueKind.String) continue;
                var client = clientValue.GetString();
                if (client is null || !Regex.IsMatch(client, "\\A[A-Za-z0-9_-]{1,64}\\z")) continue;
                var folder = Path.Combine(_root, client);
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "events.jsonl");
                // Bound disk usage. Replacement is detected by the controller's event reader.
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                    File.Move(path, Path.Combine(folder, "events.previous.jsonl"), overwrite: true);
                var line = JsonSerializer.Serialize(new {
                    type = "channel_changed", client_id = client, channel = selection.Number,
                    utc = DateTimeOffset.UtcNow, source = _source
                }) + "\n";
                await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(line));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException)
            {
                // An absent, locked or misconfigured clock must never interrupt TV playback.
                Debug.WriteLine("Clock panel bridge: " + ex.Message);
            }
        }
    }

    public void Dispose() => _pending.Writer.TryComplete();
    public async ValueTask DisposeAsync()
    {
        Dispose();
        await _worker;
    }
}
