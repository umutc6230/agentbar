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
}
