namespace Y2Kable.RemoteInput;

public enum RemoteAction
{
    Mute, VolumeUp, VolumeDown, ChannelUp, ChannelDown, LastChannel,
    Guide, Info, QuickMenu, Favorites, Up, Down, Left, Right, Select, Back,
    Pause, Rewind, Live, Power, Fullscreen,
    Digit0, Digit1, Digit2, Digit3, Digit4, Digit5, Digit6, Digit7, Digit8, Digit9,
    Crop43, Aux, ForgetSeries // Append only: existing saved profiles and message IDs must remain stable.
}

[Flags] public enum KeyModifiers { None = 0, Shift = 1, Control = 2, Alt = 4, Windows = 8 }
public sealed record KeyChord(int Key, KeyModifiers Modifiers)
{
    public override string ToString() => (Modifiers == 0 ? "" : Modifiers + " + ") +
        (Key is >= 48 and <= 57 or >= 65 and <= 90 ? ((char)Key).ToString() :
        Key switch { 187 => "= / +", 189 => "-", 191 => "/", 188 => ",", 190 => ".", 13 => "Enter", 8 => "Backspace",
            _ => System.Windows.Input.KeyInterop.KeyFromVirtualKey(Key).ToString() });
}
public sealed record Binding(KeyChord Input, RemoteAction Action);
public sealed record MapperConfig
{
    public int Version { get; init; } = 1;
    public bool Enabled { get; init; }
    public string Device { get; init; } = "";
    public List<Binding> Bindings { get; init; } = [];

    public string? Validate()
    {
        if (Version != 1) return "Unsupported mapping version.";
        if (Device.Length > 2048 || Bindings.Count > 128) return "Mapping is too large.";
        if (Enabled && string.IsNullOrWhiteSpace(Device)) return "Choose a receiver first.";
        if (Bindings.Any(b => b is null || b.Input is null || b.Input.Key is < 1 or > 254 ||
            InputRouter.IsModifier(b.Input.Key) || ((int)b.Input.Modifiers & ~15) != 0 || !Enum.IsDefined(b.Action)))
            return "Invalid button assignment.";
        if (Bindings.GroupBy(b => b.Input).Any(g => g.Count() > 1)) return "A received key is assigned more than once.";
        return null;
    }
}

public sealed record KeyPacket(string Device, int Key, int Scan, bool Extended, bool Released);
public sealed record RoutedKey(KeyPacket Packet, bool Repeat, KeyModifiers Modifiers, RemoteAction? Action, bool FromRemote);

// Device attribution happens before mapping. No global key injection or keyboard hooks.
public sealed class InputRouter
{
    private MapperConfig config = new();
    private readonly Dictionary<string, HashSet<int>> pressed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Device, int Key), RemoteAction> heldActions = [];
    public void Configure(MapperConfig value)
    {
        var error = value.Validate();
        if (error is not null) throw new ArgumentException(error);
        config = value with { Bindings = value.Bindings.ToList() };
        Reset();
    }
    public void Reset() { pressed.Clear(); heldActions.Clear(); }
    public static bool IsModifier(int key) => key is 16 or 17 or 18 or 91 or 92 or >= 160 and <= 165;
    public static bool Repeats(RemoteAction action) => action is RemoteAction.VolumeUp or RemoteAction.VolumeDown
        or RemoteAction.ChannelUp or RemoteAction.ChannelDown or RemoteAction.Up or RemoteAction.Down or RemoteAction.Left or RemoteAction.Right;

    public RoutedKey? Route(KeyPacket packet)
    {
        var device = packet.Device.ToUpperInvariant();
        if (!pressed.TryGetValue(device, out var keys)) pressed[device] = keys = [];
        bool repeat = !packet.Released && !keys.Add(packet.Key);
        if (packet.Released) keys.Remove(packet.Key);
        var mods = KeyModifiers.None;
        if (keys.Overlaps([16, 160, 161])) mods |= KeyModifiers.Shift;
        if (keys.Overlaps([17, 162, 163])) mods |= KeyModifiers.Control;
        if (keys.Overlaps([18, 164, 165])) mods |= KeyModifiers.Alt;
        if (keys.Overlaps([91, 92])) mods |= KeyModifiers.Windows;
        bool remote = config.Enabled && packet.Device.Equals(config.Device, StringComparison.OrdinalIgnoreCase);
        if (!remote) return new(packet, repeat, mods, null, false);
        if (IsModifier(packet.Key)) return null;
        var id = (device, packet.Key);
        if (packet.Released)
        {
            if (heldActions.Remove(id, out var held)) return new(packet, false, mods, held, true);
            return null;
        }
        RemoteAction action;
        if (repeat)
        {
            if (!heldActions.TryGetValue(id, out action) || !Repeats(action)) return null;
        }
        else
        {
            var binding = config.Bindings.FirstOrDefault(b => b.Input == new KeyChord(packet.Key, mods));
            if (binding is null) return null; // Unassigned remote keys never fall through to player shortcuts.
            action = binding.Action;
            heldActions[id] = action;
        }
        return new(packet, repeat, mods, action, true);
    }
}
