namespace AgentBar;

/// One session eligible for countdown-based automatic gentle close after being idle.
public sealed record AutoIdleCandidate(SessionView Session, TimeSpan IdleFor);

/// Deterministic selection and snooze tracking for countdown-based auto-close of idle agents/services.
/// Never bypasses hard guards; never touches sessions waiting for user input, exempt entries, or busy services.
public sealed class AutoIdleTracker
{
    public static readonly TimeSpan SnoozeDuration = TimeSpan.FromMinutes(30);

    /// Gentle closes a session may ignore before it is left alone until it exits.
    public const int MaxTries = 2;

    readonly Dictionary<string, DateTime> snoozedUntil = [];
    readonly Dictionary<string, int> ignored = [];

    /// Counts a gentle close the session ignored; true once it will not be offered again.
    public bool Ignored(string sessionKey) => (ignored[sessionKey] = ignored.GetValueOrDefault(sessionKey) + 1) >= MaxTries;

    /// Marks the given session keys as snoozed (e.g. user clicked Cancel) so they are not offered again soon.
    public void Snooze(IEnumerable<string> sessionKeys, DateTime nowUtc, TimeSpan? duration = null)
    {
        var until = nowUtc + (duration ?? SnoozeDuration);
        foreach (var key in sessionKeys) snoozedUntil[key] = until;
    }

    /// True if the session matches the user's exempt list (by agent name, session name, agent id, or process image)
    /// or ProtectedImages.
    public static bool IsExempt(SessionView s, Settings settings)
    {
        var exempt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (settings.AutoCloseExempt != null) exempt.UnionWith(settings.AutoCloseExempt);
        if (settings.ProtectedImages != null) exempt.UnionWith(settings.ProtectedImages);
        if (exempt.Count == 0) return false;

        if (exempt.Contains(s.Name) || exempt.Contains(s.Agent)) return true;
        return s.Processes.Any(p => exempt.Contains(p.Image) || exempt.Contains(Path.GetFileNameWithoutExtension(p.Image)));
    }

    /// True if a service has established TCP connections (not only between its own processes) or measurable GPU utilization.
    /// Desktop AI chat apps keep background HTTPS connections open while idle, so only GPU marks them busy.
    public static bool IsServiceBusy(SessionView s, ScanResult scan, (double Util, long Vram)? gpu)
    {
        if (gpu is { Util: > 1.0 }) return true;
        if (s.Agent is "claude-desktop" or "chatgpt-desktop") return false;
        var pids = s.Processes.Select(p => p.Pid).ToHashSet();
        var open = scan.Endpoints.Where(e => e.State == TcpState.Established && pids.Contains(e.Pid)).ToList();
        var own = open.Select(e => e.LocalPort).ToHashSet();
        return open.Any(e => !(e.Remote is { } r && System.Net.IPAddress.IsLoopback(r) && own.Contains(e.RemotePort)));
    }

    public static int Threshold(Settings settings, string agent) =>
        Math.Clamp(settings.IdleMinutesByAgent?.GetValueOrDefault(agent, settings.AutoCloseIdleMinutes)
            ?? settings.AutoCloseIdleMinutes, 5, 1440);

    /// Selects idle sessions eligible for a countdown close prompt.
    public List<AutoIdleCandidate> SelectCandidates(
        ScanResult scan,
        Settings settings,
        Func<string, TimeSpan?> idleFor,
        Func<SessionView, HookState?> hookFor,
        Func<SessionView, (double Util, long Vram)?> gpuFor,
        DateTime nowUtc)
    {
        if (!settings.AutoCloseIdle) return [];
        var result = new List<AutoIdleCandidate>();

        foreach (var k in snoozedUntil.Where(kv => kv.Value <= nowUtc).Select(kv => kv.Key).ToList())
            snoozedUntil.Remove(k);
        foreach (var k in ignored.Keys.Where(k => scan.Sessions.All(s => s.Key != k)).ToList())
            ignored.Remove(k);

        foreach (var s in scan.Sessions)
        {
            if (s.Kind == AgentKind.Service && !settings.AutoCloseServices) continue;
            if (s.OwnedServer) continue;   // it serves a live session and closes with it
            if (snoozedUntil.ContainsKey(s.Key) || ignored.GetValueOrDefault(s.Key) >= MaxTries) continue;
            if (IsExempt(s, settings) || s.Cpu is null or > 0.5 || gpuFor(s) is { Util: > 1 }) continue;
            var threshold = TimeSpan.FromMinutes(Threshold(settings, s.Agent));
            if (hookFor(s)?.InputRequired == true) continue;
            if (s.Kind == AgentKind.Service && IsServiceBusy(s, scan, gpuFor(s))) continue;

            var idle = idleFor(s.Key);
            if (idle == null || idle.Value < threshold) continue;

            result.Add(new AutoIdleCandidate(s, idle.Value));
        }
        return result;
    }
}
