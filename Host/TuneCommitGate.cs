namespace Y2Kable;

// UI-thread owned. Selecting a channel does not open media; only taking the
// settled selection does. The generation also invalidates asynchronous results.
public sealed class TuneCommitGate<T>(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long _selectedAt;
    private long _generation;
    private T? _selection;
    private bool _pending;
    private bool _deferred;
    public TimeSpan SettleDelay { get; set; } = TimeSpan.FromSeconds(1);

    public long Request(T selection, bool deferred)
    {
        _selection = selection;
        _selectedAt = _clock.GetTimestamp();
        _deferred = deferred;
        _pending = true;
        return ++_generation;
    }

    public bool TryTake(out T selection, out long generation)
    {
        selection = default!;
        generation = _generation;
        if (!_pending || (_deferred && _clock.GetElapsedTime(_selectedAt) < SettleDelay))
            return false;
        _pending = false;
        selection = _selection!;
        return true;
    }

    public bool IsCurrent(long generation) => generation == _generation;
    public void Cancel() { _pending = false; _selection = default; ++_generation; }
}
