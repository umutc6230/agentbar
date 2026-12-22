namespace AgentBar;

/// Text and ordering for the panel, kept out of WPF so it can be tested.
public enum Severity { Info, Warn, Danger }

public enum SessionState { Watching, Working, Idle, Waiting }

/// Processes grouped by executable image for the "RAM loads" view, ordered by total private memory.
public sealed record MemoryGroup(
    string Image,
    long PrivateBytes,
    long WorkingSet,
    double ShareOfPhysical,
    IReadOnlyList<ProcInfo> Processes,
    IReadOnlyList<ProcInfo> Closable,
    string? OwnerLabel,
    AgentKind? OwnerKind,
    string? OwnerSessionKey)
{
    public bool Protected => Closable.Count == 0;
}

public static class PanelRows
{
    public static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan BulkIdleAfter = TimeSpan.FromMinutes(30);

    /// Working: used CPU in the last 2 minutes. Idle: none for 5+ minutes. Watching: not enough history yet.
    /// Waiting: Claude Code's hook says it waits for the user (a permission or input prompt).
    public static SessionState State(SessionView s, TimeSpan? idle, HookState? hook = null) =>
        hook?.InputRequired == true ? SessionState.Waiting
        : s.Cpu > 2 || idle < TimeSpan.FromMinutes(2) ? SessionState.Working
        : idle is { } i && i >= IdleAfter ? SessionState.Idle
        : SessionState.Watching;

    /// Service state: also considers active TCP connections and GPU utilization so a busy model server is never marked idle.
    public static SessionState ServiceState(SessionView s, ScanResult scan, TimeSpan? idle, (double Util, long Vram)? gpu = null) =>
        AutoIdleTracker.IsServiceBusy(s, scan, gpu) || s.Cpu > 2 || idle < TimeSpan.FromMinutes(2) ? SessionState.Working
        : idle is { } i && i >= IdleAfter ? SessionState.Idle
        : SessionState.Watching;

    /// Idle services eligible for manual bulk close: idle 5+ min, not busy (no active TCP/GPU), not a live session's MCP server.
    public static List<SessionView> IdleServices(ScanResult scan, Func<string, TimeSpan?> idleFor, Func<SessionView, (double Util, long Vram)?> gpuFor) =>
        scan.Sessions.Where(s => s.Kind == AgentKind.Service && !s.OwnedServer && ServiceState(s, scan, idleFor(s.Key), gpuFor(s)) == SessionState.Idle)
            .OrderByDescending(s => idleFor(s.Key) ?? TimeSpan.Zero)
            .ThenByDescending(s => s.PrivateBytes)
            .ToList();

