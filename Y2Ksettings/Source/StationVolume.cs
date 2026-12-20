using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Y2Kable.RemoteInput;

// Ask Station before the player bridge activates TV. Station accepts only when
// its own launched emulator is foreground; no focus change or master-volume API.
internal static class StationVolume
{
    private static readonly uint Message = RegisterWindowMessage("Y2Kstation.Volume.v1");
    private static readonly HashSet<RemoteAction> Captured = new();
    internal static bool TryRoute(IrEdge edge)
    {
        int action = edge.Action == RemoteAction.VolumeUp ? 1 : edge.Action == RemoteAction.VolumeDown ? 2 : edge.Action == RemoteAction.Mute ? 3 : 0;
        if (action == 0) return false;
        if (edge.Released) return Captured.Remove(edge.Action);
        // A held key stays assigned to its initial destination through release.
        if (edge.Repeat && !Captured.Contains(edge.Action)) return false;
        bool accepted = false;
        EnumWindows((window, _) =>
        {
            if (GetProp(window, "Y2Kstation.Volume.v1") == IntPtr.Zero) return true;
            if (SendMessageTimeout(window, Message, new IntPtr(action), edge.Repeat ? new IntPtr(1) : IntPtr.Zero, 0x22, 100, out var result) != IntPtr.Zero && result != IntPtr.Zero)
            { accepted = true; return false; }
            return true;
        }, IntPtr.Zero);
        if (accepted) Captured.Add(edge.Action);
        return accepted || Captured.Contains(edge.Action);
    }
    private delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}
