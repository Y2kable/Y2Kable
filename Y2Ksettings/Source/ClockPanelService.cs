using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal interface IClockPanelDevice
{
    Task<string[]> ListAsync(CancellationToken stop);
    Task WriteAsync(string serial, string text, CancellationToken stop);
}

internal sealed class TdUsbClockPanel : IClockPanelDevice
{
    private readonly string _executable;
    private readonly SemaphoreSlim _commands = new(1, 1);
    internal TdUsbClockPanel(string executable) => _executable = executable;
    private async Task<string> RunAsync(CancellationToken stop, params string[] arguments)
    {
        await _commands.WaitAsync(stop).ConfigureAwait(false);
        try { return await RunCoreAsync(stop, arguments).ConfigureAwait(false); }
        finally { _commands.Release(); }
    }
    private async Task<string> RunCoreAsync(CancellationToken stop, string[] arguments)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop); timeout.CancelAfter(2000);
        using var process = new Process { StartInfo = new ProcessStartInfo(_executable) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        }};
        foreach (var arg in arguments) process.StartInfo.ArgumentList.Add(arg);
        if (!process.Start()) throw new IOException("Panel control tool could not start.");
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var result = await output.ConfigureAwait(false); var detail = await error.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException(string.IsNullOrWhiteSpace(detail) ? "Panel disconnected." : detail.Trim());
            return result.Trim();
        } catch (OperationCanceledException) {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (stop.IsCancellationRequested) throw;
            throw new IOException("Panel did not respond; retrying.");
        }
    }
    public async Task<string[]> ListAsync(CancellationToken stop) => (await RunAsync(stop, "tdfa1104", "list")).Split(new[] { ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public async Task WriteAsync(string serial, string text, CancellationToken stop) => await RunAsync(stop, "tdfa1104:" + serial, "set", text);
}

internal sealed class ClockPanelService : IDisposable
{
    private readonly string _settingsRoot, _bridgeRoot;
    private readonly IClockPanelDevice _device;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private volatile ClockPanelOptions _options;
    private volatile string _status = "Starting clock…";
    private volatile string _preview = "";
    private string? _test;
    private int _disposed;
    private int _refresh;
    private readonly object _configGate = new();
    internal string Status => _status;
    internal string Preview => _preview;
    internal ClockPanelOptions Options => _options;

    internal ClockPanelService(string settingsRoot, string bridgeRoot, IClockPanelDevice device, bool testing = false)
    {
        _settingsRoot = settingsRoot; _bridgeRoot = bridgeRoot; _device = device;
        try { _options = ClockPanelStore.Load(settingsRoot, bridgeRoot); if (!testing) ClockPanelStore.Save(settingsRoot, bridgeRoot, _options); }
        catch (Exception ex) { _options = new ClockPanelOptions(Enabled: false); _status = "Clock settings need attention: " + ex.Message; }
        _worker = testing ? Task.CompletedTask : Task.Run(RunAsync);
        if (testing) _status = "Preview — hardware is not used";
    }
    internal void Configure(ClockPanelOptions options)
    {
        lock (_configGate) { options.Validate(); ClockPanelStore.Save(_settingsRoot, _bridgeRoot, options); _options = options; }
    }
    internal void UsePcTime()
    {
        lock (_configGate) Configure(_options with { ManualTime = false, ManualSetUtc = null });
        Interlocked.Exchange(ref _refresh, 1);
    }
    internal void SetManualTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero || time >= TimeSpan.FromDays(1)) throw new ArgumentOutOfRangeException(nameof(time));
        lock (_configGate) Configure(_options with { ManualTime = true, ManualSeconds = time.TotalSeconds, ManualSetUtc = DateTimeOffset.UtcNow });
        Interlocked.Exchange(ref _refresh, 1);
    }
    internal void Test() => Interlocked.Exchange(ref _test, "1234");
    internal Task<string[]> DetectAsync() => _device.ListAsync(_stop.Token);

    private async Task RunAsync()
    {
        ClockPanelOwnership? ownership = null;
        string activeSerial = "", activeClient = "", lastFrame = "";
        ClockPanelEvents? events = null;
        var state = new ClockPanelState();
        var clock = new ClockPanelTime();
        long nextWrite = 0; bool failed = false;
        try {
            while (!_stop.IsCancellationRequested) {
                var options = _options;
                try {
                    if (!options.Enabled || activeSerial != options.Serial || activeClient != options.ClientId) {
                        if (ownership is not null) {
                            await ClearAsync(activeSerial); ownership.Dispose(); ownership = null;
                        }
                        activeSerial = options.Serial; activeClient = options.ClientId;
                        lastFrame = ""; nextWrite = 0; failed = false; state = new ClockPanelState(); events = null;
                    }
                    if (!options.Enabled) { _status = "Clock is off"; _preview = ""; await Task.Delay(200, _stop.Token); continue; }
                    if (string.IsNullOrEmpty(options.Serial)) {
                        var found = await _device.ListAsync(_stop.Token);
                        if (found.Length == 1) {
                            // Save only if a UI change did not happen during discovery.
                            lock (_configGate) { if (ReferenceEquals(_options, options)) Configure(options with { Serial = found[0] }); }
                        } else _status = found.Length == 0 ? "Waiting for a TDFA1104 panel…" : "More than one panel found. Choose its serial number below.";
                        await Task.Delay(2000, _stop.Token); continue;
                    }
                    if (ownership is null) ownership = new ClockPanelOwnership(_bridgeRoot, options.Serial);
                    var now = Environment.TickCount64;
                    try {
                        events ??= new ClockPanelEvents(Path.Combine(_bridgeRoot, options.ClientId, "events.jsonl"));
                        var channel = events.Poll(options.ClientId);
                        if (channel is not null) state.Select(channel, now, options.ChannelSeconds);
                    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Clock continues even if viewer events are unavailable. */ }
                    var test = Interlocked.Exchange(ref _test, null);
                    if (test is not null) state.Select(test, now, options.ChannelSeconds);
                    if (Interlocked.Exchange(ref _refresh, 0) != 0) {
                        // Explicit recovery dismisses a held channel/test and retries the device now.
                        state = new ClockPanelState(); lastFrame = ""; nextWrite = 0; failed = false;
                    }
                    var frame = state.Frame(clock.Read(options, DateTime.Now, DateTimeOffset.UtcNow, now), now); _preview = frame;
                    if (now >= nextWrite || (!failed && frame != lastFrame)) {
                        try {
                            await _device.WriteAsync(options.Serial, frame, _stop.Token);
                            lastFrame = frame; failed = false; nextWrite = now + 5000;
                            _status = "Connected • " + options.Serial;
                        } catch (Exception ex) when (ex is not OperationCanceledException) {
                            failed = true; nextWrite = now + 2000; _status = "Panel unavailable; reconnecting. " + ex.Message;
                        }
                    }
                    await Task.Delay(100, _stop.Token);
                } catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
                catch (Exception ex) {
                    _status = "Waiting for panel access. " + ex.Message;
                    await Task.Delay(2000, _stop.Token);
                }
            }
        } catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally {
            if (ownership is not null) { await ClearAsync(activeSerial); ownership.Dispose(); }
            _preview = ""; _status = "Stopped";
        }
    }
    private async Task ClearAsync(string serial)
    {
        try { await _device.WriteAsync(serial, "    ", CancellationToken.None); } catch { }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel(); _worker.GetAwaiter().GetResult(); _stop.Dispose();
    }
}
