using System.Runtime.InteropServices;

namespace AgentBar;

public sealed class WindowsPlatformBackend : IPlatformBackend
{
    static readonly HashSet<string> ProtectedImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "smss.exe", "csrss.exe", "wininit.exe", "services.exe",
        "lsass.exe", "lsaiso.exe", "winlogon.exe", "fontdrvhost.exe", "dwm.exe",
        "explorer.exe", "svchost.exe", "memory compression", "secure system",
    };

    public string Name => "Windows";

    public string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agentbar");

    public string ConfigDirectory => DataDirectory;

    public bool IsProtectedSystemImage(string image) => ProtectedImages.Contains(image);

    public List<ProcInfo> SnapshotProcesses() => Processes.WindowsSnapshot();

    public ProcDetail? ReadProcessDetails(ProcId id) => ProcDetails.WindowsRead(id);

    public List<Endpoint> SnapshotPorts() => Ports.WindowsSnapshot();

    public SystemMemory ReadSystemMemory() => SystemMemory.WindowsRead();

    public bool IsElevated(ProcId id) => Security.WindowsIsElevated(id);

    /// WM_CLOSE to the target's own visible windows; without one, Ctrl+C through the helper. Windows of its children
    /// come last: a CLI that drives a visible browser must get the Ctrl+C, not lose only its browser.
    public bool RequestGentleClose(ProcId target, IReadOnlyList<ProcId> tree, string? helperExe = null) =>
        CloseWindows(new() { [target.Pid] = target })
        || Actions.CtrlC(target, tree, helperExe)
        || CloseWindows(tree.ToDictionary(p => p.Pid));

    public bool ForceTerminate(ProcId id)
    {
        var h = OpenProcess(0x0001 | 0x1000, false, id.Pid);   // TERMINATE | QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return false;
        try
        {
            return GetProcessTimes(h, out var c, out var e, out _, out _) && c == id.CreateTime && e == 0 && TerminateProcess(h, 1);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    public bool OwnedByOtherUser(ProcId id) => false;

    /// Posts WM_CLOSE to the visible top-level windows of these processes; false when none has one.
    static bool CloseWindows(Dictionary<int, ProcId> pids)
    {
        var any = false;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pids.TryGetValue((int)pid, out var id) && IsWindowVisible(h) && ProcDetails.Read(id) is { AccessDenied: false }) { PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); any = true; }
            return true;
        }, IntPtr.Zero);
        return any;
    }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32")] static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
}
