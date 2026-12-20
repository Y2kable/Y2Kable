namespace Y2Kable;

// Monotonic times are supplied by the UI's Stopwatch; playback can be paused.
public sealed class OnDemandTransport
{
    public const long VisibleMs = 4_000;
    private long _hideAt;
    private long? _pendingPosition;
    private long _pendingUntil;

    public void Show(long now) => _hideAt = now + VisibleMs;
    public double Opacity(long now) => Math.Clamp((_hideAt - now) / 300.0, 0, 1);
    public void Clear() { _hideAt = 0; _pendingPosition = null; }

    public long Position(long reported, long duration, long now)
    {
        if (_pendingPosition is { } target &&
            (now >= _pendingUntil || Math.Abs(reported - target) < 1_000))
            _pendingPosition = null;
        return Math.Clamp(_pendingPosition ?? reported, 0, duration > 0 ? duration : long.MaxValue);
    }

    public long Seek(long reported, long duration, long delta, long now)
    {
        var current = Position(reported, duration, now);
        var maximum = duration > 0 ? Math.Max(0, duration - 1_000) : long.MaxValue;
        var target = Math.Clamp(current + delta, 0, maximum);
        _pendingPosition = target;
        _pendingUntil = now + 1_500;
        Show(now);
        return target;
    }

    public static string TimeText(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return time.TotalHours >= 1
            ? $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }
}
