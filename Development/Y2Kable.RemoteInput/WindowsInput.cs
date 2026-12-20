using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Y2Kable.RemoteInput;

public static class WindowsInput
{
    public const int InputMessage = 0xff, DeviceChangeMessage = 0xfe;
    public static void Register(nint target, bool exclusive)
    {
        RawDevice[] devices = [new() { Page = 1, Usage = 6, Flags = 0x2000u | (exclusive ? 0x30u : 0), Target = target }];
        if (!RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RawDevice>())) throw new Win32Exception();
    }
    public static void Remove()
    {
        RawDevice[] devices = [new() { Page = 1, Usage = 6, Flags = 1 }];
        if (!RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RawDevice>())) throw new Win32Exception();
    }
    public static string DeviceName(nint device)
    {
        uint count = 0;
        if (GetRawInputDeviceInfo(device, 0x20000007, null, ref count) == uint.MaxValue) throw new Win32Exception();
        var name = new StringBuilder((int)count + 1);
        if (GetRawInputDeviceInfo(device, 0x20000007, name, ref count) == uint.MaxValue) throw new Win32Exception();
        return name.ToString();
    }
    public static List<string> Receivers()
    {
        uint count = 0, size = (uint)Marshal.SizeOf<DeviceListItem>();
        if (GetRawInputDeviceList(null, ref count, size) == uint.MaxValue) throw new Win32Exception();
        var items = new DeviceListItem[count];
        if (GetRawInputDeviceList(items, ref count, size) == uint.MaxValue) throw new Win32Exception();
        return items.Take((int)count).Where(i => i.Type == 1).Select(i => DeviceName(i.Device))
            .Where(n => n.Contains("VID_20A0&PID_0006", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
    }
    public static KeyPacket? Read(nint input, Dictionary<nint, string> names)
    {
        uint size = 0, headerSize = (uint)Marshal.SizeOf<RawHeader>();
        if (GetRawInputData(input, 0x10000003, 0, ref size, headerSize) == uint.MaxValue) throw new Win32Exception();
        if (size < headerSize + Marshal.SizeOf<RawKeyboard>() || size > 65536) return null;
        nint data = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(input, 0x10000003, data, ref size, headerSize) == uint.MaxValue) throw new Win32Exception();
            var header = Marshal.PtrToStructure<RawHeader>(data);
            if (header.Type != 1) return null;
            if (!names.TryGetValue(header.Device, out string? name)) names[header.Device] = name = DeviceName(header.Device);
            var key = Marshal.PtrToStructure<RawKeyboard>(data + (int)headerSize);
            if (key.Key == 255 || key.Key == 0 || key.Scan == 255) return null;
            int vk = key.Key;
            if (vk == 16) vk = key.Scan == 0x36 ? 161 : 160;
            if (vk == 17) vk = (key.Flags & 2) != 0 ? 163 : 162;
            if (vk == 18) vk = (key.Flags & 2) != 0 ? 165 : 164;
            return new(name, vk, key.Scan, (key.Flags & 2) != 0, (key.Flags & 1) != 0);
        }
        finally { Marshal.FreeHGlobal(data); }
    }
    public static string Text(RoutedKey key)
    {
        if (key.Packet.Released || InputRouter.IsModifier(key.Packet.Key)) return "";
        var state = new byte[256];
        state[key.Packet.Key] = 0x80;
        if ((key.Modifiers & KeyModifiers.Shift) != 0) state[16] = 0x80;
        if ((key.Modifiers & KeyModifiers.Control) != 0) state[17] = 0x80;
        if ((key.Modifiers & KeyModifiers.Alt) != 0) state[18] = 0x80;
        state[20] = (byte)(GetKeyState(20) & 1);
        var output = new StringBuilder(8);
        int length = ToUnicodeEx((uint)key.Packet.Key, (uint)key.Packet.Scan, state, output, 8, 4, GetKeyboardLayout(0));
        return length > 0 ? output.ToString(0, Math.Min(length, output.Length)) : "";
    }
    [StructLayout(LayoutKind.Sequential)] struct RawDevice { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)] struct DeviceListItem { public nint Device; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] struct RawHeader { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(LayoutKind.Sequential)] struct RawKeyboard { public ushort Scan, Flags, Reserved, Key; public uint Message, Extra; }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] static extern uint GetRawInputDeviceList([In, Out] DeviceListItem[]? devices, ref uint count, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetRawInputDeviceInfo(nint device, uint command, StringBuilder? data, ref uint size);
    [DllImport("user32.dll", SetLastError = true)] static extern uint GetRawInputData(nint input, uint command, nint data, ref uint size, uint headerSize);
    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint key, uint scan, byte[] state, StringBuilder output, int size, uint flags, nint layout);
}
