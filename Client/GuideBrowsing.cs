namespace Y2Kable;

public static class GuideBrowsing
{
    public static DateTimeOffset Round(DateTimeOffset time) => new(
        time.Year, time.Month, time.Day, time.Hour, time.Minute < 30 ? 0 : 30, 0, time.Offset);
    public static DateTimeOffset Clamp(DateTimeOffset requested, DateTimeOffset now)
    {
        var first = Round(now);
        var last = first.AddDays(2);
        return requested < first ? first : requested > last ? last : requested;
    }
    public static DateTimeOffset PageStart(DateTimeOffset current, DateTimeOffset target, bool forward, int columns, DateTimeOffset now)
        => Clamp(Round(forward ? target : target.AddMinutes(-(columns - 1) * 30)), now);
    public static DateTimeOffset VisibleAnchor(DateTimeOffset start, DateTimeOffset stop, DateTimeOffset windowStart, DateTimeOffset windowStop)
    {
        var left = start > windowStart ? start : windowStart;
        var right = stop < windowStop ? stop : windowStop;
        return right > left ? left + (right - left) / 2 : windowStart;
    }
}
