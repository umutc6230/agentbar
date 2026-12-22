using System.IO;
using System.Text.Json;

namespace AgentBar;

/// Scans in the background and hands each result to the UI thread. A failed scan keeps the last good result
/// and reports why, so the strip can show it is degraded instead of going blank.
public sealed class Watcher
{
    const double ActiveCpu = 0.5;

    // the UI thread of whichever front end runs (WPF on Windows, Avalonia elsewhere)
    readonly Func<Action, Task> ui;
    readonly CpuSampler cpu = new();
    readonly CancellationTokenSource stop = new();
    readonly ResidueTracker residues = new();
    readonly MemoryTrendTracker trends = new();
    public ResourceHistory History { get; } = new();
    public CloseTracker Closer { get; }
    public AttentionQueue Attention { get; } = new();

    public IReadOnlyList<AttentionItem> AttentionItems =>
        Last == null ? [] : Attention.Collect(Last, HookFor, IdleFor, DateTime.UtcNow);

    public IReadOnlyList<LocalModelInfo> LoadedModels { get; private set; } = [];
    public MemoryTrend? TrendFor(string key) => trends.Analyze(key, DateTime.UtcNow);

    public Watcher(Func<Action, Task> invokeOnUi, Action<Action> postToUi)
    {
        ui = invokeOnUi;
        Closer = new CloseTracker(postToUi);
        peaks = [.. state.SessionPeaks];
    }
    SavedState state = SavedState.Load();
    // a copy for the scan thread: state.SessionPeaks itself changes on the UI thread
    volatile IReadOnlyList<long> peaks = [];
    DateTime lastSave = DateTime.MinValue;
    // LastActive: when CPU/service use was last seen. Since: start of the idle stretch, moved on by the time nobody
    // watched (the PC slept), so only watched time counts as idle.
    readonly Dictionary<string, (DateTime FirstSeen, DateTime? LastActive, DateTime Since, long Peak, AgentKind Kind)> activity = [];
    DateTime? lastTrack;

    public ScanResult? Last { get; private set; }
    public IReadOnlyList<ResidueCandidate> Residues { get; private set; } = [];
    public IReadOnlyDictionary<ProcId, HookState> HookStates { get; private set; } = new Dictionary<ProcId, HookState>();
    public IReadOnlyList<WslAgent> WslAgents { get; private set; } = [];
    readonly Gpu gpu = new();
    readonly KeepAwake awake = new();
    public IReadOnlyDictionary<int, (double Util, long Vram)> GpuByPid { get; private set; } = new Dictionary<int, (double, long)>();
    public bool Awake => awake.Held;

    /// The session's GPU use: busiest process engine % summed (capped at 100) and dedicated VRAM; null if unknown.
    public (double Util, long Vram)? GpuFor(SessionView s)
    {
        var hits = s.Processes.Where(p => GpuByPid.ContainsKey(p.Pid)).Select(p => GpuByPid[p.Pid]).ToList();
        return hits.Count == 0 ? null : (Math.Min(100, hits.Sum(h => h.Util)), hits.Sum(h => h.Vram));
    }
    DateTime lastWsl = DateTime.MinValue;
    DateTime lastModels = DateTime.MinValue;

    /// What Claude Code's hook last said about this session, if hooks are installed.
    /// A "Notification" stops counting as waiting once the session uses CPU again (the user answered); that saves
    /// a hook on every tool call.
    public HookState? HookFor(SessionView s)
    {
        var h = s.Processes.Select(p => HookStates.TryGetValue(p.Id, out var x) ? x : null).OfType<HookState>().MaxBy(x => x.AtUtc);
        if (h == null) return null;
        if (h.InputRequired && activity.TryGetValue(s.Key, out var a) && a.LastActive > h.AtUtc.AddSeconds(5))
            return h with { Event = "Resumed" };
        return h;
    }

