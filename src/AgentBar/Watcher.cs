using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace AgentBar;

/// settings.json: what the user changed. Hard guards are not here: they cannot be relaxed.
public sealed record Settings(List<string> ProtectedImages, bool Notifications)
{
    static string FilePath => Path.Combine(AppData.Dir, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? Default; }
        catch (Exception) { return Default; }
    }

    public static readonly Settings Default = new([], true);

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
    SavedState state = SavedState.Load();
    DateTime lastSave = DateTime.MinValue;
    readonly Dictionary<string, (DateTime FirstSeen, DateTime LastActive, long Peak)> activity = [];
    readonly DateTime startedUtc = DateTime.UtcNow;

    public ScanResult? Last { get; private set; }
    public IReadOnlyList<ResidueCandidate> Residues { get; private set; } = [];
    public string? Error { get; private set; }
    public DateTime? LastOkUtc { get; private set; }
    public Settings Settings { get; set; } = Settings.Load();

    /// Raised on the UI thread after every scan.
    public event Action? Changed;

    /// PRD 7.4 FR-R04: 2 s while the panel is open, 5 s otherwise.
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    CancellationTokenSource wait = new();

    public void Start() => Task.Run(Loop);

    public void Stop() => stop.Cancel();

    /// Ends the current wait: the next scan starts now (one loop, never a second one).
    public void ScanNow() => wait.Cancel();

    /// A fresh scan on the calling thread, for re-checking right before an action.
    public ScanResult ScanBlocking() => Scanner.Run(cpu: new CpuSampler(), sessionPeaks: state.SessionPeaks);

    /// How long the session has used under 0.5 % CPU; null until it has been watched for a while.
    public TimeSpan? IdleFor(string key) =>
        activity.TryGetValue(key, out var a) && (DateTime.UtcNow - startedUtc > TimeSpan.FromMinutes(1) || a.FirstSeen < startedUtc)
            ? DateTime.UtcNow - a.LastActive
            : null;

    async Task Loop()
    {
        Audit.Prune(DateTime.UtcNow);
        while (!stop.IsCancellationRequested)
        {
            ScanResult? result = null;
            IReadOnlyList<ResidueCandidate>? found = null;
            string? error = null;
            try
            {
                result = Scanner.Run(cpu: cpu, sessionPeaks: state.SessionPeaks);
                found = residues.Update(result, DateTime.UtcNow, Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            await ui.InvokeAsync(() =>
            {
                if (result != null)
                {
                    Track(result);
                    Last = result;
                    Residues = found ?? [];
                    LastOkUtc = result.AtUtc;
                }
                Error = error;
                Changed?.Invoke();
            });
            wait = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            try { await Task.Delay(Interval, wait.Token); } catch (OperationCanceledException) { }
        }
    }

    void Track(ScanResult scan)
    {
        var now = DateTime.UtcNow;
        var live = scan.Sessions.Where(s => s.Kind == AgentKind.Agent).ToDictionary(s => s.Key);
        foreach (var s in live.Values)
        {
            // a session known from before a restart keeps its last-active time (FirstSeen marks it as restored)
            var a = activity.TryGetValue(s.Key, out var x) ? x
                : state.LastActive?.TryGetValue(s.Key, out var saved) == true && saved <= now ? (FirstSeen: startedUtc.AddTicks(-1), LastActive: saved, Peak: 0L)
                : (FirstSeen: now, LastActive: now, Peak: 0L);
            if (s.Cpu is null or > ActiveCpu) a.LastActive = now;
            a.Peak = Math.Max(a.Peak, s.PrivateBytes);
            activity[s.Key] = a;
        }
        foreach (var gone in activity.Keys.Where(k => !live.ContainsKey(k)).ToList())
        {
            // only sessions watched for a while say something about a typical session
            if (now - activity[gone].FirstSeen > TimeSpan.FromMinutes(2)) state.Add(activity[gone].Peak);
            activity.Remove(gone);
        }
        if (now - lastSave > TimeSpan.FromMinutes(1))
        {
            lastSave = now;
            state = state with { LastActive = activity.ToDictionary(kv => kv.Key, kv => kv.Value.LastActive) };
            state.Save();
        }
    }
}
