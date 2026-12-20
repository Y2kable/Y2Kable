using System.Runtime.InteropServices;
namespace Y2Kable.Core;

public static class NetworkMediaPath
{
    // Persist the network address rather than an interactive-session drive letter.
    // This grants no access: the Host service account still needs share permission.
    public static string Normalize(string path)
    {
        var full=Path.GetFullPath(path);
        if(!OperatingSystem.IsWindows()||full.StartsWith(@"\\")||full.Length<3||full[1]!=':')return full;
        int bytes=65536;
        var buffer=Marshal.AllocHGlobal(bytes);
        try{var result=WNetGetUniversalName(full,1,buffer,ref bytes);if(result is 2250 or 1200 or 1201)return full;if(result!=0)throw new IOException("Could not resolve the network media location.",new System.ComponentModel.Win32Exception(result));return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer))??throw new IOException("Network media location was empty.");}
        finally{Marshal.FreeHGlobal(buffer);}
    }
    [DllImport("mpr.dll",CharSet=CharSet.Unicode)]static extern int WNetGetUniversalName(string path,int level,IntPtr buffer,ref int bytes);
}
