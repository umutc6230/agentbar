using Xunit;

namespace AgentBar.Tests;

public sealed class CloseTrackerTests
{
    static ActionPlan FakePlan(string title = "MCP server", TimeSpan? ttl = null)
    {
        var proc = new ProcInfo(99999, 0, 123456, "node.exe", 1, 1, 1024, 1024, 0);
        return new ActionPlan(Guid.NewGuid(), proc, [proc], [], title, "svc:test", DateTime.UtcNow + (ttl ?? ActionPlan.Ttl), null);
    }

    [Fact]
    public void BulkForceNeedsSeparateApprovalAndKeepsOriginalDeadline()
    {
        var tracker = new CloseTracker();
        tracker.QueueForce(FakePlan(ttl: TimeSpan.FromSeconds(-1)), "expired");
        Assert.Empty(tracker.Snapshot());
        var plan = FakePlan();
        tracker.QueueForce(plan, "timeout");
        tracker.QueueForce(plan, "duplicate");
        var pending = Assert.Single(tracker.Snapshot());
        Assert.Equal(CloseJobState.NeedsForce, pending.State);
        Assert.Equal(plan, pending.PendingForcePlan);
        tracker.Dismiss(pending.Id);
        Assert.Null(tracker.ConfirmForce(pending.Id, (_, _) => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task SingleClose_RunsInBackground_DeduplicatesAndCompletes()
    {
        var tracker = new CloseTracker();
        using var gate = new ManualResetEventSlim();
        var afterCalled = new TaskCompletionSource();
        var executions = 0;

        var plan = FakePlan();
        var j1 = tracker.StartSingle(plan, force: false, "svc:1", "MCP server",
            (_, _) =>
            {
                Interlocked.Increment(ref executions);
                gate.Wait();
                return (ActionResult.Success, "Kapandı");
            },
            onAfterExecute: () => afterCalled.TrySetResult());

        // Starting again for the same key while running returns the same job without re-executing
        var j2 = tracker.StartSingle(plan, force: false, "svc:1", "MCP server",
            (_, _) => { Interlocked.Increment(ref executions); return (ActionResult.Success, "Kapandı"); });

        Assert.Equal(j1.Id, j2.Id);
        Assert.True(tracker.HasRunning);
        Assert.Equal(CloseJobState.Running, tracker.FindByKey("svc:1")?.State);

        gate.Set();
        await afterCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, executions);
        Assert.False(tracker.HasRunning);
        var done = tracker.FindLatestByKey("svc:1");
        Assert.NotNull(done);
        Assert.Equal(CloseJobState.Done, done!.State);
        Assert.Contains("MCP server", done.Outcome);
    }

    [Fact]
    public async Task NeedsForce_AllowsSecondConfirmationAndRunsWithForceTrue()
    {
        var tracker = new CloseTracker();
        var firstDone = new TaskCompletionSource();
        var secondDone = new TaskCompletionSource();
        var sawForce = false;

        var job = tracker.StartSingle(FakePlan(), force: false, "svc:2", "TermFlow",
            (_, force) =>
            {
                Assert.False(force);
                return (ActionResult.NeedsForce, "5 sn içinde kapanmadı");
            },
            onAfterExecute: () => firstDone.TrySetResult());

        await firstDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var waiting = tracker.FindByKey("svc:2");
        Assert.NotNull(waiting);
        Assert.Equal(CloseJobState.NeedsForce, waiting!.State);
        Assert.NotNull(waiting.PendingForcePlan);

        var forced = tracker.ConfirmForce(job.Id,
            (_, force) =>
            {
                sawForce = force;
                return (ActionResult.Success, "Kapandı");
            },
            onAfterExecute: () => secondDone.TrySetResult());

        Assert.NotNull(forced);
        await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(sawForce);
        var done = tracker.FindLatestByKey("svc:2");
        Assert.Equal(CloseJobState.Done, done?.State);
    }

    [Fact]
    public async Task BulkClose_ReportsProgressAndSurvivesIndependentOfWindows()
    {
        var tracker = new CloseTracker();
        var seenProgress = new List<(int Done, string? Item)>();
        var finished = new TaskCompletionSource<int>();

        tracker.Changed += () =>
        {
            var j = tracker.FindByKey("bulk:services");
            if (j is { State: CloseJobState.Running })
                lock (seenProgress) seenProgress.Add((j.Completed, j.CurrentItem));
        };

        tracker.StartBulk("bulk:services", "3 boşta servis", 3, progress =>
        {
            progress(0, "MCP A");
            progress(1, "MCP A");
            progress(1, "MCP B");
            progress(2, "MCP B");
            progress(2, "MCP C");
            progress(3, "MCP C");
            return (3, 0, 0, []);
        }, ok => finished.TrySetResult(ok));

        var okCount = await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, okCount);
        Assert.False(tracker.HasRunning);
        var done = tracker.FindLatestByKey("bulk:services");
        Assert.NotNull(done);
        Assert.Equal(CloseJobState.Done, done!.State);
        Assert.Equal(3, done.Completed);
        Assert.True(seenProgress.Count > 0);
    }

    [Fact]
    public async Task PruneExpired_RemovesOldDoneAndExpiredNeedsForceButKeepsRunning()
    {
        var tracker = new CloseTracker();
        using var gate = new ManualResetEventSlim();
        var doneSignal = new TaskCompletionSource();
        var forceSignal = new TaskCompletionSource();

        tracker.StartSingle(FakePlan(), false, "run:1", "RunningSvc",
            (_, _) => { gate.Wait(); return (ActionResult.Success, "ok"); });
        tracker.StartSingle(FakePlan(), false, "done:1", "DoneSvc",
            (_, _) => (ActionResult.Success, "ok"),
            onAfterExecute: () => doneSignal.TrySetResult());
        tracker.StartSingle(FakePlan(), false, "force:1", "ForceSvc",
            (_, _) => (ActionResult.NeedsForce, "timeout"),
            onAfterExecute: () => forceSignal.TrySetResult());

        await Task.WhenAll(doneSignal.Task, forceSignal.Task).WaitAsync(TimeSpan.FromSeconds(5));

        // Snapshot orders Running -> NeedsForce -> Done
        var snap = tracker.Snapshot();
        Assert.Equal(3, snap.Count);
        Assert.Equal(CloseJobState.Running, snap[0].State);
        Assert.Equal(CloseJobState.NeedsForce, snap[1].State);
        Assert.Equal(CloseJobState.Done, snap[2].State);

        // Advance time past DoneTtl and ActionPlan.Ttl: Done and NeedsForce expire, Running stays
        var pruned = tracker.PruneExpired(DateTime.UtcNow + ActionPlan.Ttl + TimeSpan.FromSeconds(10));
        Assert.True(pruned);
        var remaining = tracker.Snapshot();
        Assert.Single(remaining);
        Assert.Equal("run:1", remaining[0].TargetKey);

        gate.Set();
    }

    [Fact]
    public void MemoryHogs_GroupsByImage_OrdersByPrivateBytes_AndRespectsGuards()
    {
        var ownSession = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        var chrome1 = new ProcInfo(2001, 100, 1000, "chrome.exe", ownSession, 10, 0, 600L << 20, 500L << 20);
        var chrome2 = new ProcInfo(2002, 2001, 1001, "CHROME.EXE", ownSession, 8, 0, 900L << 20, 800L << 20);
        var svchost = new ProcInfo(500, 4, 100, "svchost.exe", ownSession, 5, 0, 400L << 20, 400L << 20);
        var custom = new ProcInfo(3001, 100, 1002, "myapp.exe", ownSession, 2, 0, 200L << 20, 200L << 20);
        var tiny = new ProcInfo(3002, 100, 1003, "tiny.exe", ownSession, 1, 0, 100_000, 100_000);
        var idle = new ProcInfo(0, 0, 0, "System Idle Process", 0, 1, 0, 0, 999L << 20);

        var sys = new SystemView(16L << 30, 4L << 30, 12L << 30, 32L << 30, 10, 0, 0, new CapacityEstimate(null, 0, 0, 0, null));
        var scan = new ScanResult(DateTime.UtcNow, 6, 0, sys, [])
        {
            All = [chrome1, chrome2, svchost, custom, tiny, idle],
        };

        var userProtected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "myapp.exe" };
        var groups = PanelRows.MemoryHogs(scan, userProtected);

        // PID 0 and <1MB tiny.exe excluded -> 3 groups: chrome (1300M), svchost (400M), myapp (200M)
        Assert.Equal(3, groups.Count);
        Assert.Equal("CHROME.EXE", groups[0].Image, ignoreCase: true);
        Assert.Equal(1300L << 20, groups[0].PrivateBytes);
        Assert.Equal(2, groups[0].Processes.Count);
        Assert.False(groups[0].Protected);
        Assert.Equal(2, groups[0].Closable.Count);

        // svchost.exe is hard-guard protected
        Assert.Equal("svchost.exe", groups[1].Image);
        Assert.True(groups[1].Protected);
        Assert.Empty(groups[1].Closable);

        // myapp.exe is user-protected
        Assert.Equal("myapp.exe", groups[2].Image);
        Assert.True(groups[2].Protected);
        Assert.Empty(groups[2].Closable);
    }
}
