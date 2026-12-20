namespace Y2Kable;

// VLC 3 stops synchronously. Keep that wait off WPF and discard superseded tunes.
public sealed class PlaybackSwitchQueue(Action stop, Func<Task, Task>? awaitStop = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1);
    private int _generation;
    private volatile bool _closed;
    private bool _stopped; // Access only while holding the gate.

    // Reserve the player before a following Stop/Play request. Capture and
    // disposal share this gate so a late snapshot can never touch a freed player.
    public async Task<T?> ReadAsync<T>(Func<T?> read) where T : class
    {
        var generation = Volatile.Read(ref _generation);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed || generation != Volatile.Read(ref _generation)) return null;
            return await Task.Run(read).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> SwitchAsync(Action? play)
    {
        var generation = Interlocked.Increment(ref _generation);
        if (play is not null) await Task.Delay(100).ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed || generation != Volatile.Read(ref _generation)) return false;
            if (!_stopped)
            {
                var stopping = Task.Run(stop);
                await (awaitStop?.Invoke(stopping) ?? stopping).ConfigureAwait(false);
                _stopped = true;
            }
            if (play is null) return generation == Volatile.Read(ref _generation);
            return await Task.Run(() =>
            {
                if (_closed || generation != Volatile.Read(ref _generation)) return false;
                _stopped = false;
                play();
                return true;
            }).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        Interlocked.Increment(ref _generation);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(stop).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
