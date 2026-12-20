namespace Y2Kable.Core;

// Stored on a program's channel assignment, never in the ordinary ad library.
public sealed record ProgramBumper(NetworkBumper Video, string? NetworkKey = null)
{
    // Order in PreShowBumpers is the playback order within each scope. Keep the
    // mode with each entry so filtering local/remote files cannot drop the mode.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlayAll { get; init; }

    public static void Validate(ProgramBumper[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0) return;
        var modes = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var value in values) {
            if (value?.Video is null || value.NetworkKey is {Length:0} or {Length:>256}) throw new ArgumentException("Invalid pre-show bumper assignment.");
            var scope = value.NetworkKey ?? "";
            if (!modes.TryAdd(scope, value.PlayAll) && modes[scope] != value.PlayAll)
                throw new ArgumentException("Choose one playback mode for each pre-show bumper list.");
            if (modes.Count > 32) throw new ArgumentException("Too many pre-show bumper assignments.");
            value.Video.Validate();
        }
    }
}
