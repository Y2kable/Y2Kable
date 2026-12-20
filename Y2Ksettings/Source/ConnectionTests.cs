using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

internal static class ConnectionTests
{
    static readonly DisplayIdentity identity=new DisplayIdentity("fixture|port","edid");
    static readonly MonitorTarget target=new MonitorTarget(identity,"secondary","Fixture",new Rectangle(1920,0,960,720));
    internal sealed class Driver : IConnectionDriver {
        internal ConnectionAdapter[] Adapters={new ConnectionAdapter("main","key-a",5,new[]{"monitor-a"}),new ConnectionAdapter("secondary","key-b",1,new[]{"monitor-b"})};
        internal Dictionary<string,byte[]> Current=new Dictionary<string,byte[]>{{"main",Mode(0,1920,1080,60)},{"secondary",Mode(1920,960,720,120)}};
        internal Dictionary<string,byte[]> Registry=new Dictionary<string,byte[]>{{"main",Mode(0,1920,1080,60)},{"secondary",Mode(1920,960,720,120)}};
        internal List<(string Device,bool Wake,bool Test)> Calls=new();
        internal int Result;internal bool Ignore,ChangeOther,WrongMode;
        public ConnectionAdapter[] All()=>Adapters;
        public byte[] ReadMode(string device,int index)=>(byte[])(index==-2?Registry[device]:Current[device]).Clone();
        public int Change(string device,byte[]? mode,bool test=false) {
            Calls.Add((device,mode==null,test));if(test)return 0;if(Result!=0)return Result;if(Ignore)return 0;
            bool wake=mode==null;
            if(!wake&&(BitConverter.ToUInt32(mode!,172)!=0||BitConverter.ToUInt32(mode!,176)!=0||BitConverter.ToUInt32(mode!,72)!=0x180020))throw new Exception("Wrong detach request");
            Adapters=Adapters.Select(a=>a.Device==device?a with {Flags=wake?a.Flags|1:a.Flags&~1u}:a).ToArray();
            if(ChangeOther)Current["main"]=Mode(0,800,600,60);
            if(WrongMode&&wake)Current[device]=Mode(1920,640,480,60);
            return 0;
        }
        public void ApplyLayout(ConnectionLayout[] layout) {
            if(Result!=0)throw new IOException("Fixture layout rejected");
            foreach(var item in layout){Current[item.Device]=(byte[])item.Mode.Clone();Registry[item.Device]=(byte[])item.Mode.Clone();Adapters=Adapters.Select(a=>a.Device==item.Device?a with{Flags=(uint)((BitConverter.ToInt32(item.Mode,172)>0?1:0)|(item.Primary?4:0))}:a).ToArray();}
        }
        public void Settle(){}
    }
    internal static byte[] Mode(int x,int width,int height,int hz) {
        var mode=new byte[220];BitConverter.GetBytes((ushort)220).CopyTo(mode,68);
        foreach(var item in new[]{(76,x),(168,32),(172,width),(176,height),(184,hz)})BitConverter.GetBytes(item.Item2).CopyTo(mode,item.Item1);
        return mode;
    }
    static ConnectionJob Prepare(Driver d)=>ConnectionEngine.Prepare(d,target,0,0);
    static bool Fails(Action action){try{action();return false;}catch(InvalidOperationException){return true;}catch(IOException){return true;}}
    internal static void Run(Action<string,bool> check) {
        var d=new Driver();var j=Prepare(d);var before=ConnectionEngine.Snapshot(d);
        ConnectionEngine.Disconnect(d,j);check("Selected display detached; other modes untouched",d.Adapters[1].Flags==0&&ConnectionEngine.Snapshot(d).SequenceEqual(before.Take(1)));
        var result=ConnectionEngine.Restore(d,j);
        check("Wake uses only selected device and NULL saved-Windows mode",d.Calls.Last()==("secondary",true,false)&&d.Calls.All(c=>c.Device=="secondary"));
        check("Full configuration preserved after reconnect",ConnectionEngine.Snapshot(d).SequenceEqual(before)&&result.StartsWith("Reconnected"));
        d.Calls.Clear();ConnectionEngine.Restore(d,j);check("Repeated wake does not write to active display",d.Calls.Count==0);
        d=new Driver();d.Registry["secondary"][88]=2;check("Driver DEFAULT vs STRETCH accepted at preflight",Prepare(d).Device=="secondary");
        d=new Driver();d.Registry["secondary"]=Mode(1920,800,600,60);
        check("Unsaved resolution prevents disconnect before any write",Fails(()=>Prepare(d))&&d.Calls.Count==0);
        d=new Driver();d.Adapters[1]=d.Adapters[1] with{Flags=5};check("Ambiguous main-display flags are refused",Fails(()=>Prepare(d))&&d.Calls.Count==0);
        d=new Driver();var mainTarget=new MonitorTarget(identity,"main","Main fixture",new Rectangle(0,0,1920,1080));
        var mainJob=ConnectionEngine.Prepare(d,mainTarget,0,0);var original=ConnectionEngine.Snapshot(d);
        ConnectionEngine.Disconnect(d,mainJob);
        check("Primary standby keeps the other screen active and primary",d.Adapters[0].Flags==0&&d.Adapters[1].Flags==5&&BitConverter.ToInt32(d.Current["secondary"],76)==0);
        ConnectionEngine.Restore(d,mainJob);
        check("Primary wake restores original primary, positions and modes",ConnectionEngine.Snapshot(d).SequenceEqual(original));
        d=new Driver();d.Adapters=d.Adapters.Append(new ConnectionAdapter("tv","key-c",1,new[]{"monitor-c"})).ToArray();d.Current["tv"]=Mode(2880,640,480,60);d.Registry["tv"]=Mode(2880,640,480,60);
        original=ConnectionEngine.Snapshot(d);mainJob=ConnectionEngine.Prepare(d,mainTarget,0,0);ConnectionEngine.Disconnect(d,mainJob);
        var secondJob=Prepare(d);ConnectionEngine.Disconnect(d,secondJob);
        check("Two CRTs can disconnect while the television stays active",d.Adapters.Count(x=>(x.Flags&1)!=0)==1&&d.Adapters.Single(x=>x.Device=="tv").Flags==5);
        ConnectionEngine.Restore(d,secondJob);ConnectionEngine.Restore(d,mainJob);
        check("Reverse recovery restores the original three-display layout",ConnectionEngine.Snapshot(d).SequenceEqual(original));
        ConnectionEngine.Disconnect(d,mainJob);ConnectionEngine.Disconnect(d,secondJob);
        var chainFolder=Path.Combine(AppPaths.Root,"DisplayConnections");Directory.CreateDirectory(chainFolder);
        var firstFile=Path.Combine(chainFolder,"primary-first.json");var secondFile=Path.Combine(chainFolder,"primary-second.json");
        File.WriteAllText(firstFile,JsonSerializer.Serialize(mainJob));File.SetCreationTimeUtc(firstFile,DateTime.UtcNow.AddSeconds(-10));
        File.WriteAllText(secondFile,JsonSerializer.Serialize(secondJob));
        DisplayConnection.RestoreAll(d);
        check("Wake all unwinds saved standby jobs newest first",ConnectionEngine.Snapshot(d).SequenceEqual(original)&&!File.Exists(firstFile)&&!File.Exists(secondFile));
        d=new Driver();mainJob=ConnectionEngine.Prepare(d,mainTarget,0,0);ConnectionEngine.Disconnect(d,mainJob);d.Adapters[1]=d.Adapters[1] with{Monitors=new[]{"replacement"}};
        check("Primary layout restore rejects a replaced display",Fails(()=>ConnectionEngine.Restore(d,mainJob)));
        d=new Driver();d.Adapters=new[]{d.Adapters[1]};check("Last active display stays connected",Fails(()=>Prepare(d))&&d.Calls.Count==0);
        d=new Driver();d.Adapters[1]=d.Adapters[1] with{Monitors=new[]{"one","two"}};check("Mirrored or ambiguous monitor outputs refused",Fails(()=>Prepare(d))&&d.Calls.Count==0);
        d=new Driver();d.Current["secondary"]=Mode(0,1920,1080,60);check("Cloned desktop positions cannot be detached separately",Fails(()=>Prepare(d))&&d.Calls.Count==0);
        d=new Driver();j=Prepare(d);d.Current["main"]=Mode(0,800,600,60);
        check("Concurrent layout change blocks stale disconnect",Fails(()=>ConnectionEngine.Disconnect(d,j))&&d.Calls.All(c=>c.Test));
        d=new Driver();j=Prepare(d);d.Result=-1;check("Driver rejection is not treated as success",Fails(()=>ConnectionEngine.Disconnect(d,j))&&d.Adapters[1].Flags==1);
        d=new Driver();j=Prepare(d);d.Ignore=true;check("Accepted but ineffective detach detected",Fails(()=>ConnectionEngine.Disconnect(d,j)));
        d=new Driver();j=Prepare(d);d.ChangeOther=true;check("Collateral configuration change detected",Fails(()=>ConnectionEngine.Disconnect(d,j)));
        d=new Driver();j=Prepare(d);ConnectionEngine.Disconnect(d,j);d.Calls.Clear();d.Adapters[1]=d.Adapters[1] with{Key="replacement"};
        check("Reused display number cannot redirect wake",Fails(()=>ConnectionEngine.Restore(d,j))&&d.Calls.Count==0);
        d=new Driver();j=Prepare(d);ConnectionEngine.Disconnect(d,j);d.Calls.Clear();d.Adapters[1]=d.Adapters[1] with{Monitors=new[]{"replacement"}};
        check("Replaced monitor cannot receive saved wake",Fails(()=>ConnectionEngine.Restore(d,j))&&d.Calls.Count==0);
        d=new Driver();j=Prepare(d);ConnectionEngine.Disconnect(d,j);d.Calls.Clear();d.Registry["secondary"]=Mode(1920,800,600,60);
        check("Changed registry configuration refused at wake",Fails(()=>ConnectionEngine.Restore(d,j))&&d.Calls.Count==0);
        d=new Driver();j=Prepare(d);ConnectionEngine.Disconnect(d,j);d.Ignore=true;
        check("Accepted but ineffective reconnect detected",Fails(()=>ConnectionEngine.Restore(d,j)));
        d=new Driver();j=Prepare(d);ConnectionEngine.Disconnect(d,j);d.WrongMode=true;
        check("Incorrect wake resolution reported",Fails(()=>ConnectionEngine.Restore(d,j)));
        d=new Driver();j=Prepare(d);ConnectionEngine.Disconnect(d,j);d.ChangeOther=true;
        check("Wake checks that other displays stayed unchanged",Fails(()=>ConnectionEngine.Restore(d,j)));
        d=new Driver();j=Prepare(d);ConnectionEngine.Disconnect(d,j);
        string folder=Path.Combine(AppPaths.Root,"DisplayConnections");Directory.CreateDirectory(folder);string file=Path.Combine(folder,"fixture.json");
        File.WriteAllText(file,JsonSerializer.Serialize(j));
        check("Disconnected display remains selectable after saved-state reload",DisplayConnection.Available().Any(t=>t.Identity==identity)&&DisplayConnection.Pending(identity));
        d.Result=-1;check("Failed wake retains recovery file",Fails(()=>DisplayConnection.RestoreFile(file,d))&&File.Exists(file)&&File.Exists(file+".error"));
        d.Result=0;DisplayConnection.RestoreFile(file,d);check("Successful wake removes pending recovery and old error",!File.Exists(file)&&!File.Exists(file+".error"));
        d=new Driver();j=Prepare(d);d.Current["secondary"]=Mode(1920,1024,768,75);d.Calls.Clear();
        ConnectionEngine.Restore(d,j);check("External reconnection and mode changes are respected",d.Calls.Count==0&&BitConverter.ToInt32(d.Current["secondary"],172)==1024);
        check("Real connection writes blocked by test mode",Fails(()=>new WindowsConnectionDriver().Change("fixture",null)));
        GuardFixture(check,false);GuardFixture(check,true);
    }
    static void GuardFixture(Action<string,bool> check,bool cancel) {
        string root=AppPaths.Root;
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};start.ArgumentList.Add("--connection-test-owner");
        using var parent=Process.Start(start)!;
        var job=Prepare(new Driver()) with{Owner=parent.Id,OwnerStart=parent.StartTime.ToUniversalTime().Ticks};
        string file=Path.Combine(root,"DisplayConnections","guard-"+Guid.NewGuid().ToString("N")+".json");File.WriteAllText(file,JsonSerializer.Serialize(job));
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,job.Token+".Ready");
        var launch=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};launch.ArgumentList.Add("--connection-test-watchdog");launch.ArgumentList.Add(file);
        using var child=Process.Start(launch)!;
        bool initialized=ready.WaitOne(5000),waited=!child.WaitForExit(100);
        if(cancel)File.Delete(file);
        bool finished=child.WaitForExit(6000);parent.WaitForExit(6000);
        check(cancel?"Independent guard skips an already restored job":"Independent guard waits for parent exit then reaches recovery",initialized&&waited&&finished&&child.ExitCode==0&&File.ReadAllText(file+".fixture")== (cancel?"already restored; no action":"recovery reached without display writes"));
        File.Delete(file);File.Delete(file+".fixture");
    }
}
