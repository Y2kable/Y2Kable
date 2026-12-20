using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

internal sealed record PowerOutcome(string Route,int Attempt,string Message);
internal static class MonitorPower
{
    static readonly SemaphoreSlim gate=new SemaphoreSlim(1,1);
    internal static bool CommunicationFailure(Exception ex)=>ex is Win32Exception w && new[]{0xC0262581u,0xC0262582u,0xC0262583u,0xC0262584u,0xC0262585u,0xC0262586u,0xC0262587u,0xC0262588u,0xC0262589u}.Contains(unchecked((uint)w.NativeErrorCode));
    internal static async Task<PowerOutcome> Request(DisplayIdentity identity,uint value) {
        if(AppPaths.Testing)throw new InvalidOperationException("Hardware writes are disabled in tests.");
        if(value!=1&&value!=4)throw new ArgumentOutOfRangeException(nameof(value));
        await gate.WaitAsync();
        try {
            var result=await Task.Run(()=>Execute(identity,value,id=>Displays.Resolve(id),Win32MonitorPower.SetPower,(device,v)=>NvidiaMonitorPower.SetPower(device,v),Thread.Sleep));
            Journal(identity,value,result,null);return result;
        }catch(Exception ex){Journal(identity,value,null,ex.Message);throw;}
        finally{gate.Release();}
    }
    // Injected transports let tests exercise failures and monitor re-enumeration
    // without touching a monitor. Never make read-back a prerequisite for writing.
    internal static PowerOutcome Execute(DisplayIdentity identity,uint value,Func<DisplayIdentity,MonitorTarget> resolve,Action<string,uint> windows,Func<string,uint,string> nvidia,Action<int> delay) {
        if(value!=1&&value!=4)throw new ArgumentOutOfRangeException(nameof(value));
        var errors=new List<string>();
        for(int attempt=1;attempt<=3;attempt++) {
            var target=resolve(identity); // Never retain DISPLAYn between attempts.
            try {windows(target.Device,value);return new PowerOutcome("Windows",attempt,"Command sent through Windows.");}
            catch(Exception ex) when(CommunicationFailure(ex)) {
                errors.Add("Windows attempt "+attempt+": 0x"+unchecked((uint)((Win32Exception)ex).NativeErrorCode).ToString("X8")+" "+ex.Message);
            }
            // A graphics-driver route is attempted only after a genuine control
            // communication failure, not an identity/physical-monitor ambiguity.
            delay(100);
            target=resolve(identity);
            try {nvidia(target.Device,value);return new PowerOutcome("NVIDIA",attempt,"Command sent through the graphics driver after Windows reported a control error.");}
            catch(Exception ex) when(ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is NotSupportedException || ex is InvalidOperationException || ex is BadImageFormatException) {errors.Add("Graphics driver attempt "+attempt+": "+ex.Message);}
            if(attempt<3)delay(1000);
        }
        throw new IOException("The selected display did not accept the power request through the available control paths. "+string.Join(" | ",errors));
    }
    internal static async Task<string> Inspect(DisplayIdentity identity) {
        await gate.WaitAsync();
        try {
            return await Task.Run(()=>{
                string windows=Win32MonitorPower.InspectPower(Displays.Resolve(identity).Device);
                if(!windows.StartsWith("D6 read failed:"))return windows;
                try {return NvidiaMonitorPower.Inspect(Displays.Resolve(identity).Device);}
                catch(Exception ex) when(ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is NotSupportedException || ex is InvalidOperationException || ex is BadImageFormatException) {
                    return "Power-status reading is unavailable. This does not establish whether sleep and wake work. Use Standby and Wake for a physical check.";
                }
            });
        }finally{gate.Release();}
    }
    static void Journal(DisplayIdentity identity,uint value,PowerOutcome? result,string? error) {
        try {
            string folder=Path.Combine(AppPaths.Root,"Diagnostics");Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"monitor-power.jsonl");
            if(File.Exists(path)&&new FileInfo(path).Length>1024*1024)File.Move(path,path+".previous",true);
            File.AppendAllText(path,JsonSerializer.Serialize(new {Time=DateTimeOffset.Now,Display=identity,Action=value==4?"Sleep":"Wake",Result=result,Error=error})+Environment.NewLine);
        }catch{}
    }
}
