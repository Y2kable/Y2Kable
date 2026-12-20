using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
namespace Y2Kable;

// Applied after decoding, so direct files, Direct Play and FFmpeg streams use
// the same leveling. This reduces loudness jumps without changing source files.
public static class PlaybackAudioPolicy
{
    public static string[] Options(params string[] existing) => existing.Concat(new[] {
        "--audio-filter=compressor", "--compressor-threshold=-25", "--compressor-ratio=6",
        "--compressor-knee=6", "--compressor-attack=5", "--compressor-release=300",
        "--compressor-rms-peak=0", "--compressor-makeup-gain=6"
    }).ToArray();
    // VLC 3's MediaPlayer creates its own empty audio-filter variable instead
    // of inheriting --audio-filter. Bind through VLC's checked variable API
    // before the first input; no structure offsets or audio callback replacement.
    // This adapter is intentionally limited to the packaged, tested ABI.
    public static bool Enable(MediaPlayer player)
    {
        if(IntPtr.Size!=8)return false;
        var lib=GetModuleHandle("libvlc.dll");var core=GetModuleHandle("libvlccore.dll");
        if(lib==IntPtr.Zero||core==IntPtr.Zero)return false;
        var versionAddress=GetProcAddress(lib,"libvlc_get_version");var setAddress=GetProcAddress(core,"var_SetChecked");
        if(versionAddress==IntPtr.Zero||setAddress==IntPtr.Zero)return false;
        string version=Marshal.PtrToStringUTF8(Marshal.GetDelegateForFunctionPointer<VersionFn>(versionAddress)())??"";
        if(!version.StartsWith("3.0.23 ",StringComparison.Ordinal))return false;
        var value=Marshal.StringToCoTaskMemUTF8("compressor");
        try {return Marshal.GetDelegateForFunctionPointer<SetFn>(setAddress)(player.NativeReference,"audio-filter",0x40,new VlcValue{Pointer=value})==0;}
        finally{Marshal.FreeCoTaskMem(value);}
    }
    [StructLayout(LayoutKind.Explicit,Size=8)] private struct VlcValue {[FieldOffset(0)]public IntPtr Pointer;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr VersionFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetFn(IntPtr obj,[MarshalAs(UnmanagedType.LPUTF8Str)]string name,int type,VlcValue value);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module,string name);
}
