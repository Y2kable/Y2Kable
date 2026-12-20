namespace Y2Kable.Core;

public static class DaypartPolicy
{
    public const int Morning = 1, Day = 2, Evening = 4, Night = 8, LateNight = 16, All = 31;
    public static bool Valid(int mask) => mask >= 0 && (mask & ~All) == 0;
    public static int Effective(int mask) => mask == 0 ? All : mask;
    public static int At(TimeSpan time) => time.TotalHours switch
    { < 5 => LateNight, < 10 => Morning, < 16 => Day, < 21 => Evening, _ => Night };
    public static bool Allows(int mask, TimeSpan time) => (Effective(mask) & At(time)) != 0;
}
