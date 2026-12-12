namespace AgentBar;

public enum CloseJobState { Running, NeedsForce, Done, Failed }

/// Snapshot of a confirmed close operation running (or recently completed) in the background.
/// Survives flyout and panel dismissal so closing always finishes once confirmed.
public sealed record CloseJob(
    Guid Id,
    string TargetKey,
    string Label,
    CloseJobState State,
    int Total,
    int Completed,
    string? CurrentItem,
    string? Outcome,
    ActionPlan? PendingForcePlan,
    DateTime StartedUtc,
    DateTime? FinishedUtc)
{
    public bool IsBulk => Total > 1;
}

/// Tracks all confirmed close operations (single session/service/port/residue, bulk idle services,
/// bulk idle sessions, and auto-idle) independently of any window's lifetime.
public sealed class CloseTracker
{
    static long? Available()
    {
        try { return SystemMemory.Read().AvailablePhysical; }
        catch (Exception) { return null; } // Measurement must not interfere with closing.
    }

    static string MemoryChange(long? before)
    {
        if (before == null || Available() is not { } after) return "";
        var delta = after - before.Value;
        return L.T(" · Boş RAM ", " · Free RAM ") + (delta >= 0 ? "+" : "−") + L.Bytes(Math.Abs(delta));
    }

    public static readonly TimeSpan DoneTtl = TimeSpan.FromSeconds(6);

    readonly object gate = new();
    readonly List<CloseJob> jobs = [];
    readonly Action<Action> dispatch;

    public event Action? Changed;

    public CloseTracker(Action<Action>? dispatch = null)
    {
        this.dispatch = dispatch ?? (a => a());
    }

    public IReadOnlyList<CloseJob> Snapshot()
    {
        lock (gate)
            return jobs
                .OrderBy(j => j.State switch { CloseJobState.Running => 0, CloseJobState.NeedsForce => 1, _ => 2 })
                .ThenByDescending(j => j.StartedUtc)
                .ToList();
    }

    public bool HasRunning
    {
        get
        {
            lock (gate) return jobs.Any(j => j.State == CloseJobState.Running);
        }
    }

    public CloseJob? FindByKey(string targetKey)
    {
        lock (gate)
            return jobs.FirstOrDefault(j => j.TargetKey == targetKey && j.State is CloseJobState.Running or CloseJobState.NeedsForce);
    }

    public CloseJob? FindLatestByKey(string targetKey)
    {
        lock (gate)
            return jobs
                .Where(j => j.TargetKey == targetKey)
                .OrderByDescending(j => j.StartedUtc)
                .FirstOrDefault();
    }

    /// Starts a confirmed single-target close (session, service, port, or residue) in the background.
    public CloseJob StartSingle(
        ActionPlan plan,
        bool force,
        string targetKey,
        string label,
        Func<ActionPlan, bool, (ActionResult Result, string Detail)> executor,
        Action? onAfterExecute = null)
    {
        lock (gate)
        {
            var existing = jobs.FirstOrDefault(j => j.TargetKey == targetKey && j.State == CloseJobState.Running);
            if (existing != null) return existing;
            // replace any stale NeedsForce/Done entry for the same target
            jobs.RemoveAll(j => j.TargetKey == targetKey);
        }

        var job = new CloseJob(
            Guid.NewGuid(), targetKey, label, CloseJobState.Running,
            Total: 1, Completed: 0, CurrentItem: label, Outcome: null,
            PendingForcePlan: null, DateTime.UtcNow, FinishedUtc: null);
        Add(job);

        Task.Run(() =>
        {
            var before = Available();
            (ActionResult result, string detail) outcome;
            try { outcome = executor(plan, force); }
            catch (Exception e) { outcome = (ActionResult.Failed, e.GetBaseException().Message); }

            var now = DateTime.UtcNow;
            if (outcome.result == ActionResult.NeedsForce)
            {
                var freshPlan = plan;
                Update(job.Id, j => j with
                {
                    State = CloseJobState.NeedsForce,
                    Outcome = outcome.detail,
                    PendingForcePlan = freshPlan,
                    FinishedUtc = now,
                });
            }
            else
            {
                var ok = outcome.result is ActionResult.Success or ActionResult.AlreadyExited;
                if (outcome.result is ActionResult.Success or ActionResult.Partial) outcome.detail += MemoryChange(before);
                var msg = ok
                    ? L.T($"✓ {label}: {outcome.detail}", $"✓ {label}: {outcome.detail}")
                    : L.T($"⚠ {label}: {outcome.detail}", $"⚠ {label}: {outcome.detail}");
                Update(job.Id, j => j with
                {
                    State = ok ? CloseJobState.Done : CloseJobState.Failed,
                    Completed = 1,
                    Outcome = msg,
                    PendingForcePlan = null,
                    FinishedUtc = now,
                });
                SchedulePrune(job.Id);
            }
            onAfterExecute?.Invoke();
        });

        return job;
    }

    // Bulk items use the same explicit second step as a single close.
    public (ActionResult Result, string Detail) GentleBulkItem(ActionPlan plan, Func<ScanResult> scan, ISet<string> protect)
    {
        var outcome = Actions.Execute(plan, false, scan, userProtected: protect);
        if (outcome.Result == ActionResult.NeedsForce) QueueForce(plan, outcome.Detail);
        return outcome;
    }