    /// How many live sessions work in this session's folder (from hooks); 0 when unknown.
    public int SameProject(SessionView s) => HookFor(s)?.Cwd is { } cwd && Last != null
        ? Last.Sessions.Count(o => HookFor(o)?.Cwd is { } c && string.Equals(c.TrimEnd('\\', '/'), cwd.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        : 0;
    public string? Error { get; private set; }
    public DateTime? LastOkUtc { get; private set; }
    public Settings Settings { get; set; } = Settings.Load();

    /// Raised on the UI thread after every scan.
    public event Action? Changed;
    public event Action? AppearanceChanged;
    public event Action? SettingsChanged;
    /// Set by the front end: re-reads its theme colours for the appearance setting.
    public Action<string?>? ReloadTheme { get; set; }

    public void NotifySettingsChanged() => SettingsChanged?.Invoke();

    public void ApplyAppearance()
    {
        L.Configure(Settings.Language);
        ReloadTheme?.Invoke(Settings.Appearance);
        AppearanceChanged?.Invoke();
    }

    /// PRD 7.4 FR-R04: 2 s while the panel is open, 5 s otherwise.
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    readonly object waitLock = new();
    CancellationTokenSource? wait;
    bool again;

    public void Start() => Task.Run(Loop);

    public void Stop()
    {
        stop.Cancel();
        awake.Dispose();   // never leave a power request behind
        gpu.Dispose();
    }

    /// Ends the current wait: the next scan starts now (one loop, never a second one).
    public void ScanNow()
    {
        lock (waitLock)
        {
            again = true;   // asked during a scan: that one may have started too early to show the change
            wait?.Cancel();
        }
    }

    public bool StillIdle(ScanResult scan, AutoIdleCandidate item)
    {
        if (Error != null || DateTime.UtcNow - scan.AtUtc > TimeSpan.FromSeconds(15)) return false;
        return new AutoIdleTracker().SelectCandidates(scan, Settings, IdleFor, HookFor, GpuFor, DateTime.UtcNow)
            .Any(candidate => candidate.Session.Key == item.Session.Key);
    }

    // Called on the close worker. Re-sample CPU and hooks even when the countdown was accepted early.
    public (ActionResult Result, string Detail) CloseIdle(AutoIdleCandidate item)
    {
        var scan = Scanner.Run(Settings.Signatures(), cpuIntervalMs: 400);
        var session = scan.Sessions.FirstOrDefault(s => s.Key == item.Session.Key);
        var rootId = item.Session.Processes.FirstOrDefault(p => p.Pid == item.Session.RootPid)?.Id;
        var root = scan.All.FirstOrDefault(p => p.Id == rootId);
        var skipped = (ActionResult.Blocked, L.T("Artık uygun değil", "No longer eligible"));
        if (session == null || root == null || session.RootPid != root.Pid) return skipped;
        var hooks = Hooks.Read(scan.All);
        if (session.Processes.Any(p => hooks.TryGetValue(p.Id, out var h) &&
            (h.InputRequired || h.AtUtc > DateTime.UtcNow.AddMinutes(-AutoIdleTracker.Threshold(Settings, session.Agent))))) return skipped;
        bool eligible = false;
        var settings = Settings;
        ui(() => eligible = settings == Settings && StillIdle(scan, item) && Last != null && StillIdle(Last, item))
            .GetAwaiter().GetResult();
        if (!eligible) return skipped;
        var protect = settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = Actions.Plan(root, $"auto-idle: {session.Name}", session.Key, scan, DateTime.UtcNow, protect);
        if (plan.Blocked != null || settings != Settings) return skipped;
        return Actions.Execute(plan, false, () => scan, userProtected: protect);
    }

    public ScanResult ScanBlocking() => Scanner.Run(Settings.Signatures(), cpu: new CpuSampler(), sessionPeaks: peaks);

    /// The accepted countdown: gentle close only, audited, results in the panel banner. A session that ignores it
    /// twice is left alone and announced once through <paramref name="notify"/> (title, text; on the UI thread).
    public void RunAutoClose(IReadOnlyList<AutoIdleCandidate> items, AutoIdleTracker tracker, Action<string, string> notify)
    {
        if (items.Count == 0) return;
        var list = items.ToList();
        // Snooze first so a process that needs force-close does not re-trigger the countdown immediately.
        tracker.Snooze(list.Select(i => i.Session.Key), DateTime.UtcNow);
        var ignored = new List<SessionView>();
        var label = list.Count == 1 ? list[0].Session.Name : L.T($"{list.Count} boşta oturum", $"{list.Count} idle sessions");
        Closer.StartBulk("auto:idle", label, list.Count, progress =>
        {
            int ok = 0, failed = 0, skipped = 0;
            var why = new List<string>();
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i];
                progress(i, item.Session.Name);
                var (res, reason) = CloseIdle(item);
                if (res == ActionResult.Success) ok++;
                else if (res is ActionResult.Blocked or ActionResult.AlreadyExited) { skipped++; why.Add(reason); }
                else { failed++; why.Add(reason); }
                if (res == ActionResult.NeedsForce) ignored.Add(item.Session);
                progress(i + 1, item.Session.Name);
            }
            return (ok, failed, skipped, why);
        }, closed =>
        {
            ScanNow();
            _ = ui(() =>
            {
                var gaveUp = ignored.Where(s => tracker.Ignored(s.Key)).Select(s => $"{s.Name} (PID {s.RootPid})").ToList();
                if (gaveUp.Count > 0)
                    notify(L.T("Kapanmıyor, artık denenmeyecek", "Will not close, giving up"),
                        string.Join(", ", gaveUp) + L.T(". Panelden zorla kapatabilirsin.", ". You can force close it from the panel."));
                else if (closed > 0)
                    notify(L.T($"{closed} boşta oturum kapatıldı", $"{closed} idle session(s) closed"),
                        string.Join(", ", list.Take(3).Select(i => i.Session.Name)));
            });
        });
    }

