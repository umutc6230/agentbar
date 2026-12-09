using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AgentBar;

/// Keeps the PC awake while an agent works (opt-in): one Windows power request, set while any session is
/// working and cleared as soon as none is or AgentBar exits. Never keeps the display on. Linux holds a
/// systemd-inhibit and macOS a caffeinate child for the same time.
public sealed class KeepAwake : IDisposable
{
    IntPtr request = IntPtr.Zero;
    bool held;

    public bool Held => held;

    Process? child;

    public void Set(bool wanted)
    {
        if (wanted == held) return;
        if (!OperatingSystem.IsWindows()) { held = wanted ? StartChild() : StopChild(); return; }
        if (request == IntPtr.Zero)
        {
            var ctx = new ReasonContext { Version = 0, Flags = 1 /* POWER_REQUEST_CONTEXT_SIMPLE_STRING */, Reason = "AgentBar: an AI agent is working" };
            request = PowerCreateRequest(ref ctx);
            if (request == new IntPtr(-1)) { request = IntPtr.Zero; return; }
        }
        // PowerRequestSystemRequired = 1
        held = wanted ? PowerSetRequest(request, 1) : !PowerClearRequest(request, 1) && held;
    }

    bool StartChild()
    {
        try
        {
            var psi = OperatingSystem.IsMacOS()
                ? new ProcessStartInfo("caffeinate", "-i")
                : new ProcessStartInfo("systemd-inhibit", "--what=sleep:idle --who=AgentBar --why=\"An AI agent is working\" --mode=block sleep infinity");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            child = Process.Start(psi);
            return child != null;
        }
        catch (Exception) { return false; }   // no systemd / caffeinate: stay as before, never fail the scan
    }

    bool StopChild()
    {
        try { child?.Kill(true); } catch (Exception) { }
        child?.Dispose();
        child = null;
        return false;
    }

    public void Dispose()
    {
        Set(false);
        if (request != IntPtr.Zero) { CloseHandle(request); request = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ReasonContext
    {
        public uint Version, Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
    }

    [DllImport("kernel32", SetLastError = true)] static extern IntPtr PowerCreateRequest(ref ReasonContext ctx);
    [DllImport("kernel32", SetLastError = true)] static extern bool PowerSetRequest(IntPtr h, int type);
    [DllImport("kernel32", SetLastError = true)] static extern bool PowerClearRequest(IntPtr h, int type);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
}

/// Per-process GPU use from the Windows performance counters Task Manager uses (PDH). Utilisation needs two
/// samples; a machine without these counters just gets nothing (never zeros).
public sealed class Gpu : IDisposable
{
    IntPtr query, engine, memory;
    readonly bool ok;
    bool primed;

    public Gpu()
    {
        ok = OperatingSystem.IsWindows() && PdhOpenQuery(null, IntPtr.Zero, out query) == 0
            && PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out engine) == 0
            && PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out memory) == 0;
    }

    /// pid -> (busiest engine %, dedicated VRAM bytes). Empty on the first call and when counters are missing.
    public Dictionary<int, (double Util, long Vram)> Sample()
    {
        var result = new Dictionary<int, (double, long)>();
        if (!ok || PdhCollectQueryData(query) != 0) return result;
        if (!primed) { primed = true; return result; }
        // engines: "pid_1234_luid_..._engtype_3D"; a process's GPU % is its busiest engine type, as in Task Manager
        var byEngine = new Dictionary<(int, string), double>();
        foreach (var (name, v) in Read(engine))
            if (Pid(name) is { } pid)
            {
                var idx = name.LastIndexOf("engtype_", StringComparison.Ordinal);
                var type = idx >= 0 ? name[(idx + 8)..] : "";
                byEngine[(pid, type)] = byEngine.GetValueOrDefault((pid, type)) + v;
            }
        foreach (var ((pid, _), v) in byEngine)
            result[pid] = (Math.Min(100, Math.Max(result.GetValueOrDefault(pid).Item1, v)), 0);
        foreach (var (name, v) in Read(memory))
            if (Pid(name) is { } pid)
                result[pid] = (result.GetValueOrDefault(pid).Item1, result.GetValueOrDefault(pid).Item2 + (long)v);
        return result;
    }

    internal static int? Pid(string instance) =>
        instance.StartsWith("pid_", StringComparison.Ordinal) && int.TryParse(instance[4..].Split('_')[0], out var p) ? p : null;

    static List<(string, double)> Read(IntPtr counter)
    {
        var list = new List<(string, double)>();
        uint size = 0, count;
        if (PdhGetFormattedCounterArrayW(counter, 0x200 /* PDH_FMT_DOUBLE */, ref size, out count, IntPtr.Zero) != unchecked((int)0x800007D2)) return list;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, 0x200, ref size, out count, buf) != 0) return list;
            var item = Marshal.SizeOf<Item>();
            for (var i = 0; i < count; i++)
            {
                var it = Marshal.PtrToStructure<Item>(buf + i * item);
                if (it.Status == 0) list.Add((Marshal.PtrToStringUni(it.Name) ?? "", it.Value));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return list;
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero) { PdhCloseQuery(query); query = IntPtr.Zero; }
    }

    // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, then { DWORD CStatus; [pad]; double }
    [StructLayout(LayoutKind.Sequential)]
    struct Item
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh")] static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
    [DllImport("pdh")] static extern int PdhCloseQuery(IntPtr query);
}
