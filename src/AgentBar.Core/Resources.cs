using System.Runtime.InteropServices;

namespace AgentBar;

/// System memory in bytes. Commit is what Windows has promised to processes; its limit is RAM + page file.
public sealed record SystemMemory(long TotalPhysical, long AvailablePhysical, long CommitUsed, long CommitLimit)
{
    public long CommitAvailable => Math.Max(0, CommitLimit - CommitUsed);

    public static SystemMemory Read() => PlatformBackend.Current.ReadSystemMemory();

    internal static SystemMemory WindowsRead()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref m)) throw new InvalidOperationException($"GlobalMemoryStatusEx failed: {Marshal.GetLastWin32Error()}");
        // ullTotalPageFile / ullAvailPageFile are the commit limit and what is left of it, despite their names
        return new SystemMemory((long)m.TotalPhys, (long)m.AvailPhys, (long)(m.TotalPageFile - m.AvailPageFile), (long)m.TotalPageFile);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);
}

/// CPU % of the whole machine (100 = every logical core busy), from the CPU time two snapshots apart.
/// <param name="System">Busy share of the machine, from the Idle process; null on the first sample.</param>
public sealed record CpuSample(IReadOnlyDictionary<ProcId, double> ByProcess, double? System);

public sealed class CpuSampler(int cores)
{
    Dictionary<ProcId, long> last = [];
    long lastWall;

    public CpuSampler() : this(Environment.ProcessorCount) { }

    /// <param name="wallTicks">Stopwatch-independent wall clock in 100 ns units (e.g. DateTime.UtcNow.Ticks).</param>
    /// A process seen for the first time has no entry: show it as unknown, not 0.
    public CpuSample Sample(IReadOnlyList<ProcInfo> snapshot, long wallTicks)
    {
        var byProcess = new Dictionary<ProcId, double>();
        double? system = null;
        var elapsed = wallTicks - lastWall;
        if (last.Count > 0 && elapsed > 0)
        {
            foreach (var p in snapshot)
                if (last.TryGetValue(p.Id, out var before)) byProcess[p.Id] = Percent(before, p.CpuTime, elapsed, cores);
            if (snapshot.FirstOrDefault(p => p.Pid == 0) is { } idle && byProcess.TryGetValue(idle.Id, out var idlePct))
                system = Math.Clamp(100 - idlePct, 0, 100);
            else if (byProcess.Count > 0)
                system = Math.Clamp(byProcess.Values.Sum(), 0, 100);
        }
        last = snapshot.ToDictionary(p => p.Id, p => p.CpuTime);
        lastWall = wallTicks;
        return new CpuSample(byProcess, system);
    }

    public static double Percent(long cpuBefore, long cpuNow, long elapsed, int cores) =>
        Math.Clamp((cpuNow - cpuBefore) * 100.0 / (elapsed * (double)cores), 0, 100);
}

/// How many more agent sessions the free memory is likely to hold. Never a promise.
/// <param name="Sessions">Null when there are too few samples to say.</param>
public sealed record CapacityEstimate(int? Sessions, long Reserve, long PerSession, int Samples, string? Limit);

public static class Capacity
{
    public const int MinSamples = 5;
    const long GiB = 1L << 30;

    /// PRD 7.4: reserve = max(1.5 GiB, 15 % of RAM); per session = p90 of observed session peaks (private bytes).
    public static CapacityEstimate Estimate(SystemMemory mem, IReadOnlyList<long> sessionPeaks)
    {
        var reserve = Math.Max(3 * GiB / 2, mem.TotalPhysical * 15 / 100);
        if (sessionPeaks.Count < MinSamples) return new(null, reserve, 0, sessionPeaks.Count, null);

        var sorted = sessionPeaks.Order().ToArray();
        var perSession = Math.Max(1, sorted[(int)Math.Ceiling(0.9 * sorted.Length) - 1]);
        var usable = Math.Max(0, mem.AvailablePhysical - reserve);
        var byRam = (int)(usable / perSession);
        if (mem.CommitAvailable < perSession) return new(0, reserve, perSession, sorted.Length, "commit");
        var byCommit = (int)(mem.CommitAvailable / perSession);
        return byCommit < byRam
            ? new(byCommit, reserve, perSession, sorted.Length, "commit")
            : new(byRam, reserve, perSession, sorted.Length, byRam == 0 ? "ram" : null);
    }
}
