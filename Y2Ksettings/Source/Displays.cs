using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed record DisplayIdentity(string Connection, string Edid);
internal sealed record MonitorTarget(DisplayIdentity Identity, string Device, string Name, Rectangle Bounds)
{
    public override string ToString()=> $"{Name} — {Bounds.Width} × {Bounds.Height} ({Bounds.X}, {Bounds.Y})";
}
internal static class Displays
{
    internal static List<MonitorTarget> All() => SenSui.Native.Targets().Where(t=>t.Key.Contains('|')).Select(t=>new MonitorTarget(new DisplayIdentity(t.Key,Edid(t.Key)),t.DeviceName,t.Name,t.Bounds)).ToList();
    private static string Edid(string key) {
        try {using var k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\"+key.Replace('|','\\')+@"\Device Parameters");return k?.GetValue("EDID") is byte[] bytes?Convert.ToHexString(SHA256.HashData(bytes)):"";}catch{return "";}
    }
    internal static MonitorTarget Resolve(DisplayIdentity identity,IEnumerable<MonitorTarget>? available=null) {
        var list=(available??All()).ToList();
        var exact=list.Where(t=>t.Identity.Connection==identity.Connection && t.Identity.Edid==identity.Edid).ToList();
        if(exact.Count==1)return exact[0];
        var fingerprint=list.Where(t=>identity.Edid.Length>0 && t.Identity.Edid==identity.Edid).ToList();
        if(fingerprint.Count==1)return fingerprint[0];
        throw new InvalidOperationException("That display is disconnected or its identity is ambiguous. Refresh and select the physical display again. No command was sent.");
    }
    internal static async Task Power(DisplayIdentity id,uint value) {
        if(value!=1&&value!=4)throw new ArgumentOutOfRangeException(nameof(value));
        await DisplayConnection.Request(id,value==4);
    }
}
internal sealed record Mode(int Width,int Height,int Hertz,int Bits,int Flags,int Orientation,int FixedOutput)
{
    public override string ToString()=> $"{Width} × {Height} · {Hertz} Hz" + ((Flags&2)!=0?" · interlaced":"");
}
internal sealed record DisplayPreset(string Name,DisplayIdentity Display,Mode Mode);
internal sealed record RestoreJob(DisplayIdentity Display,Mode Original,string Token);
internal static class DisplayModes
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] internal struct DevMode {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device;
        public ushort Spec,Driver,Size,Extra;public uint Fields;
        public int X,Y; public uint Orientation,Fixed;
        public short Color,Duplex,YResolution,TT,Collate;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Form;
        public ushort LogPixels;public uint Bits,Width,Height,Flags,Hertz,ICMMethod,ICMIntent,Media,Dither,Reserved1,Reserved2,PanningWidth,PanningHeight;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool EnumDisplaySettings(string name,int index,ref DevMode mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string device,ref DevMode mode,IntPtr hwnd,uint flags,IntPtr param);
    static DevMode Blank()=>new DevMode{Device="",Form="",Size=(ushort)Marshal.SizeOf<DevMode>()};
    static Mode From(DevMode d)=>new Mode((int)d.Width,(int)d.Height,(int)d.Hertz,(int)d.Bits,(int)d.Flags,(int)d.Orientation,(int)d.Fixed);
    internal static bool SameTiming(Mode a,Mode b)=>a.Width==b.Width&&a.Height==b.Height&&a.Hertz==b.Hertz&&a.Bits==b.Bits&&a.Flags==b.Flags&&a.Orientation==b.Orientation;
    internal static void RequireRestorable(Mode original,IEnumerable<Mode> advertised) {
        if(!advertised.Any(m=>SameTiming(m,original)))throw new InvalidOperationException("The current mode uses a custom timing that Windows does not list. This app cannot promise to restore it, so no change was made. Use your existing custom-resolution tool for this display.");
    }
    internal static Mode Current(string device) {var d=Blank();if(!EnumDisplaySettings(device,-1,ref d))throw new IOException("Cannot read the current display mode.");return From(d);}
    internal static List<Mode> List(string device) {var result=new List<Mode>();for(int i=0;i<10000;i++){var d=Blank();if(!EnumDisplaySettings(device,i,ref d))break;result.Add(From(d));}return result.Distinct().OrderBy(m=>m.Width).ThenBy(m=>m.Height).ThenBy(m=>m.Hertz).ToList();}
    static DevMode To(Mode m)=>new DevMode{Device="",Form="",Size=(ushort)Marshal.SizeOf<DevMode>(),Fields=0x40000|0x80000|0x100000|0x200000|0x400000|0x80|0x20000000,Width=(uint)m.Width,Height=(uint)m.Height,Hertz=(uint)m.Hertz,Bits=(uint)m.Bits,Flags=(uint)m.Flags,Orientation=(uint)m.Orientation,Fixed=(uint)m.FixedOutput};
    internal static void Set(DisplayIdentity identity,Mode mode,bool test=false) {
        if(AppPaths.Testing)throw new InvalidOperationException("Hardware writes are disabled in tests.");
        string device=Displays.Resolve(identity).Device;
        if(!List(device).Any(m=>SameTiming(m,mode)))throw new InvalidOperationException("This mode is no longer advertised by the display driver.");
        var d=To(mode);int result=ChangeDisplaySettingsEx(device,ref d,IntPtr.Zero,test?2u:0u,IntPtr.Zero);
        if(result!=0)throw new InvalidOperationException("Windows rejected this display mode ("+result+").");
    }
    internal static void Watchdog(string file,bool fixture=false) {
        // Separate process restores even if the settings UI stops responding or crashes.
        try {
            var job=JsonSerializer.Deserialize<RestoreJob>(File.ReadAllText(file))!;
            using var ready=EventWaitHandle.OpenExisting(job.Token+".Ready");
            using var keep=EventWaitHandle.OpenExisting(job.Token+".Keep");
            using var revert=EventWaitHandle.OpenExisting(job.Token+".Revert");
            using var done=EventWaitHandle.OpenExisting(job.Token+".Done");
            ready.Set();
            int result=WaitHandle.WaitAny(new WaitHandle[]{keep,revert},fixture?750:20000);
            if(result!=0) {if(!fixture)Set(job.Display,job.Original);File.WriteAllText(file+".result",fixture?"Fixture revert requested.":"Restored previous mode.");}
            else File.WriteAllText(file+".result","Kept new mode.");
            done.Set();
        } catch(Exception ex) {try{File.WriteAllText(file+".result","Revert failed: "+ex.Message);}catch{} }
    }
    internal static async Task<string> ApplyConfirmed(IWin32Window owner,DisplayIdentity id,Mode chosen) {
        if(DisplayConnection.Jobs().Any())throw new InvalidOperationException("Wake displays disconnected by Y2Ksettings before changing display modes.");
        using var oneChange=new Mutex(true,"Local\\Y2Ksettings.DisplayChange",out bool first);
        if(!first)throw new InvalidOperationException("Another display change is already awaiting confirmation.");
        var target=Displays.Resolve(id);var original=Current(target.Device);if(original==chosen)return "Already using this mode.";
        RequireRestorable(original,List(target.Device));
        Set(id,chosen,true);
        string token="Local\\Y2Ksettings.Mode."+Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(AppPaths.Root,"Revert"));
        string jobFile=Path.Combine(AppPaths.Root,"Revert",Guid.NewGuid()+".json");
        File.WriteAllText(jobFile,JsonSerializer.Serialize(new RestoreJob(id,original,token)));
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Ready");
        using var keep=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Keep");
        using var revert=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Revert");
        using var done=new EventWaitHandle(false,EventResetMode.ManualReset,token+".Done");
        var launch=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};launch.ArgumentList.Add("--revert-watchdog");launch.ArgumentList.Add(jobFile);
        using var watchdog=Process.Start(launch) ?? throw new IOException("Could not start the automatic revert helper.");
        if(!await Task.Run(()=>ready.WaitOne(5000))) {keep.Set();throw new IOException("Automatic revert was not ready. Display mode was not changed.");}
        try {
            Set(id,chosen);
            using var confirm=new Form{Text="Keep this display mode?",Size=new Size(440,220),StartPosition=FormStartPosition.CenterScreen,TopMost=true,MinimizeBox=false,MaximizeBox=false};
            var p=MapperForm.Column(confirm);int seconds=15;
            var countdown=MapperForm.Note(p,"Reverting in 15 seconds.");
            MapperForm.ActionButton(p,"Keep this mode",()=>{confirm.DialogResult=DialogResult.OK;confirm.Close();});
            MapperForm.ActionButton(p,"Revert now",()=>confirm.Close());
            using var timer=new System.Windows.Forms.Timer{Interval=1000};timer.Tick+=(_,__)=>{countdown.Text=$"Reverting in {--seconds} seconds.";if(seconds<=0)confirm.Close();};timer.Start();
            if(confirm.ShowDialog(owner)==DialogResult.OK)keep.Set();else revert.Set();
            await Task.Run(()=>done.WaitOne(8000));
            return File.Exists(jobFile+".result")?File.ReadAllText(jobFile+".result"):"Revert helper has not reported completion. Check the display before continuing.";
        } catch {revert.Set();await Task.Run(()=>done.WaitOne(8000));throw;}
    }
}

