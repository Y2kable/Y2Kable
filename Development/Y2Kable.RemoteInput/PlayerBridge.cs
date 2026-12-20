using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Y2Kable.RemoteInput;

public static class MapperConnection
{
    public const string Property = "Y2Kable.RemoteMapper.Bridge.v1";
    public const int Signature = 0x59324D31;
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static List<nint> Players()
    {
        List<nint> result = [];
        EnumWindows((window, _) => { if (GetProp(window, Property) == Signature) result.Add(window); return true; }, 0);
        return result;
    }
    public static bool Send(nint player, nint sender, MapperConfig config)
    {
        var text = JsonSerializer.Serialize(config, Json);
        if (text.Length > 30000) return false;
        nint data = Marshal.StringToHGlobalUni(text);
        try
        {
            var message = new CopyData { Tag = Signature, Size = (text.Length + 1) * 2, Data = data };
            return SendMessageTimeout(player, 0x4a, sender, ref message, 2, 150, out var result) != 0 && result == Signature;
        }
        finally { Marshal.FreeHGlobal(data); }
    }
    [StructLayout(LayoutKind.Sequential)] public struct CopyData { public nint Tag; public int Size; public nint Data; }
    private delegate bool EnumCallback(nint window, nint parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumCallback callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint GetProp(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint SendMessageTimeout(nint window, uint message, nint wparam, ref CopyData data, uint flags, uint timeout, out nint result);
}

// Opt-in bridge. Only a running mapper can lease it; no saved player setting or startup work.
public sealed class PlayerBridge : IDisposable
{
    private readonly Window owner;
    private readonly nint handle;
    private readonly HwndSource source;
    private readonly Func<bool> active;
    private readonly Action<RoutedKey> dispatch;
    private readonly Action reset;
    private readonly Action? wake;
    private readonly DispatcherTimer watchdog;
    private readonly InputRouter router = new();
    private readonly Dictionary<nint, string> names = [];
    private readonly List<Window> windows = [];
    private string lastConfig = "";
    private long expires;
    private nint sender;
    private bool requested, requestedByMapper, registered, disposed;
    private nint irSender;
    private long irSequence, irExpires;
    private RemoteAction? irHeld;
    private readonly DispatcherTimer irWatchdog;

    public PlayerBridge(Window owner, Func<bool> active, Action<RoutedKey> dispatch, Action reset, Action? wake = null)
    {
        this.wake=wake; this.owner = owner; this.active = active; this.dispatch = dispatch; this.reset = reset;
        handle = new WindowInteropHelper(owner).Handle;
        source = HwndSource.FromHwnd(handle);
        source.AddHook(Hook);
        SetProp(handle, MapperConnection.Property, MapperConnection.Signature);
        SetProp(handle, DirectIrConnection.Property, DirectIrConnection.Signature);
        irWatchdog = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(250) };
        irWatchdog.Tick += (_, _) => { if (Environment.TickCount64 >= irExpires || !IsWindow(irSender) || !owner.IsEnabled || !active()) ClearIr(); };
        watchdog = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(500) };
        watchdog.Tick += (_, _) => Refresh();
        TrackWindow(owner);
    }
    public void TrackWindow(Window window)
    {
        if (windows.Contains(window)) return;
        windows.Add(window);
        window.Activated += ActivationChanged;
        window.Deactivated += ActivationChanged;
        window.IsEnabledChanged += EnabledChanged;
    }
    private void EnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();
    private void ActivationChanged(object? sender, EventArgs e)
    {
        Refresh();
        owner.Dispatcher.BeginInvoke(Refresh, DispatcherPriority.Input);
    }
    private void Refresh()
    {
        if (disposed) return;
        if (irHeld is not null && (!owner.IsEnabled || !active() || requested)) ClearIr();
        if (requested && (Environment.TickCount64 >= expires || !IsWindow(sender)))
        { requested = false; lastConfig = ""; watchdog.Stop(); }
        bool enable = requested && owner.IsEnabled && active();
        if (enable == registered) return;
        try
        {
            if (enable) WindowsInput.Register(handle, exclusive: true);
            else WindowsInput.Remove();
            registered = enable;
            router.Reset(); names.Clear(); reset();
        }
        catch (Exception ex)
        {
            requested = false; lastConfig = ""; watchdog.Stop();
            System.Diagnostics.Trace.WriteLine("Remote mapper input: " + ex.Message);
            // Try to restore legacy input if a registration change failed.
            try { WindowsInput.Remove(); registered = false; } catch { }
        }
    }
    private nint Hook(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == 0x4a && lparam != 0)
        {
            var data = Marshal.PtrToStructure<MapperConnection.CopyData>(lparam);
            if (data.Tag == DirectIrConnection.Signature)
            {
                handled = true;
                if (requested || registered || data.Size is < 2 or > 2048 || (data.Size & 1) != 0 || data.Data == 0 || !IsWindow(wparam)) return 0;
                try
                {
                    var command = JsonSerializer.Deserialize<DirectIrCommand>(Marshal.PtrToStringUni(data.Data, data.Size / 2)?.TrimEnd('\0') ?? "");
                    if (command is null || command.Sequence <= 0 || !Enum.IsDefined(command.Action)) return 0;
                    if (!owner.IsEnabled) { ClearIr(); return 0; }
                    if (irSender == wparam && command.Sequence <= irSequence) return 0;
                    if (irHeld is not null && irSender != wparam) return 0;
                    irSender = wparam; irSequence = command.Sequence;
                    if (command.Released)
                    {
                        if (irHeld != command.Action) return 0;
                        DispatchIr(new(new("Direct IR", 0, 0, false, true), false, KeyModifiers.None, command.Action, true));
                        irHeld = null; irWatchdog.Stop();
                    }
                    else
                    {
                        if (command.Repeat && (irHeld != command.Action || !InputRouter.Repeats(command.Action))) return 0;
                        if (!command.Repeat) { ClearIr(); irHeld = command.Action; }
                        irExpires = Environment.TickCount64 + 1500; irWatchdog.Start();
                        DispatchIr(new(new("Direct IR", 0, 0, false, false), command.Repeat, KeyModifiers.None, command.Action, true));
                    }
                    return DirectIrConnection.Signature;
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException) { return 0; }
            }
            if (data.Tag != MapperConnection.Signature) return 0;
            handled = true;
            if (data.Size is < 2 or > 60002 || (data.Size & 1) != 0 || data.Data == 0 || !IsWindow(wparam)) return 0;
            try
            {
                var text = Marshal.PtrToStringUni(data.Data, data.Size / 2)?.TrimEnd('\0') ?? "";
                if (text != lastConfig)
                {
                    var config = JsonSerializer.Deserialize<MapperConfig>(text);
                    if (config is null || config.Validate() is not null) return 0;
                    router.Configure(config); reset();
                    requested = config.Enabled;
                    requestedByMapper = config.Enabled;
                    lastConfig = text;
                }
                sender = wparam; expires = Environment.TickCount64 + 3500;
                if (requested) watchdog.Start(); else watchdog.Stop();
                Refresh();
                return requestedByMapper && active() && !registered ? 0 : MapperConnection.Signature;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or NullReferenceException) { return 0; }
        }
        if (message == WindowsInput.DeviceChangeMessage) { names.Clear(); router.Reset(); reset(); }
        if (message == WindowsInput.InputMessage && registered)
        {
            try
            {
                if (active() && owner.IsEnabled)
                {
                    var packet = WindowsInput.Read(lparam, names);
                    if (packet is not null && router.Route(packet) is { } routed) dispatch(routed);
                }
                else Refresh();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("Remote mapper read: " + ex.Message);
                requested = false; lastConfig = ""; Refresh(); watchdog.Stop();
            }
            // Let DefWindowProc free foreground raw input. Do not mark WM_INPUT handled.
        }
        return 0;
    }
    private void DispatchIr(RoutedKey input)
    {
        // Acknowledge the mapper immediately; activation must not block its USB reader.
        owner.Dispatcher.BeginInvoke(() => {
            if(disposed || !owner.IsEnabled) return;
            if(!input.Packet.Released && !input.Repeat && !active()) wake?.Invoke();
            dispatch(input);
        },DispatcherPriority.Input);
    }
    public void Dispose()
    {
        if (disposed) return;
        requested = false; Refresh(); disposed = true;
        watchdog.Stop();
        ClearIr(); irWatchdog.Stop(); RemoveProp(handle, DirectIrConnection.Property);
        source.RemoveHook(Hook); RemoveProp(handle, MapperConnection.Property);
        foreach (var window in windows)
        {
            window.Activated -= ActivationChanged; window.Deactivated -= ActivationChanged;
            window.IsEnabledChanged -= EnabledChanged;
        }
    }
    private void ClearIr()
    {
        if (irHeld is not null) reset();
        irHeld = null; irWatchdog.Stop();
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint RemoveProp(nint window, string name);
    [DllImport("user32.dll")] static extern bool IsWindow(nint window);
}