    /// How long the session has used under 0.5 % CPU; null until it has been watched for a while.
    public TimeSpan? IdleFor(string key) =>
        // not seen active yet: say nothing for the first 2 minutes, then count from when we started watching
        activity.TryGetValue(key, out var a) && (a.LastActive >= a.FirstSeen || DateTime.UtcNow - a.FirstSeen > TimeSpan.FromMinutes(2))
            ? DateTime.UtcNow - a.Since
            : null;

    /// One failing handler must not stop the others, nor the scan loop.
    bool RaiseChanged()
    {
        var ok = true;
        foreach (Action handler in Changed?.GetInvocationList() ?? [])
        {
            try { handler(); }
            catch (Exception e) { ok = false; Log.ErrorOnce("ui", e); }
        }
        return ok;
    }

    async Task Loop()
    {
        var nextPrune = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            if (DateTime.UtcNow >= nextPrune)
            {
                nextPrune = DateTime.UtcNow.AddDays(1);
                try { Audit.Prune(DateTime.UtcNow); }
                catch (Exception e) { Log.Error("audit", e); }   // locked or unreadable: try again tomorrow, keep scanning
            }
            lock (waitLock) again = false;
            ScanResult? result = null;
            IReadOnlyList<ResidueCandidate>? found = null;
            Dictionary<ProcId, HookState>? hooks = null;
            Dictionary<int, (double, long)>? gpuNow = null;
            IReadOnlyList<WslAgent>? wsl = null;
            IReadOnlyList<LocalModelInfo>? models = null;
            string? error = null;
            try
            {
                result = Scanner.Run(Settings.Signatures(), cpu: cpu, sessionPeaks: peaks);
                found = residues.Update(result, DateTime.UtcNow, Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase));
                hooks = Hooks.Read(result.All);
                gpuNow = gpu.Sample();
                var hasModelServer = result.Sessions.Any(s => s.Agent is "ollama" or "lmstudio");
                if (hasModelServer && DateTime.UtcNow - lastModels > TimeSpan.FromSeconds(10))
                {
                    lastModels = DateTime.UtcNow;
                    models = LocalModels.Query(result);
                }
                else if (!hasModelServer) models = [];
                if (Settings.Wsl && DateTime.UtcNow - lastWsl > TimeSpan.FromSeconds(30))
                {
                    lastWsl = DateTime.UtcNow;
                    wsl = Wsl.Scan();
                }
                else if (!Settings.Wsl) wsl = [];
            }
            catch (Exception e)
            {
                error = e.Message;
                Log.ErrorOnce("scan", e);
            }
            var painted = false;
            void Show()
            {
                if (result != null)
                {
                    GpuByPid = gpuNow ?? GpuByPid;
                    History.Record(result);
                    Track(result);
                    Last = result;
                    Residues = found ?? [];
                    HookStates = hooks ?? HookStates;
                    WslAgents = wsl ?? WslAgents;
                    LoadedModels = models ?? LoadedModels;
                    var anyWorking = result.Sessions.Any(s => s.Kind == AgentKind.Agent && PanelRows.State(s, IdleFor(s.Key), HookFor(s)) == SessionState.Working);
                    awake.Set(Settings.KeepAwake && anyWorking);
                    LastOkUtc = result.AtUtc;
                }
                Error = error;
                painted = RaiseChanged();
            }
            try { await ui(Show); }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested) break;
                Error = e.Message;
                Log.ErrorOnce("ui", e);
            }
            if (error == null && painted) Log.Recovered();
            using var next = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            lock (waitLock)
            {
                wait = next;
                if (again) next.Cancel();
            }
            try { await Task.Delay(Interval, next.Token); }
            catch (OperationCanceledException) { }
            finally { lock (waitLock) if (wait == next) wait = null; }
        }
    }

    internal void Track(ScanResult scan, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        // scans run every 5 s at most: a long gap means the PC slept, and that is not idle time
        var unwatched = lastTrack is { } before && now - before > TimeSpan.FromMinutes(1) ? now - before : TimeSpan.Zero;
        lastTrack = now;
        var live = scan.Sessions.ToDictionary(s => s.Key);
        foreach (var s in live.Values)
        {
            if (!activity.TryGetValue(s.Key, out var a))
            {
                // a session known from before a quick restart keeps its idle time
                var since = state.ResumeIdle(s.Key, now) ?? now;
                a = (since, state.LastActive?.TryGetValue(s.Key, out var saved) == true && saved <= now ? saved : null, since, 0L, s.Kind);
            }
            a.Since += unwatched;
            var active = s.Cpu > ActiveCpu || (s.Kind == AgentKind.Service && AutoIdleTracker.IsServiceBusy(s, scan, GpuFor(s)));
            if (active) a.LastActive = a.Since = now;   // unknown CPU (first sample) is not activity
            a.Peak = Math.Max(a.Peak, s.PrivateBytes);
            activity[s.Key] = a;
            trends.Record(s.Key, s.PrivateBytes, now);
        }
        foreach (var gone in activity.Keys.Where(k => !live.ContainsKey(k)).ToList())
        {
            // only agent sessions watched for a while say something about a typical session
            if (activity[gone].Kind == AgentKind.Agent && now - activity[gone].FirstSeen > TimeSpan.FromMinutes(2))
            {
                state.Add(activity[gone].Peak);
                peaks = [.. state.SessionPeaks];
            }
            activity.Remove(gone);
        }
        trends.Prune(live.Keys.ToHashSet());
        Attention.Prune(scan);
        if (now - lastSave > TimeSpan.FromMinutes(1))
        {
            lastSave = now;
            state = state with
            {
                LastActive = activity.Where(kv => kv.Value.LastActive != null).ToDictionary(kv => kv.Key, kv => kv.Value.LastActive!.Value),
                IdleSince = activity.ToDictionary(kv => kv.Key, kv => kv.Value.Since),
                SavedUtc = now,
            };
            state.Save();
        }
    }
}
