using System.Runtime.InteropServices;
using System.Text;

namespace AgentBar;

static partial class Native
{
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

    /// Brings the window of the session (or of what started it: Claude desktop, TermFlow, a terminal) to the
    /// front. False when none of them has a visible window.
    public static bool FocusLauncher(ScanResult scan, ProcId root)
    {
        var tree = new ProcTree(scan.All);
        var p = tree.Get(root);
        for (var i = 0; p != null && i < 16; i++, p = tree.Parent(p))
        {
            var found = IntPtr.Zero;
            var pid = p.Pid;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var owner);
                if (owner == pid && IsWindowVisible(h) && GetWindowText(h) is { Length: > 0 }) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) continue;
            if (IsIconic(found)) ShowWindow(found, 9);   // SW_RESTORE
            // a background process may not take the foreground: a synthetic Alt press lets it (documented trick)
            keybd_event(0x12, 0, 0, IntPtr.Zero);
            keybd_event(0x12, 0, 2, IntPtr.Zero);
            return SetForegroundWindow(found);
        }
        return false;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);

    static string GetWindowText(IntPtr h)
    {
        var sb = new StringBuilder(64);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }
}
