using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Y2Kable.Core;

public interface IFullscreenTaskbarSession : IDisposable
{
    void Initialize();
    void Mark(nint window, bool fullscreen);
}

// Called on the window's STA thread. Shell notifications are optional; monitor
// positioning must never depend on them. One initialization attempt per entry.
public sealed class FullscreenTaskbar(Func<IFullscreenTaskbarSession> create, Action<string, Exception?> log) : IDisposable
{
    IFullscreenTaskbarSession? session;
    bool attempted, disposed;
    nint window;
    public void BeginEntry() { if (!disposed) attempted = false; }
    static bool Expected(Exception ex) => ex is COMException or NotImplementedException or InvalidComObjectException;
    public void Mark(nint handle, bool enabled)
    {
        if (disposed || handle == 0) return;
        window = handle;
        if (session is null)
        {
            if (!enabled || attempted) return;
            attempted = true;
            IFullscreenTaskbarSession? pending = null;
            try
            {
                pending = create();
                pending.Initialize();
                session = pending;
                pending = null; // Ownership transfers only after successful initialization.
                log("initialized", null);
            }
            catch (Exception ex) when (Expected(ex)) { log("initialization-failed", ex); }
            finally { Release(pending); }
            if (session is null) return;
        }
        try { session.Mark(handle, enabled); }
        catch (Exception ex) when (Expected(ex))
        {
            attempted = true;
            var unusable = session;
            session = null;
            log("notification-failed", ex);
            Release(unusable);
        }
    }
    void Release(IFullscreenTaskbarSession? owned)
    {
        if (owned is null) return;
        try { owned.Dispose(); }
        catch (Exception ex) when (Expected(ex)) { log("release-failed", ex); }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var owned = session;
        session = null;
        if (owned is null) return; // Closing must never create or retry a shell object.
        try { if (window != 0) owned.Mark(window, false); }
        catch (Exception ex) when (Expected(ex)) { log("shutdown-notification-failed", ex); }
        finally { Release(owned); }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsFullscreenTaskbar : IFullscreenTaskbarSession
{
    ITaskbarList2? taskbar;
    public WindowsFullscreenTaskbar()
    {
        object? pending = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!);
        try { taskbar = (ITaskbarList2)pending!; pending = null; }
        catch (InvalidCastException ex) { throw new COMException("The shell does not expose ITaskbarList2.", ex); }
        finally { if (pending is not null && Marshal.IsComObject(pending)) Marshal.ReleaseComObject(pending); }
    }
    public void Initialize() => taskbar!.HrInit();
    public void Mark(nint window, bool fullscreen) => taskbar!.MarkFullscreenWindow(window, fullscreen);
    public void Dispose()
    {
        var owned = taskbar;
        taskbar = null;
        if (owned is not null) Marshal.ReleaseComObject(owned);
    }
    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList2
    {
        void HrInit(); void AddTab(nint hwnd); void DeleteTab(nint hwnd); void ActivateTab(nint hwnd); void SetActiveAlt(nint hwnd);
        void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
    }
}
