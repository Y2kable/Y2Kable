using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static class Win32MonitorPower {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, out uint type, out uint current, out uint maximum);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);

    public static void SetPower(string device, uint value) {
        if (value != 1 && value != 4) throw new ArgumentException("Only on (1) and off (4) are allowed.");
        IntPtr logical = IntPtr.Zero;
        int matches = 0;
        MonitorCallback callback = delegate(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data) {
            MonitorInfo info = new MonitorInfo();
            info.Size = Marshal.SizeOf(typeof(MonitorInfo));
            if (GetMonitorInfo(monitor, ref info) && info.Device == device) { logical = monitor; matches++; }
            return true;
        };
        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (matches != 1) throw new InvalidOperationException("Expected exactly one matching logical display; no power command sent.");
        uint count;
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(logical, out count)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (count != 1) throw new InvalidOperationException("Expected exactly one physical monitor; no power command sent.");
        PhysicalMonitor[] monitors = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(logical, count, monitors)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            if (!SetVCPFeature(monitors[0].Handle, 0xD6, value)) throw new Win32Exception(Marshal.GetLastWin32Error());
        } finally { DestroyPhysicalMonitors(count, monitors); }
    }

    public static string InspectPower(string device) {
        IntPtr logical = IntPtr.Zero; int matches=0;
        MonitorCallback callback=delegate(IntPtr monitor,IntPtr dc,IntPtr rect,IntPtr data){
            MonitorInfo info=new MonitorInfo(); info.Size=Marshal.SizeOf(typeof(MonitorInfo));
            if(GetMonitorInfo(monitor,ref info)&&info.Device==device){logical=monitor;matches++;}return true;
        };
        if(!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,callback,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());
        if(matches!=1)throw new InvalidOperationException("Expected one logical display.");
        uint count;
        if(!GetNumberOfPhysicalMonitorsFromHMONITOR(logical,out count))throw new Win32Exception(Marshal.GetLastWin32Error());
        if(count!=1)throw new InvalidOperationException("Expected one physical monitor.");
        PhysicalMonitor[] monitors=new PhysicalMonitor[count];
        if(!GetPhysicalMonitorsFromHMONITOR(logical,count,monitors))throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            uint type,current,maximum;
            if(!GetVCPFeatureAndVCPFeatureReply(monitors[0].Handle,0xD6,out type,out current,out maximum)){
                int error=Marshal.GetLastWin32Error();return "D6 read failed: 0x"+unchecked((uint)error).ToString("X8")+" — "+new Win32Exception(error).Message;
            }
            return "D6 power control responded. Current="+current+", maximum="+maximum+". This does not prove standby/wake will work.";
        }finally{DestroyPhysicalMonitors(count,monitors);}
    }
}
