using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// NVAPI public I2C ABI, from NVIDIA's MIT-licensed SDK. No mode-setting calls.
public static class NvidiaMonitorPower
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvapi64.dll", EntryPoint="nvapi_QueryInterface", CallingConvention=CallingConvention.Cdecl)] static extern IntPtr Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitializeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet=CharSet.Ansi)] delegate int DisplayFn([MarshalAs(UnmanagedType.LPStr)]string name,out IntPtr display);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GpusFn(IntPtr display,[Out]IntPtr[] gpus,out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OutputFn(IntPtr display,out uint mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int I2cFn(IntPtr gpu,ref I2cInfo info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)] delegate int ErrorFn(int status,StringBuilder description);
    [StructLayout(LayoutKind.Sequential)] struct I2cInfo {
        public uint Version,DisplayMask;public byte IsDdc,Address;
        public IntPtr Register;public uint RegisterSize;public IntPtr Data;
        public uint DataSize,Speed;public int SpeedKhz;public byte Port;public uint PortIsSet;
    }
    static T Fn<T>(uint id) where T:class {
        var p=Query(id);if(p==IntPtr.Zero)throw new NotSupportedException("NVIDIA driver does not expose this monitor-control interface.");
        return (T)(object)Marshal.GetDelegateForFunctionPointer(p,typeof(T));
    }
    static void Check(int code,string operation) {
        if(code==0)return;
        var message=new StringBuilder(64);try{Fn<ErrorFn>(0x6C2D048C)(code,message);}catch{}
        throw new InvalidOperationException(operation+" failed (NVAPI "+code+"): "+message);
    }
    static void Target(string device,out IntPtr gpu,out uint mask) {
        Check(Fn<InitializeFn>(0x0150E828)(),"Initialize NVIDIA monitor control");
        IntPtr display;Check(Fn<DisplayFn>(0x35C29134)(device,out display),"Resolve selected display");
        var gpus=new IntPtr[64];uint count;Check(Fn<GpusFn>(0x34EF9506)(display,gpus,out count),"Resolve selected GPU");
        if(count!=1)throw new InvalidOperationException("Expected exactly one GPU for the selected display.");
        Check(Fn<OutputFn>(0xD995937E)(display,out mask),"Resolve selected output");
        if(mask==0||(mask&(mask-1))!=0)throw new InvalidOperationException("Selected output is ambiguous.");
        gpu=gpus[0];
    }
    static byte[] Packet(byte[] body) {
        var packet=new byte[body.Length+1];Array.Copy(body,packet,body.Length);byte checksum=0x6E;
        foreach(byte b in body)checksum^=b;packet[packet.Length-1]=checksum;return packet;
    }
    internal static byte[] PowerPacket(uint value) {
        if(value!=1&&value!=4)throw new ArgumentOutOfRangeException("value");
        return Packet(new byte[]{0x51,0x84,0x03,0xD6,0,(byte)value});
    }
    static void Transfer(IntPtr gpu,uint mask,byte[] data,bool read) {
        IntPtr memory=Marshal.AllocHGlobal(data.Length);
        try {
            Marshal.Copy(data,0,memory,data.Length);
            var info=new I2cInfo{Version=(uint)Marshal.SizeOf(typeof(I2cInfo))|(3u<<16),DisplayMask=mask,IsDdc=1,Address=(byte)(read?0x6F:0x6E),Data=memory,DataSize=(uint)data.Length,Speed=0xFFFF,SpeedKhz=0};
            Check(Fn<I2cFn>(read?0x2FDE12C5u:0xE812EB07u)(gpu,ref info),read?"Read monitor reply":"Send monitor command");
            if(read)Marshal.Copy(memory,data,0,data.Length);
        }finally{Marshal.FreeHGlobal(memory);}
    }
    public static string Inspect(string device) {
        IntPtr gpu;uint mask;Target(device,out gpu,out mask);
        Transfer(gpu,mask,Packet(new byte[]{0x51,0x82,0x01,0xD6}),false);
        Thread.Sleep(100);var reply=new byte[11];Transfer(gpu,mask,reply,true);
        return DescribeReply(reply);
    }
    internal static string DescribeReply(byte[] reply) {
        byte checksum=0x50;foreach(byte b in reply)checksum^=b;
        if(reply.Length!=11||reply[0]!=0x6E||reply[1]!=0x88||reply[2]!=2||reply[4]!=0xD6||checksum!=0)
            return "No valid power-status reply. This does not establish whether sleep and wake work. Use Standby and Wake to check the actual display.";
        if(reply[3]==1)return "This display does not provide power-status readings. It can still accept sleep and wake commands. Use Standby and Wake to verify.";
        if(reply[3]!=0)return "The display returned an unknown power-status response. Sleep and wake have not been ruled out.";
        uint current=((uint)reply[8]<<8)|reply[9];
        return "Power-status reading: "+(current==1?"on":current==2?"standby":current==3?"suspended":current==4||current==5?"off":"value "+current)+". Verify the physical display when testing.";
    }
    public static string SetPower(string device,uint value) {
        if(value!=1&&value!=4)throw new ArgumentOutOfRangeException("value");
        IntPtr gpu;uint mask;Target(device,out gpu,out mask);
        Transfer(gpu,mask,PowerPacket(value),false);
        return "NVIDIA D6="+value+" accepted for "+device+" output 0x"+mask.ToString("X");
    }
}
