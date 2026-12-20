namespace Y2Kable;

// Keep successive presses useful while VLC temporarily reports time zero during a seek.
internal sealed class LiveRewind
{
    private long? _target;
    private DateTime _requestedAt = DateTime.MinValue;
    public const long StepMilliseconds = 30_000;

    public long? Request(bool seekable, long time, long length, float position, DateTime now)
    {
        if (!seekable) return null;
        var pending = _target.HasValue && (now - _requestedAt).TotalSeconds < 3;
        var current = time;
        if (pending)
            current = current > 0 ? Math.Min(current, _target!.Value) : _target!.Value;
        else if (current <= 0 && length > 0 && position is > 0 and <= 1)
            current = (long)(length * (double)position);
        if (current <= 0) return null;
        _target = Math.Max(0, current - StepMilliseconds);
        _requestedAt = now;
        return _target;
    }

    public void Reset() { _target = null; _requestedAt = DateTime.MinValue; }
}