    /// Listening TCP ports grouped by owning session; network-exposed sessions come first, then by port count.
    public static List<(SessionView Session, List<PortView> Ports)> GroupedTcpPorts(ScanResult scan) =>
        scan.Sessions
            .Select(s => (Session: s, Ports: s.Ports.Where(p => p.Proto == "tcp").OrderBy(p => p.Class == AddressClass.Loopback ? 1 : 0).ThenBy(p => p.Port).ToList()))
            .Where(x => x.Ports.Count > 0)
            .OrderByDescending(x => x.Ports.Any(p => p.Class != AddressClass.Loopback))
            .ThenByDescending(x => x.Ports.Count)
            .ThenBy(x => x.Session.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static (string Text, Severity Sev) StateChip(SessionView s, TimeSpan? idle, HookState? hook = null) => State(s, idle, hook) switch
    {
        SessionState.Waiting => (L.T("⏳ Onay bekliyor", "⏳ Waiting for you"), Severity.Danger),
        SessionState.Working => (L.T("● Çalışıyor", "● Working"), Severity.Danger),
        SessionState.Idle => (L.T($"○ Boşta · {Age(idle!.Value)}", $"○ Idle · {Age(idle!.Value)}"), Severity.Info),
        _ => (L.T("İzleniyor...", "Watching..."), Severity.Info),
    };

    public static bool PreSelected(TimeSpan? idle) => idle >= BulkIdleAfter;

    /// Sessions the bulk close lists: idle (5+ min) agents, never services or sessions waiting for the user.
    /// Those idle for 30+ minutes come pre-selected; see <see cref="PreSelected"/>.
    public static List<SessionView> BulkIdle(ScanResult scan, Func<string, TimeSpan?> idleFor, Func<SessionView, HookState?>? hook = null) =>
        scan.Sessions.Where(s => s.Kind == AgentKind.Agent && idleFor(s.Key) is { } i && State(s, i) == SessionState.Idle
                && hook?.Invoke(s)?.InputRequired != true)
            .OrderByDescending(s => idleFor(s.Key)).ToList();

    /// Estimated private RAM freed if these sessions close (each shared process counted once).
    public static long ReclaimableBytes(IEnumerable<SessionView> sessions)
    {
        var seen = new HashSet<ProcId>();
        long sum = 0;
        foreach (var s in sessions)
        {
            if (s.Processes.Count == 0)
            {
                sum += Math.Max(0, s.PrivateBytes);
                continue;
            }
            foreach (var p in s.Processes)
                if (seen.Add(p.Id))
                    sum += Math.Max(0, p.PrivateBytes);
        }
        return sum;
    }

    /// Concise estimate of RAM that will be reclaimed, with system RAM percentage when >= 1%.
    public static string ReclaimRamLabel(long bytes, long totalPhysical = 0)
    {
        var safe = Math.Max(0, bytes);
        var size = L.Bytes(safe);
        var pct = totalPhysical > 0 ? (int)Math.Round(100.0 * safe / totalPhysical) : 0;
        return pct >= 1
            ? L.T($"~{size} RAM kazanılır (%{pct})", $"~{size} RAM to free ({pct}%)")
            : L.T($"~{size} RAM kazanılır", $"~{size} RAM to free");
    }

    /// Risk tags for one live session, worst first, so the user can judge before closing it.
    public static List<(string Text, Severity Sev)> Tags(SessionView s, TimeSpan? idle, HookState? hook = null, int sameProject = 0,
        (double Util, long Vram)? gpu = null, MemoryTrend? trend = null)
    {
        var tags = new List<(string, Severity)>();
        var state = State(s, idle, hook);
        tags.Add(StateChip(s, idle, hook));
        if (state is SessionState.Working or SessionState.Waiting) tags.Add((L.T("Kaydedilmemiş iş olabilir", "May have unsaved work"), Severity.Danger));
        if (sameProject > 1) tags.Add((L.T($"Aynı projede {sameProject} oturum", $"{sameProject} sessions in one project"), Severity.Warn));
        if (trend is { Growing: true })
            tags.Add(($"↗ +{L.Bytes(trend.DeltaBytes)} / {Age(trend.Window)}", Severity.Warn));
        if (s.Ports.Any(p => p.Class != AddressClass.Loopback)) tags.Add((L.T("Ağa açık port", "Port open to the network"), Severity.Warn));
        if (s.Processes.Any(p => p.Shared)) tags.Add((L.T("Paylaşılan süreç", "Shared process"), Severity.Warn));
        if (s.Processes.Any(p => p.Elevated)) tags.Add((L.T("Yönetici yetkili süreç", "Process running as administrator"), Severity.Warn));
        if (s.Processes.Any(p => p.Encoded)) tags.Add((L.T("Kodlanmış PowerShell komutu", "Encoded PowerShell command"), Severity.Warn));
        if (s.PrivateBytes >= 3L << 29) tags.Add((L.T("Yüksek RAM", "High memory"), Severity.Warn));
        if (s.ImageOnly) tags.Add((L.T("Zayıf kanıt", "Weak evidence"), Severity.Warn));
        foreach (var p in s.Ports.Where(p => p.Proto == "tcp" && p.Class == AddressClass.Loopback).Take(3))
            tags.Add(($":{p.Port}", Severity.Info));
        if (gpu is { } g && (g.Util >= 1 || g.Vram >= 256L << 20))
            tags.Add(($"GPU %{g.Util:F0}" + (g.Vram > 0 ? $" · VRAM {L.Bytes(g.Vram)}" : ""), g.Util >= 50 ? Severity.Warn : Severity.Info));
        if (hook?.Project is { } project) tags.Add(("📁 " + project, Severity.Info));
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

    /// Top memory-consuming applications grouped by image name, ordered by total private bytes descending.
    public static List<MemoryGroup> MemoryHogs(ScanResult scan, ISet<string>? userProtected = null, int maxGroups = 30)
    {
        var totalPhys = Math.Max(1L, scan.System.TotalPhysical);
        var ownerByPid = new Dictionary<ProcId, SessionView>();
        foreach (var s in scan.Sessions)
            foreach (var pv in s.Processes)
                ownerByPid.TryAdd(pv.Id, s);

        return scan.All
            .Where(p => p.Pid != 0 && p.PrivateBytes >= (1L << 20))
            .GroupBy(p => p.Image, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var procs = g.OrderByDescending(p => p.PrivateBytes).ToList();
                var sessions = procs.Select(p => ownerByPid.TryGetValue(p.Id, out var s) ? s : null)
                    .OfType<SessionView>().DistinctBy(s => s.Key).ToList();
                var primarySession = sessions.FirstOrDefault();
                var serviceChosen = sessions.Any(s => s.Kind == AgentKind.Service);
                var closable = procs.Where(p => !Guard.AlwaysProtected(p, userProtected, serviceChosen)).ToList();
                var priv = procs.Sum(p => p.PrivateBytes);
                var ws = procs.Sum(p => p.WorkingSet);
                var ownerLabel = sessions.Count == 1 ? primarySession!.Name
                    : sessions.Count > 1 ? $"{primarySession!.Name} +{sessions.Count - 1}"
                    : null;
                return new MemoryGroup(
                    procs[0].Image,
                    priv,
                    ws,
                    Math.Clamp((double)priv / totalPhys, 0, 1),
                    procs,
                    closable,
                    ownerLabel,
                    primarySession?.Kind,
                    sessions.Count == 1 ? primarySession!.Key : null);
            })
            .OrderByDescending(x => x.PrivateBytes)
            .Take(maxGroups)
            .ToList();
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