    public void QueueForce(ActionPlan plan, string reason)
    {
        var key = $"pending:{plan.Target.Pid}:{plan.Target.CreateTime}";
        var now = DateTime.UtcNow;
        lock (gate)
        {
            if (plan.Expired(now) || jobs.Any(j => j.TargetKey == key && j.State is CloseJobState.Running or CloseJobState.NeedsForce)) return;
            jobs.Add(new CloseJob(Guid.NewGuid(), key, plan.Title, CloseJobState.NeedsForce,
                1, 0, null, reason, plan, now, now));
        }
        Notify();
    }

    /// Runs the user-confirmed second step (TerminateProcess) for a job currently in NeedsForce state.
    public CloseJob? ConfirmForce(
        Guid jobId,
        Func<ActionPlan, bool, (ActionResult Result, string Detail)> executor,
        Action? onAfterExecute = null)
    {
        CloseJob? current;
        lock (gate)
            current = jobs.FirstOrDefault(j => j.Id == jobId && j.State == CloseJobState.NeedsForce);
        if (current?.PendingForcePlan is not { } plan || plan.Expired(DateTime.UtcNow))
        {
            Dismiss(jobId);
            return null;
        }
        return StartSingle(plan, force: true, current.TargetKey, current.Label, executor, onAfterExecute);
    }

    /// Starts a confirmed multi-item close (bulk idle services, bulk idle sessions, or auto-idle) in the background.
    /// <paramref name="work"/> receives a progress callback (completed, currentItem) and returns (ok, failed, skipped, reasons).
    public CloseJob StartBulk(
        string targetKey,
        string label,
        int total,
        Func<Action<int, string?>, (int Ok, int Failed, int Skipped, List<string> Why)> work,
        Action<int>? onAfterExecute = null)
    {
        lock (gate)
        {
            var existing = jobs.FirstOrDefault(j => j.TargetKey == targetKey && j.State == CloseJobState.Running);
            if (existing != null) return existing;
            jobs.RemoveAll(j => j.TargetKey == targetKey);
        }

        var job = new CloseJob(
            Guid.NewGuid(), targetKey, label, CloseJobState.Running,
            Total: Math.Max(1, total), Completed: 0, CurrentItem: null, Outcome: null,
            PendingForcePlan: null, DateTime.UtcNow, FinishedUtc: null);
        Add(job);

        Task.Run(() =>
        {
            var before = Available();
            int ok = 0, failed = 0, skipped = 0;
            List<string> why;
            try
            {
                (ok, failed, skipped, why) = work((done, currentName) =>
                {
                    Update(job.Id, j => j with { Completed = Math.Clamp(done, 0, j.Total), CurrentItem = currentName });
                });
            }
            catch (Exception e)
            {
                failed = Math.Max(1, total);
                why = [e.GetBaseException().Message];
            }

            var summary = L.T(
                $"✓ {ok} kapandı" + (failed > 0 ? $" · ⚠ {failed} kapanmadı" : "") + (skipped > 0 ? $" · {skipped} atlandı" : ""),
                $"✓ {ok} closed" + (failed > 0 ? $" · ⚠ {failed} failed" : "") + (skipped > 0 ? $" · {skipped} skipped" : ""))
                + (ok > 0 ? MemoryChange(before) : "")
                + (why.Count > 0 ? "\n" + string.Join("\n", why.GroupBy(w => w).Select(g => $"{g.Count()} × {g.Key}")) : "");

            var now = DateTime.UtcNow;
            Update(job.Id, j => j with
            {
                State = failed > 0 && ok == 0 ? CloseJobState.Failed : CloseJobState.Done,
                Completed = j.Total,
                CurrentItem = null,
                Outcome = summary,
                FinishedUtc = now,
            });
            SchedulePrune(job.Id);
            onAfterExecute?.Invoke(ok);
        });

        return job;
    }

    public void Dismiss(Guid jobId)
    {
        var removed = false;
        lock (gate) removed = jobs.RemoveAll(j => j.Id == jobId) > 0;
        if (removed) Notify();
    }

    public bool PruneExpired(DateTime nowUtc)
    {
        var removed = false;
        lock (gate)
        {
            removed = jobs.RemoveAll(j =>
                (j.State is CloseJobState.Done or CloseJobState.Failed && j.FinishedUtc is { } f && nowUtc - f >= DoneTtl)
                || (j.State == CloseJobState.NeedsForce && j.PendingForcePlan is { } p && p.Expired(nowUtc))) > 0;
        }
        if (removed) Notify();
        return removed;
    }

    void Add(CloseJob job)
    {
        lock (gate) jobs.Add(job);
        Notify();
    }

    void Update(Guid id, Func<CloseJob, CloseJob> transform)
    {
        var changed = false;
        lock (gate)
        {
            var idx = jobs.FindIndex(j => j.Id == id);
            if (idx >= 0)
            {
                jobs[idx] = transform(jobs[idx]);
                changed = true;
            }
        }
        if (changed) Notify();
    }

    void SchedulePrune(Guid jobId)
    {
        _ = Task.Delay(DoneTtl).ContinueWith(_ =>
        {
            var removed = false;
            lock (gate)
            {
                removed = jobs.RemoveAll(j => j.Id == jobId && j.State is CloseJobState.Done or CloseJobState.Failed) > 0;
            }
            if (removed) Notify();
        });
    }

    void Notify() => dispatch(() => Changed?.Invoke());
}
