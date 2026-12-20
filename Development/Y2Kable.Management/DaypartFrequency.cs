using Y2Kable.Core;

namespace Y2Kable.AdminTools;

// Null means inheritance; zero is an explicit exclusion. Stored with each channel assignment.
public sealed record DaypartFrequencies(int? Morning = null, int? Day = null, int? Evening = null,
    int? Night = null, int? LateNight = null)
{
    public int? At(int flag) => flag switch
    {
        1 => Morning, 2 => Day, 4 => Evening, 8 => Night, 16 => LateNight,
        _ => throw new ArgumentOutOfRangeException(nameof(flag))
    };
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => new[] { Morning, Day, Evening, Night, LateNight }
        .All(v => v is null or 0 || FrequencyChoice.All.Any(f => f.Value == v));
    public static DaypartFrequencies FromLegacy(int mask)
    {
        if (!DaypartPolicy.Valid(mask)) throw new InvalidDataException("Invalid saved time blocks; the original settings were preserved.");
        int? Value(int flag) => (DaypartPolicy.Effective(mask) & flag) != 0 ? null : 0;
        return new(Value(1), Value(2), Value(4), Value(8), Value(16));
    }
}

public sealed record DaypartFrequencyChoice(int? Value, string Label)
{
    public override string ToString() => Label;
    public static IReadOnlyList<DaypartFrequencyChoice> All { get; } =
        new[] { new DaypartFrequencyChoice(null, "Overall") }
        .Concat(FrequencyChoice.All.Select(f => new DaypartFrequencyChoice(f.Value, f.Name)))
        .Append(new(0, "Don't Air")).ToArray();
}
