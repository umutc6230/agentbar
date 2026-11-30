namespace AgentBar.Tests;

public class ResourcesTests
{
    const long GiB = 1L << 30;
    const long Second = 10_000_000;   // 100 ns units

    static ProcInfo P(int pid, long cpu, long created = 1) => new(pid, 1, created, "x.exe", 1, 1, cpu, 0, 0);

    [Fact]
    public void PercentIsShareOfAllCores()
    {
        Assert.Equal(25, CpuSampler.Percent(0, Second, Second, cores: 4));      // one core busy of four
        Assert.Equal(100, CpuSampler.Percent(0, 8 * Second, Second, cores: 4)); // clamped
        Assert.Equal(0, CpuSampler.Percent(5, 3, Second, cores: 4));             // never negative
    }

    [Fact]
    public void FirstSampleAndNewProcessesAreUnknown()
    {
        var s = new CpuSampler(cores: 2);
        var first = s.Sample([P(0, 0), P(10, 0)], wallTicks: 0);
        Assert.Empty(first.ByProcess);
        Assert.Null(first.System);

        // 1 s later: pid 10 used half a core, idle used 1.5 cores, pid 11 is new
        var second = s.Sample([P(0, 3 * Second / 2), P(10, Second / 2), P(11, Second)], wallTicks: Second);
        Assert.Equal(25, second.ByProcess[new ProcId(10, 1)]);
        Assert.False(second.ByProcess.ContainsKey(new ProcId(11, 1)));
        Assert.Equal(25, second.System);
    }

    [Fact]
    public void ReusedPidStartsOverAsUnknown()
    {
        var s = new CpuSampler(cores: 1);
        s.Sample([P(10, 5 * Second, created: 1)], 0);
        var next = s.Sample([P(10, 0, created: 2)], Second);   // same PID, a different process
        Assert.Empty(next.ByProcess);
    }

    [Fact]
    public void RealSamplesSeeOurOwnWork()
    {
        var s = new CpuSampler();
        s.Sample(Processes.Snapshot(), DateTime.UtcNow.Ticks);
        var until = DateTime.UtcNow.AddMilliseconds(300);
        var spin = 0L;
        while (DateTime.UtcNow < until) spin++;   // keep one core busy
        var sample = s.Sample(Processes.Snapshot(), DateTime.UtcNow.Ticks);

        var me = sample.ByProcess.Single(kv => kv.Key.Pid == Environment.ProcessId).Value;
        Assert.InRange(me, 100.0 / Environment.ProcessorCount * 0.3, 100);
        Assert.NotNull(sample.System);
        Assert.InRange(sample.System!.Value, 0, 100);
        Assert.True(spin > 0);
    }

    [Fact]
    public void SystemMemoryIsSane()
    {
        var m = SystemMemory.Read();
        Assert.InRange(m.AvailablePhysical, 1, m.TotalPhysical);
        Assert.InRange(m.CommitUsed, 1, m.CommitLimit);
        Assert.True(m.CommitLimit >= m.TotalPhysical / 2);
        Assert.Equal(m.CommitLimit - m.CommitUsed, m.CommitAvailable);
    }

    static SystemMemory Mem(double totalGiB, double availGiB, double commitFreeGiB = 100) =>
        new((long)(totalGiB * GiB), (long)(availGiB * GiB), 0, (long)(commitFreeGiB * GiB));

    static long[] Peaks(params double[] gib) => gib.Select(g => (long)(g * GiB)).ToArray();

    [Fact]
    public void TooFewSamplesGiveNoNumber()
    {
        var e = Capacity.Estimate(Mem(16, 8), Peaks(1, 1, 1, 1));
        Assert.Null(e.Sessions);
        Assert.Equal(4, e.Samples);
    }

    [Fact]
    public void SixteenGigabyteExample()
    {
        // reserve = max(1.5, 16 * 0.15 = 2.4) GiB; usable = 8 - 2.4 = 5.6 GiB; p90 of the peaks = 1 GiB
        var e = Capacity.Estimate(Mem(16, 8), Peaks(0.5, 0.6, 0.7, 0.8, 0.9, 0.9, 0.9, 0.9, 1.0, 1.0));
        Assert.Equal((long)(2.4 * GiB), e.Reserve, tolerance: 1);
        Assert.Equal(GiB, e.PerSession);
        Assert.Equal(5, e.Sessions);
        Assert.Null(e.Limit);
    }

    [Fact]
    public void SmallMachineKeepsTheFixedReserve()
    {
        // 8 GiB: 15 % is 1.2 GiB, the 1.5 GiB floor wins; 2 GiB free leaves 0.5 GiB, not enough for 0.7 GiB
        var e = Capacity.Estimate(Mem(8, 2), Peaks(0.7, 0.7, 0.7, 0.7, 0.7));
        Assert.Equal(3 * GiB / 2, e.Reserve);
        Assert.Equal(0, e.Sessions);
        Assert.Equal("ram", e.Limit);
    }

    [Fact]
    public void CommitCanBeTheLimit()
    {
        Assert.Equal((0, "commit"), Pick(Capacity.Estimate(Mem(32, 20, commitFreeGiB: 0.5), Peaks(1, 1, 1, 1, 1))));
        Assert.Equal((2, "commit"), Pick(Capacity.Estimate(Mem(32, 20, commitFreeGiB: 2.5), Peaks(1, 1, 1, 1, 1))));
    }

    static (int?, string?) Pick(CapacityEstimate e) => (e.Sessions, e.Limit);
}
