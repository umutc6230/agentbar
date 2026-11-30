namespace AgentBar;

/// Text and ordering for the panel, kept out of WPF so it can be tested.
public enum Severity { Info, Warn, Danger }

public enum SessionState { Watching, Working, Idle }

public static class PanelRows
{
    public static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan BulkIdleAfter = TimeSpan.FromMinutes(30);

    /// Working: used CPU in the last 2 minutes. Idle: none for 5+ minutes. Watching: not enough history yet.
    public static SessionState State(SessionView s, TimeSpan? idle) =>
        s.Cpu > 2 || idle < TimeSpan.FromMinutes(2) ? SessionState.Working
        : idle is { } i && i >= IdleAfter ? SessionState.Idle
        : SessionState.Watching;

    public static (string Text, Severity Sev) StateChip(SessionView s, TimeSpan? idle) => State(s, idle) switch
    {
        SessionState.Working => (L.T("● Çalışıyor", "● Working"), Severity.Danger),
        SessionState.Idle => (L.T($"○ Boşta · {Age(idle!.Value)}", $"○ Idle · {Age(idle!.Value)}"), Severity.Info),
        _ => (L.T("İzleniyor...", "Watching..."), Severity.Info),
    };

    /// Sessions the bulk close offers: idle for 30+ minutes, agents only (never services).
    public static List<SessionView> BulkIdle(ScanResult scan, Func<string, TimeSpan?> idleFor) =>
        scan.Sessions.Where(s => s.Kind == AgentKind.Agent && idleFor(s.Key) is { } i && i >= BulkIdleAfter && State(s, i) == SessionState.Idle)
            .OrderByDescending(s => idleFor(s.Key)).ToList();

    /// Risk tags for one live session, worst first, so the user can judge before closing it.
    public static List<(string Text, Severity Sev)> Tags(SessionView s, TimeSpan? idle)
    {
        var tags = new List<(string, Severity)>();
        var busy = State(s, idle) == SessionState.Working;
        tags.Add(StateChip(s, idle));
        if (busy) tags.Add((L.T("Kaydedilmemiş iş olabilir", "May have unsaved work"), Severity.Danger));
        if (s.Ports.Any(p => p.Class != AddressClass.Loopback)) tags.Add((L.T("Ağa açık port", "Port open to the network"), Severity.Warn));
        if (s.Processes.Any(p => p.Shared)) tags.Add((L.T("Paylaşılan süreç", "Shared process"), Severity.Warn));
        if (s.PrivateBytes >= 3L << 29) tags.Add((L.T("Yüksek RAM", "High memory"), Severity.Warn));
        if (s.ImageOnly) tags.Add((L.T("Zayıf kanıt", "Weak evidence"), Severity.Warn));
        foreach (var p in s.Ports.Where(p => p.Proto == "tcp" && p.Class == AddressClass.Loopback).Take(3))
            tags.Add(($":{p.Port}", Severity.Info));
        return tags;
    }

    /// The session's processes depth first from its root, each with its depth (root = 0). Processes whose
    /// parent is not in the session (extra roots of a grouped session) start at depth 0 after the root's tree.
    public static List<(ProcessView Proc, int Depth)> Tree(IReadOnlyList<ProcessView> procs)
    {
        var pids = procs.Select(p => p.Pid).ToHashSet();
        var children = procs.Where(p => pids.Contains(p.ParentPid) && p.ParentPid != p.Pid)
            .GroupBy(p => p.ParentPid).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Pid).ToList());
        var tops = procs.Where(p => !pids.Contains(p.ParentPid) || p.ParentPid == p.Pid).ToList();
        if (procs.Count > 0 && tops.Remove(procs[0])) tops.Insert(0, procs[0]);   // the root first

        var rows = new List<(ProcessView, int)>();
        var seen = new HashSet<int>();
        void Walk(ProcessView p, int depth)
        {
            if (!seen.Add(p.Pid)) return;
            rows.Add((p, depth));
            foreach (var c in children.GetValueOrDefault(p.Pid) ?? []) Walk(c, depth + 1);
        }
        foreach (var t in tops) Walk(t, 0);
        return rows;
    }

    /// 42 sn, 7 dk, 3 sa, 2 gün (or English).
    public static string Age(TimeSpan t) => t.TotalSeconds < 60 ? L.T($"{(int)t.TotalSeconds} sn", $"{(int)t.TotalSeconds}s")
        : t.TotalMinutes < 60 ? L.T($"{(int)t.TotalMinutes} dk", $"{(int)t.TotalMinutes} min")
        : t.TotalHours < 24 ? L.T($"{(int)t.TotalHours} sa", $"{(int)t.TotalHours} h")
        : L.T($"{(int)t.TotalDays} gün", $"{(int)t.TotalDays} d");

    /// "%12", or "-" when not measured yet: unknown is never shown as 0.
    public static string Cpu(double? pct) => pct is { } p ? $"%{p:F0}" : "-";

    /// 8.2 GB with a dot, as on the strip.
    public static string Gb(long bytes) => $"{bytes / (double)(1L << 30):F1}".Replace(",", ".") + " GB";
}
