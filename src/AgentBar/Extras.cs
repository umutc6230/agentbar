using System.Runtime.InteropServices;
using System.Text;

namespace AgentBar;

/// NoWindow: the session lives but none of its windows could be brought to the front.
public enum FocusResult { Shown, NoWindow, Closed }

static partial class Native
{
    /// Shows exactly this session, checked against the processes running now: a scan can be seconds old, and a PID
    /// may belong to something else by then.
    public static FocusResult FocusSession(ScanResult scan, SessionView session)
    {
        if (session.Processes.Count == 0) return FocusResult.NoWindow;
        var root = session.Processes[0].Id;
        var now = Processes.Snapshot();
        if (now.All(p => p.Id != root)) return FocusResult.Closed;
        return FocusLauncher(scan with { All = now }, root) ? FocusResult.Shown : FocusResult.NoWindow;
    }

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
            var pid = p.Pid;
            var found = TerminalWindow(pid);
            if (found == IntPtr.Zero) EnumWindows((h, _) =>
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

    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h, uint flags);

    /// The Windows Terminal window a console process sits in. One terminal process can have many windows; each
    /// console has a hidden PseudoConsoleWindow, owned by the right one. Zero for anything else.
    static IntPtr TerminalWindow(int pid)
    {
        var found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var owner);
            if (owner != pid) return true;
            var cls = new StringBuilder(32);
            GetClassName(h, cls, cls.Capacity);
            if (cls.ToString() != "PseudoConsoleWindow") return true;
            var root = GetAncestor(h, 3 /* GA_ROOTOWNER */);
            if (root == h || !IsWindowVisible(root)) return true;
            found = root;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);

    static string GetWindowText(IntPtr h)
    {
        var sb = new StringBuilder(64);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }
}
