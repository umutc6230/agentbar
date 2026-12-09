using System.Runtime.InteropServices;

namespace AgentBar;

static partial class Native
{
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);

    /// Lets a tool window take the keyboard (the settings text box), until it is hidden again.
    public static void Activate(System.Windows.Window w)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var ex = GetWindowLongPtr(h, -20).ToInt64() & ~0x08000000L;
        SetWindowLongPtr(h, -20, new IntPtr(ex));
        SetForegroundWindow(h);
    }
}
