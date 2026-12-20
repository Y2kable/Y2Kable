using System.Runtime.InteropServices;
using System.Windows;
namespace Y2Kable;

// One resident player per user and product. Relaunches signal its UI thread.
internal sealed class ResidentInstance : IDisposable
{
    readonly Mutex mutex;
    readonly EventWaitHandle signal;
    RegisteredWaitHandle? registration;
    public bool IsFirst { get; }
    public ResidentInstance(string name,Action activate)
    {
        var key="Local\\Y2Kable."+name+"."+Environment.UserName+"."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToUpperInvariant())))[..16];
        signal=new(false,EventResetMode.AutoReset,key+".Activate");
        mutex=new(true,key,out var first);IsFirst=first;
        if(first)registration=ThreadPool.RegisterWaitForSingleObject(signal,(_,_)=>Application.Current.Dispatcher.BeginInvoke(activate),null,Timeout.Infinite,false);
        else { AllowSetForegroundWindow(-1);signal.Set(); }
    }
    public void Dispose(){registration?.Unregister(null);signal.Dispose();mutex.Dispose();}
    [DllImport("user32.dll")]static extern bool AllowSetForegroundWindow(int processId);
}
