using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace AgentBar;

/// settings.json: what the user changed. Hard guards are not here: they cannot be relaxed.
/// <param name="CustomAgents">The user's own agents as "image.exe=Name" (matched by file name only).</param>
/// <param name="Wsl">Look inside running WSL distributions (off by default; starts no distribution).</param>
/// <param name="KeepAwake">Keep the PC from sleeping while an agent works (off by default).</param>
public sealed record Settings(List<string> ProtectedImages, bool Notifications, List<string>? CustomAgents = null, bool Wsl = false, bool KeepAwake = false,
    List<string>? TempFolders = null, bool AllMonitors = false, string? AiModel = null, string? Language = null, string? Appearance = null,
    bool AutoCloseIdle = false, bool AutoCloseServices = false, int AutoCloseIdleMinutes = 45, int AutoCloseCountdownSeconds = 60, List<string>? AutoCloseExempt = null)
{
    static string FilePath => Path.Combine(AppData.Dir, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? Default; }
        catch (Exception) { return Default; }
    }

    public static readonly Settings Default = new([], true);

    /// Built-in signatures plus the user's own "image.exe=Name" rules (never able to override a built-in).
    public IReadOnlyList<Signature> Signatures()
    {
        var custom = (CustomAgents ?? []).Select(r => r.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(p => p.Length == 2 && p[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && p[1].Length > 0)
            .Select(p => new Signature("custom:" + p[0].ToLowerInvariant(), p[1], AgentKind.Agent, [p[0]]));
        return [.. Agents.Builtin, .. custom];
    }

    public void Save() => AppData.WriteAtomic(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

/// state.json: peak memory of finished agent sessions (capacity estimate, PRD 7.4) and when each live
/// session last used CPU, so idle times survive a restart. Keys are agent:pid:creation-time, so a reused PID
/// never inherits an old entry.
public sealed record SavedState(List<long> SessionPeaks, Dictionary<string, DateTime>? LastActive = null)
{
    const int Keep = 50;
    static string FilePath => Path.Combine(AppData.Dir, "state.json");

    public static SavedState Load()
    {
        try { return JsonSerializer.Deserialize<SavedState>(File.ReadAllText(FilePath)) ?? new([]); }
        catch (Exception) { return new([]); }
    }

    public void Add(long peak)
    {
        SessionPeaks.Add(peak);
        if (SessionPeaks.Count > Keep) SessionPeaks.RemoveRange(0, SessionPeaks.Count - Keep);
        Save();
    }

    public void Save()
    {
        try { AppData.WriteAtomic(FilePath, JsonSerializer.Serialize(this)); } catch (Exception) { }
    }
}

/// Scans in the background and hands each result to the UI thread. A failed scan keeps the last good result
/// and reports why, so the strip can show it is degraded instead of going blank.
public sealed class Watcher
{
    const double ActiveCpu = 0.5;

    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly CpuSampler cpu = new();
    readonly CancellationTokenSource stop = new();
    readonly ResidueTracker residues = new();
    public CloseTracker Closer { get; }

    public Watcher()
    {
        Closer = new CloseTracker(action => _ = ui.BeginInvoke(action));
    }
    SavedState state = SavedState.Load();
    DateTime lastSave = DateTime.MinValue;
    // LastActive: when CPU/service use was last seen; null = not seen active since AgentBar started watching it
    readonly Dictionary<string, (DateTime FirstSeen, DateTime? LastActive, long Peak, AgentKind Kind)> activity = [];
    readonly DateTime startedUtc = DateTime.UtcNow;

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
    internal event Action? AppearanceChanged;

    internal void ApplyAppearance()
    {
        L.Configure(Settings.Language);
        Theme.Reload(Settings.Appearance);
        AppearanceChanged?.Invoke();
    }

    /// PRD 7.4 FR-R04: 2 s while the panel is open, 5 s otherwise.
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    readonly object waitLock = new();
    CancellationTokenSource? wait;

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
        lock (waitLock) wait?.Cancel();
    }

    /// A fresh scan on the calling thread, for re-checking right before an action.
    public ScanResult ScanBlocking() => Scanner.Run(Settings.Signatures(), cpu: new CpuSampler(), sessionPeaks: state.SessionPeaks);

    /// How long the session has used under 0.5 % CPU; null until it has been watched for a while.
    public TimeSpan? IdleFor(string key) =>
        // never seen active: say nothing for the first 2 minutes, then count from when we started watching
        activity.TryGetValue(key, out var a) && (a.LastActive != null || DateTime.UtcNow - a.FirstSeen > TimeSpan.FromMinutes(2))
            ? DateTime.UtcNow - (a.LastActive ?? a.FirstSeen)
            : null;

    async Task Loop()
    {
        Audit.Prune(DateTime.UtcNow);
        while (!stop.IsCancellationRequested)
        {
            ScanResult? result = null;
            IReadOnlyList<ResidueCandidate>? found = null;
            Dictionary<ProcId, HookState>? hooks = null;
            Dictionary<int, (double, long)>? gpuNow = null;
            IReadOnlyList<WslAgent>? wsl = null;
            string? error = null;
            try
            {
                result = Scanner.Run(Settings.Signatures(), cpu: cpu, sessionPeaks: state.SessionPeaks);
                found = residues.Update(result, DateTime.UtcNow, Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase));
                hooks = Hooks.Read(result.All);
                gpuNow = gpu.Sample();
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
            }
            await ui.InvokeAsync(() =>
            {
                if (result != null)
                {
                    GpuByPid = gpuNow ?? GpuByPid;
                    Track(result);
                    Last = result;
                    Residues = found ?? [];
                    HookStates = hooks ?? HookStates;
                    WslAgents = wsl ?? WslAgents;
                    var anyWorking = result.Sessions.Any(s => s.Kind == AgentKind.Agent && PanelRows.State(s, IdleFor(s.Key), HookFor(s)) == SessionState.Working);
                    awake.Set(Settings.KeepAwake && anyWorking);
                    LastOkUtc = result.AtUtc;
                }
                Error = error;
                Changed?.Invoke();
            });
            using var next = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            lock (waitLock) wait = next;
            try { await Task.Delay(Interval, next.Token); }
            catch (OperationCanceledException) { }
            finally { lock (waitLock) if (wait == next) wait = null; }
        }
    }

    void Track(ScanResult scan)
    {
        var now = DateTime.UtcNow;
        var live = scan.Sessions.ToDictionary(s => s.Key);
        foreach (var s in live.Values)
        {
            // a session known from before a restart keeps its last-active time (FirstSeen marks it as restored)
            var a = activity.TryGetValue(s.Key, out var x) ? x
                : state.LastActive?.TryGetValue(s.Key, out var saved) == true && saved <= now ? (FirstSeen: startedUtc.AddTicks(-1), LastActive: (DateTime?)saved, Peak: 0L, Kind: s.Kind)
                : (FirstSeen: now, LastActive: (DateTime?)null, Peak: 0L, Kind: s.Kind);
            var active = s.Cpu > ActiveCpu || (s.Kind == AgentKind.Service && AutoIdleTracker.IsServiceBusy(s, scan, GpuFor(s)));
            if (active) a.LastActive = now;   // unknown CPU (first sample) is not activity
            a.Peak = Math.Max(a.Peak, s.PrivateBytes);
            activity[s.Key] = a;
        }
        foreach (var gone in activity.Keys.Where(k => !live.ContainsKey(k)).ToList())
        {
            // only agent sessions watched for a while say something about a typical session
            if (activity[gone].Kind == AgentKind.Agent && now - activity[gone].FirstSeen > TimeSpan.FromMinutes(2))
                state.Add(activity[gone].Peak);
            activity.Remove(gone);
        }
        if (now - lastSave > TimeSpan.FromMinutes(1))
        {
            lastSave = now;
            state = state with { LastActive = activity.Where(kv => kv.Value.LastActive != null).ToDictionary(kv => kv.Key, kv => kv.Value.LastActive!.Value) };
            state.Save();
        }
    }
}
