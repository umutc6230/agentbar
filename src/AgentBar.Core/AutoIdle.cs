namespace AgentBar;

/// One session eligible for countdown-based automatic gentle close after being idle.
public sealed record AutoIdleCandidate(SessionView Session, TimeSpan IdleFor);

/// Deterministic selection and snooze tracking for countdown-based auto-close of idle agents/services.
/// Never bypasses hard guards; never touches sessions waiting for user input, exempt entries, or busy services.
public sealed class AutoIdleTracker
{
    public static readonly TimeSpan SnoozeDuration = TimeSpan.FromMinutes(30);

    readonly Dictionary<string, DateTime> snoozedUntil = [];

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
        return s.Processes.Any(p => exempt.Contains(p.Image));
    }

    /// True if a service has active non-listener TCP connections or measurable GPU utilization.
    /// Desktop AI chat apps keep background HTTPS connections open while idle, so only GPU marks them busy.
    public static bool IsServiceBusy(SessionView s, ScanResult scan, (double Util, long Vram)? gpu)
    {
        if (gpu is { Util: > 1.0 }) return true;
        if (s.Agent is "claude-desktop" or "chatgpt-desktop") return false;
        var pids = s.Processes.Select(p => p.Pid).ToHashSet();
        return scan.Endpoints.Any(e => !e.IsListener && e.Proto == Proto.Tcp && pids.Contains(e.Pid));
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

        foreach (var s in scan.Sessions)
        {
            if (s.Kind == AgentKind.Service && !settings.AutoCloseServices) continue;
            if (snoozedUntil.ContainsKey(s.Key)) continue;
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
