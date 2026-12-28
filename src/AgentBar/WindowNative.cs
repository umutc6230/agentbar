using System.Runtime.InteropServices;

namespace AgentBar;

static partial class Native
{
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);

    /// The primary screen's work area in physical pixels, clear of the taskbar even when it hides itself.
    public static PxRect PrimaryWorkArea()
    {
        static PxRect Px(RECT r) => new(r.Left, r.Top, r.Width, r.Height);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromPoint(default, 1 /* primary */), ref info))
            return new PxRect(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));
        return EdgeLayout.ClearOfTaskbar(Px(info.Work), Px(info.Bounds), Px(Taskbar(out _)));
    }

    /// Brings a window of ours to the front; returns the window that was there, or zero when it was already ours.
    public static IntPtr TakeFront(IntPtr window)
    {
        var before = GetForegroundWindow();
        GetWindowThreadProcessId(before, out var pid);
        SetForegroundWindow(window);
        return pid == Environment.ProcessId ? IntPtr.Zero : before;
    }

    public static void GiveBackFront(IntPtr window, IntPtr to)
    {
        if (to != IntPtr.Zero && GetForegroundWindow() == window) SetForegroundWindow(to);
    }

    /// Lets a tool window take the keyboard (the settings text box), until it is hidden again.
    public static void Activate(System.Windows.Window w)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var ex = GetWindowLongPtr(h, -20).ToInt64() & ~0x08000000L;
        SetWindowLongPtr(h, -20, new IntPtr(ex));
        SetForegroundWindow(h);
    }
}
