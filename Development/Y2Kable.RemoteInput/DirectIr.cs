using System.Runtime.InteropServices;
using System.Text.Json;

namespace Y2Kable.RemoteInput;

// Separate action transport: no synthetic keyboard input and no Raw Input registration.
public sealed record DirectIrCommand(long Sequence, RemoteAction Action, bool Released, bool Repeat);
public static class DirectIrConnection
{
    public const string Property = "Y2Kable.RemoteMapper.IR.v1";
    public const int Signature = 0x59324931;
    public static bool Supported(nint window) => GetProp(window, Property) == Signature;
    public static bool Send(nint player, nint sender, DirectIrCommand command)
    {
        var text = JsonSerializer.Serialize(command);
        nint memory = Marshal.StringToHGlobalUni(text);
        try
        {
            var data = new MapperConnection.CopyData { Tag = Signature, Size = (text.Length + 1) * 2, Data = memory };
            return SendMessageTimeout(player, 0x4a, sender, ref data, 2, 150, out var result) != 0 && result == Signature;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint GetProp(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint SendMessageTimeout(nint window, uint message, nint sender, ref MapperConnection.CopyData data, uint flags, uint timeout, out nint result);
}
