namespace Y2Kable;

// Pure entry state; the UI supplies a monotonic clock and performs the tune.
public sealed class ChannelNumberEntry
{
    public string Digits { get; private set; } = "";
    public bool Pending { get; private set; }
    public long LastInputMs { get; private set; }
    public const int EntryWaitMs = 1800;
    public const int ConfirmationMs = 1500;
    public bool Add(int digit, int width, long now)
    {
        if (digit is < 0 or > 9) throw new ArgumentOutOfRangeException(nameof(digit));
        if (!Pending) Digits = "";
        Digits += digit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Pending = true; LastInputMs = now;
        return Digits.Length >= Math.Clamp(width, 2, 6);
    }
    public bool Due(long now) => Pending && now - LastInputMs >= EntryWaitMs;
    public bool CaretVisible(long now) => Pending && (now - LastInputMs) / 450 % 2 == 0;
    public void Confirm() => Pending = false;
    public void Clear() { Digits = ""; Pending = false; }
}
