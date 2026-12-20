using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
internal sealed class DisplayWakeHotkey : NativeWindow, IDisposable
{
    const int Id=0x5932;
    [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd,int id);
    internal static bool Ready {get;private set;}
    internal static event Action<string>? Status;
    bool busy;
    readonly Action? fixture;
    [DllImport("user32.dll")] static extern nint SendMessage(nint hwnd,uint msg,nint w,nint l);
    internal void TestDispatch()=>SendMessage(Handle,0x312,Id,0);
    internal bool Registered {get;private set;}

    internal DisplayWakeHotkey(Action? testAction=null){fixture=testAction;CreateHandle(new CreateParams{Caption="Y2Ksettings display recovery",Parent=new IntPtr(-3)});Registered=RegisterHotKey(Handle,Id,0x4003,0x57);if(fixture is null)Ready=Registered;}
    protected override void WndProc(ref Message m){if(m.Msg==0x312&&m.WParam.ToInt32()==Id){_ = Recover();return;}base.WndProc(ref m);}
    internal async Task Recover(){if(fixture is not null){fixture();return;}if(busy)return;busy=true;try{Status?.Invoke(await DisplayConnection.WakeAll());}catch(Exception ex){Status?.Invoke("Wake failed: "+ex.Message);}finally{busy=false;}}
    public void Dispose(){if(Registered)UnregisterHotKey(Handle,Id);if(fixture is null)Ready=false;DestroyHandle();}
}
