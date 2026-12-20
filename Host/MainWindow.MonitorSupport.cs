using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Y2Kable;
public partial class MainWindow
{
    long _lastMonitorMove;
    bool _applyingMonitorBounds;
    Y2Kable.Core.FullscreenTaskbar _fullscreenTaskbar = new(
        () => new Y2Kable.Core.WindowsFullscreenTaskbar(),
        (stage, error) => PlaybackDiagnostics.Write("fullscreen-taskbar-" + stage,
            new { exception = error?.GetType().Name, hresult = error is null ? null : $"0x{error.HResult:X8}", message = error?.Message }));
    private bool HandleOverlayMonitorShortcut(PlayerKeyInput input)
    {
        if((input.Modifiers & (ModifierKeys.Windows|ModifierKeys.Shift)) != (ModifierKeys.Windows|ModifierKeys.Shift) || input.Key is not (Key.Left or Key.Right))return false;
        if(!IsPlaybackWindowActive())return false;
        if(input.IsRepeat)return true;
        // The physical keyboard arrives through raw input too. Do not depend on
        // legacy key messages reaching the main WPF window behind VLC's HWND.
        long now=Stopwatch.GetTimestamp();
        if(_lastMonitorMove!=0 && Stopwatch.GetElapsedTime(_lastMonitorMove,now).TotalMilliseconds<180)return true;
        _lastMonitorMove=now;
        var screens=Forms.Screen.AllScreens.OrderBy(s=>s.Bounds.Left).ThenBy(s=>s.Bounds.Top).ToArray();
        if(screens.Length<2)return true;
        var current=Forms.Screen.FromHandle(_windowHandle);
        int index=Array.FindIndex(screens,s=>s.DeviceName==current.DeviceName);
        MovePlaybackToMonitor(screens[(Math.Max(0,index)+(input.Key==Key.Right?1:screens.Length-1))%screens.Length]);
        return true;
    }
    private void MovePlaybackToMonitor(Forms.Screen target)
    {
        if(_isFullscreen)
        {
            ApplyFullscreenBounds(target);
            var dpi=VisualDpi();var work=target.WorkingArea;
            _restoreWindowBounds=new Rect(work.Left/dpi.X,work.Top/dpi.Y,
                Math.Min(_restoreWindowBounds.Width,work.Width/dpi.X),Math.Min(_restoreWindowBounds.Height,work.Height/dpi.Y));
        }
        else
        {
            bool maximized=WindowState==WindowState.Maximized;
            if(maximized)WindowState=WindowState.Normal;
            if(GetWindowRect(_windowHandle,out var rect))
            {
                var work=target.WorkingArea;int width=Math.Min(rect.Right-rect.Left,work.Width),height=Math.Min(rect.Bottom-rect.Top,work.Height);
                MoveMonitorWindow(_windowHandle,IntPtr.Zero,work.Left+(work.Width-width)/2,work.Top+(work.Height-height)/2,width,height,0x0014);
            }
            if(maximized)WindowState=WindowState.Maximized;
        }
        RefreshMonitorPresentation();
    }
    private (double X,double Y) VisualDpi(){var d=System.Windows.Media.VisualTreeHelper.GetDpi(this);return(d.DpiScaleX,d.DpiScaleY);}
    private void ApplyFullscreenBounds(Forms.Screen? screen=null)
    {
        if(!_isFullscreen||_applyingMonitorBounds||_windowHandle==IntPtr.Zero)return;
        _applyingMonitorBounds=true;
        try
        {
            var bounds=(screen??Forms.Screen.FromHandle(_windowHandle)).Bounds;
            // Use physical monitor bounds, not the work area reserved for taskbars.
            MoveMonitorWindow(_windowHandle,new IntPtr(-1),bounds.Left,bounds.Top,bounds.Width,bounds.Height,0x0050);
            MarkPlaybackFullscreen(true);
        }
        finally{_applyingMonitorBounds=false;}
    }
    private void MarkPlaybackFullscreen(bool enabled)
    {
        _fullscreenTaskbar.Mark(_windowHandle, enabled);
    }
    private void RefreshMonitorPresentation()
    {
        Dispatcher.BeginInvoke(()=>{ApplyScreenBorder();QueuePresentationLayout();if(_mouseRemoteEnabled)UpdateRemoteCursorClip();},DispatcherPriority.Loaded);
    }
    private void InitializeMonitorSupport()
    {
        SourceInitialized+=(_,_)=>{HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(MonitorWindowMessage);if(!_isFullscreen)Y2Kable.Layout.LowResolutionWindows.Constrain(this,Y2Kable.Layout.LowResolutionWindows.WorkingArea(this));};
        LocationChanged+=(_,_)=>{if(_isFullscreen&&!_applyingMonitorBounds)RefreshMonitorPresentation();};
        Closed+=(_,_)=>_fullscreenTaskbar.Dispose();
    }
    private IntPtr MonitorWindowMessage(IntPtr hwnd,int message,IntPtr wparam,IntPtr lparam,ref bool handled)
    {
        // Reapply after Windows has finished a DPI/display transition. Never
        // replace ordinary window sizing or resize a different application's window.
        if(_isFullscreen && message is 0x02E0 or 0x007E)
            Dispatcher.BeginInvoke(()=>{ApplyFullscreenBounds();RefreshMonitorPresentation();},DispatcherPriority.Loaded);
        else if(!_isFullscreen && message is 0x02E0 or 0x007E)
            Dispatcher.BeginInvoke(()=>Y2Kable.Layout.LowResolutionWindows.Constrain(this,Y2Kable.Layout.LowResolutionWindows.WorkingArea(this)),DispatcherPriority.Loaded);
        return IntPtr.Zero;
    }
    [DllImport("user32.dll",EntryPoint="SetWindowPos")] private static extern bool MoveMonitorWindow(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}
