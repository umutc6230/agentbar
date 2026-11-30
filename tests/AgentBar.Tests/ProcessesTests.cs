using System.Diagnostics;

namespace AgentBar.Tests;

public class ProcessesTests
{
    [Fact]
    public void OwnProcessMatchesSystemDiagnostics()
    {
        using var me = Process.GetCurrentProcess();
        me.Refresh();
        var snap = Processes.Snapshot().Single(p => p.Pid == Environment.ProcessId);

        Assert.Equal(me.StartTime.ToUniversalTime().ToFileTimeUtc(), snap.CreateTime);
        Assert.Equal(me.ProcessName + ".exe", snap.Image, ignoreCase: true);
        Assert.Equal(me.SessionId, snap.SessionId);
        Assert.InRange(snap.Threads, 1, me.Threads.Count + 50);
        // memory moves between the two reads; the offsets are right if the values are in the same ballpark
        Assert.InRange(snap.PrivateBytes, me.PrivateMemorySize64 / 2, me.PrivateMemorySize64 * 2);
        Assert.InRange(snap.WorkingSet, me.WorkingSet64 / 2, me.WorkingSet64 * 2);
        Assert.InRange(snap.CpuTime, 1, (long)(me.TotalProcessorTime.Ticks * 1.5) + 10_000_000);
    }

    [Fact]
    public void SnapshotSeesTheSystemProcesses()
    {
        var all = Processes.Snapshot();
        Assert.True(all.Count > 20, $"only {all.Count} processes");
        Assert.Contains(all, p => p.Pid == 0 && p.Image == "System Idle Process");
        Assert.Contains(all, p => p.Pid == 4 && p.Image == "System");
        Assert.Equal(all.Count, all.Select(p => p.Pid).Distinct().Count());
    }

    [Fact]
    public void ChildStartedByUsHasUsAsParent()
    {
        using var child = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
        })!;
        try
        {
            var all = Processes.Snapshot();
            var me = all.Single(p => p.Pid == Environment.ProcessId);
            var kid = all.Single(p => p.Pid == child.Id);
            Assert.Equal("PING.EXE", kid.Image, ignoreCase: true);
            Assert.Equal(me.Pid, kid.ParentPid);
            Assert.True(me.IsParentOf(kid));
            Assert.False(kid.IsParentOf(me));
        }
        finally
        {
            child.Kill();   // our own fixture process, nothing else
            child.WaitForExit();
        }
    }

    [Fact]
    public void ReusedParentPidIsNotAParent()
    {
        var child = Proc(pid: 200, parent: 100, created: 1_000);
        var newerProcessOnTheOldPid = Proc(pid: 100, parent: 4, created: 2_000);
        var realParent = Proc(pid: 100, parent: 4, created: 500);

        Assert.False(newerProcessOnTheOldPid.IsParentOf(child));
        Assert.True(realParent.IsParentOf(child));
        Assert.False(child.IsParentOf(child));
        Assert.NotEqual(newerProcessOnTheOldPid.Id, realParent.Id);
        Assert.Equal(new ProcId(100, 500), realParent.Id);
    }

    [Fact]
    public void SnapshotIsFast()
    {
        Processes.Snapshot();   // warm up: JIT and buffer size
        var sw = Stopwatch.StartNew();
        const int runs = 10;
        for (var i = 0; i < runs; i++) Processes.Snapshot();
        var avg = sw.Elapsed.TotalMilliseconds / runs;
        Assert.True(avg < 50, $"average snapshot {avg:F1} ms");
    }

    static ProcInfo Proc(int pid, int parent, long created) =>
        new(pid, parent, created, "x.exe", 1, 1, 0, 0, 0);
}