internal sealed class DisplayPanel : UserControl
{
    readonly ComboBox displays=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=760};
    readonly ComboBox modes=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=440};
    readonly ComboBox presets=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=440,DisplayMember="Name"};
    readonly TextBox presetName=new TextBox{Width=440,PlaceholderText="Preset name"};
    readonly Label status;readonly Label currentMode;bool busy;DisplayIdentity? last;
    List<DisplayPreset> saved=new List<DisplayPreset>();
    internal DisplayPanel() {
        var p=MapperForm.Column(this);MapperForm.Note(p,"Displays",20);p.Controls.Add(displays);
        MapperForm.ActionButton(p,"Refresh displays",RefreshDisplays);
        MapperForm.Note(p,"Standby disconnects the selected display from Windows. Wake reconnects it with its saved resolution and position. The monitor controls its own sleep response when the signal stops. Open windows may move to another screen.");
        MapperForm.Note(p,"Ctrl + Alt + W wakes all displays put in standby here. Keep at least one screen active. Main-display standby temporarily moves the main display to a remaining screen.");
        status=MapperForm.Note(p,"Choose a display. Nothing changes until you press a power or Apply button.");
        MapperForm.ActionButton(p,"Standby selected display",()=>Power(4));MapperForm.ActionButton(p,"Wake selected display",()=>Power(1));
        MapperForm.ActionButton(p,"Wake all displays",async()=>{try{status.Text=await DisplayConnection.WakeAll();RefreshDisplays();}catch(Exception ex){status.Text=ex.Message;}});
        Action<string> wakeStatus=message=>{if(!IsDisposed){status.Text=message;RefreshDisplays();}};DisplayWakeHotkey.Status+=wakeStatus;Disposed+=(_,_)=>DisplayWakeHotkey.Status-=wakeStatus;
        MapperForm.ActionButton(p,"Check connection",()=>{if(busy)return;try{status.Text=DisplayConnection.Status(Selected().Identity);}catch(Exception ex){status.Text=ex.Message;}});
        MapperForm.Note(p,"Resolution and refresh rate",15);currentMode=MapperForm.Note(p,"Select a display to see its current mode.");p.Controls.Add(modes);
        MapperForm.ActionButton(p,"Apply selected mode…",ApplyMode);
        MapperForm.Note(p,"Only driver-advertised modes are offered. You have 15 seconds to confirm; a separate helper reverts after 20 seconds even if this window crashes. Changes are not written as Windows startup defaults.");
        p.Controls.Add(presetName);MapperForm.ActionButton(p,"Save preset",()=>{var t=Selected();if(modes.SelectedItem is not Mode m)throw new Exception("Choose a mode.");string name=presetName.Text.Trim();if(name.Length==0)throw new Exception("Name the preset first.");saved.RemoveAll(s=>s.Name==name);saved.Add(new DisplayPreset(name,t.Identity,m));AppPaths.Save("display-presets.json",saved);ReloadPresets();});
        p.Controls.Add(presets);MapperForm.ActionButton(p,"Load preset",()=>{if(presets.SelectedItem is not DisplayPreset s)return;var resolved=Displays.Resolve(s.Display);RefreshDisplays();displays.SelectedItem=displays.Items.Cast<MonitorTarget>().FirstOrDefault(t=>t.Identity==resolved.Identity);modes.SelectedItem=s.Mode;status.Text="Preset loaded. Press Apply selected mode to use it.";});
        MapperForm.ActionButton(p,"Delete selected preset",()=>{if(presets.SelectedItem is DisplayPreset s){saved.Remove(s);AppPaths.Save("display-presets.json",saved);ReloadPresets();}});
        displays.SelectedIndexChanged+=(_,__)=>{if(displays.SelectedItem is MonitorTarget t){last=t.Identity;ReloadModes(t);AppPaths.Save("selected-display.json",last);}};
        try{string f=Path.Combine(AppPaths.Root,"display-presets.json");if(File.Exists(f))saved=JsonSerializer.Deserialize<List<DisplayPreset>>(File.ReadAllText(f))!;f=Path.Combine(AppPaths.Root,"selected-display.json");if(File.Exists(f))last=JsonSerializer.Deserialize<DisplayIdentity>(File.ReadAllText(f));}catch(Exception ex){status.Text="Could not load saved display settings: "+ex.Message;}
        ReloadPresets();RefreshDisplays();
    }
    MonitorTarget Selected()=>displays.SelectedItem as MonitorTarget??throw new InvalidOperationException("Choose the display first.");
    void RefreshDisplays(){if(busy)return;var id=last;displays.Items.Clear();try{displays.Items.AddRange(DisplayConnection.Available().Cast<object>().ToArray());if(id!=null){var match=Displays.Resolve(id,displays.Items.Cast<MonitorTarget>());displays.SelectedItem=match;}}catch(Exception ex){status.Text=ex.Message;}if(displays.SelectedIndex<0){modes.Items.Clear();currentMode.Text="Choose a display.";}}
    void ReloadModes(MonitorTarget t){modes.Items.Clear();try{if(DisplayConnection.Pending(t.Identity)){currentMode.Text="Saved reconnect configuration retained. Press Wake before changing modes.";return;}var current=DisplayModes.Current(t.Device);var available=DisplayModes.List(t.Device);modes.Items.AddRange(available.Cast<object>().ToArray());modes.SelectedItem=available.FirstOrDefault(m=>DisplayModes.SameTiming(m,current));currentMode.Text="Current: "+current+(modes.SelectedItem==null?"\nCustom timing — use your existing resolution tool. Mode changes here are blocked because this mode cannot be safely restored.":"");}catch(Exception ex){status.Text=ex.Message;}}
    void ReloadPresets(){presets.Items.Clear();presets.Items.AddRange(saved.Cast<object>().ToArray());}
    async void Power(uint value){if(busy)return;try{var t=Selected();busy=true;displays.Enabled=false;status.Text=value==4?"Disconnecting selected display…":"Reconnecting selected display…";status.Text=await DisplayConnection.Request(t.Identity,value==4);}catch(Exception ex){status.Text=ex.Message;}finally{busy=false;displays.Enabled=true;RefreshDisplays();}}
    async void ApplyMode(){if(busy)return;try{var t=Selected();if(modes.SelectedItem is not Mode m)throw new Exception("Choose a mode.");busy=true;status.Text=await DisplayModes.ApplyConfirmed(this,t.Identity,m);}catch(Exception ex){status.Text=ex.Message;}finally{busy=false;RefreshDisplays();}}
}
