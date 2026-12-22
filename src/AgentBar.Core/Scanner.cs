namespace AgentBar;

/// One agent session: a root process (or, for GroupByParent agents, several sibling roots) and everything below.
public sealed record SessionGroup(string Key, ProcInfo Root, AgentMatch Match, IReadOnlyList<ProcInfo> ExtraRoots);

public static class Sessions
{
    public static List<SessionGroup> Group(ProcTree tree, IEnumerable<(ProcInfo Proc, AgentMatch Match)> roots)
    {
        var groups = new List<SessionGroup>();
        var byParent = new Dictionary<(string, ProcId), int>();
        foreach (var (p, m) in roots.OrderBy(r => r.Proc.CreateTime))
        {
            if (m.Signature.GroupByParent && AppRoot(tree, p) is { } parent)
            {
                if (byParent.TryGetValue((m.Signature.Id, parent.Id), out var i))
                {
                    groups[i] = groups[i] with { ExtraRoots = [.. groups[i].ExtraRoots, p] };
                    continue;
                }
                byParent[(m.Signature.Id, parent.Id)] = groups.Count;
            }
            groups.Add(new SessionGroup($"{m.Signature.Id}:{p.Pid}:{p.CreateTime}", p, m, []));
        }
        return groups;
    }

    /// The application that started p: its parent, climbed while the grandparent has the same image
    /// (Electron apps start helpers from helper processes: ChatGPT.exe > ChatGPT.exe > codex.exe).
    static ProcInfo? AppRoot(ProcTree tree, ProcInfo p)
    {
        var app = tree.Parent(p);
        for (var depth = 0; app != null && depth < 16; depth++)
        {
            if (tree.Parent(app) is not { } up || !up.Image.Equals(app.Image, StringComparison.OrdinalIgnoreCase)) break;
            app = up;
        }
        return app;
    }
}

/// <param name="Elevated">Runs with administrator rights (an elevated token).</param>
/// <param name="Encoded">A PowerShell started with an encoded (-EncodedCommand) script: worth a look.</param>
public sealed record ProcessView(int Pid, int ParentPid, long CreateTime, string Image, double? Cpu, long PrivateBytes, long WorkingSet, bool Shared,
    bool Elevated = false, bool Encoded = false)
{
    public ProcId Id => new(Pid, CreateTime);
}

public sealed record PortView(string Proto, string Address, int Port, AddressClass Class, int Pid);

/// <param name="Launcher">What started the session (TermFlow, Claude desktop, Terminal...), shells skipped.</param>
/// <param name="Owner">Key of the live session this one runs under, if any.</param>
public sealed record SessionView(
    string Key, string Agent, string Name, AgentKind Kind, bool ImageOnly, int RootPid, DateTime StartedUtc,
    string? Path, double? Cpu, long PrivateBytes, long WorkingSet,
    IReadOnlyList<ProcessView> Processes, IReadOnlyList<PortView> Ports, string? Launcher = null, string? Owner = null)
{
    /// An MCP server of a live session: it closes with that session and is not a shared or forgotten service.
    [System.Text.Json.Serialization.JsonIgnore] public bool OwnedServer => Owner != null && Agents.IsMcpServer(Agent);
}

/// <param name="Cpu">Whole machine, 0-100; null without a second sample.</param>
/// <param name="AgentPrivateBytes">Agent sessions (not services), each process counted once.</param>
/// <param name="ServicePrivateBytes">Shared services such as Ollama, each process counted once.</param>
public sealed record SystemView(
    long TotalPhysical, long AvailablePhysical, long CommitUsed, long CommitLimit, double? Cpu,
    long AgentPrivateBytes, long ServicePrivateBytes, CapacityEstimate Capacity);

public sealed record ScanResult(DateTime AtUtc, double ElapsedMs, int ProcessCount, SystemView System, IReadOnlyList<SessionView> Sessions)
{
    /// Every process of the scan, for the leftover tracker; not printed by --probe.
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<ProcInfo> All { get; init; } = [];

    /// Every listening TCP / bound UDP endpoint and established TCP connection, not only those of sessions.
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<Endpoint> Endpoints { get; init; } = [];
}

/// One full scan: processes (twice, for CPU), agent matching, ownership, memory, ports. No command line leaves
/// this method: it is used for matching and dropped.
public static class Scanner
{
    /// <param name="cpu">A sampler kept between scans (the strip): CPU comes from the previous scan, no wait.
    /// Without one (--probe) the scan samples twice, <paramref name="cpuIntervalMs"/> apart.</param>
    public static ScanResult Run(IReadOnlyList<Signature>? signatures = null, int cpuIntervalMs = 1000, CpuSampler? cpu = null,
        IReadOnlyList<long>? sessionPeaks = null)
    {
        var started = DateTime.UtcNow;
        if (cpu == null)
        {
            cpu = new CpuSampler();
            cpu.Sample(Processes.Snapshot(), DateTime.UtcNow.Ticks);
            Thread.Sleep(cpuIntervalMs);
        }
        var snap = Processes.Snapshot();
        Security.Prune(snap);
        PruneDetails(snap);
        var load = cpu.Sample(snap, DateTime.UtcNow.Ticks);
        var tree = new ProcTree(snap);

        var matches = new Dictionary<ProcId, AgentMatch>();
        var paths = new Dictionary<ProcId, string?>();
        var images = (signatures ?? Agents.Builtin).SelectMany(s => s.Images).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Linux / macOS images have no extension ("node"), the signatures do ("node.exe")
        foreach (var p in snap.Where(p => images.Contains(p.Image) || (!p.Image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && images.Contains(p.Image + ".exe"))))
        {
            var d = Detail(p.Id);
            if (Agents.Match(p, d, signatures) is not { } m) continue;
            matches[p.Id] = m;
            paths[p.Id] = d?.Path;
        }

        var groups = Sessions.Group(tree, Agents.Roots(tree, matches));
        var assignment = Ownership.Assign(
            tree,
            [.. groups.Select(g => (g.Key, g.Root.Id)), .. groups.SelectMany(g => g.ExtraRoots.Select(r => (g.Key, r.Id)))]);

        var sockets = Ports.Snapshot().Where(e => e.IsListener || e.Proto == Proto.Udp || e.State == TcpState.Established).ToList();
        var endpoints = sockets.Where(e => e.State != TcpState.Established).ToLookup(e => e.Pid);
        var sessionOf = assignment.BySession.SelectMany(kv => kv.Value.Select(p => (p.Id, kv.Key))).DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.Key);
        string? Owner(SessionGroup g)
        {
            var p = tree.Parent(g.Root);
            for (var depth = 0; p != null && depth < 64; depth++, p = tree.Parent(p))
                if (sessionOf.TryGetValue(p.Id, out var key) && key != g.Key) return key;
            return null;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sessions = groups.Select(g =>
        {
            var procs = assignment.BySession.GetValueOrDefault(g.Key) ?? [];
            var owner = Owner(g);
            // started by another agent: that is more exact than its image ("claude.exe" is the desktop app and the CLI)
            var by = groups.FirstOrDefault(x => x.Key == owner)?.Match.Signature is { Kind: AgentKind.Agent } o ? o.Name : null;
            double? cpuSum = procs.Count > 0 && procs.All(p => load.ByProcess.ContainsKey(p.Id))
                ? Math.Round(procs.Sum(p => load.ByProcess[p.Id]), 1)
                : null;
            return new SessionView(
                g.Key, g.Match.Signature.Id, g.Match.Signature.Name, g.Match.Signature.Kind, g.Match.ImageOnly,
                g.Root.Pid, DateTime.FromFileTimeUtc(g.Root.CreateTime), Home(paths.GetValueOrDefault(g.Root.Id), home),
                cpuSum, procs.Sum(p => p.PrivateBytes), procs.Sum(p => p.WorkingSet),
                [.. procs.Select(p =>
                {
                    // agents only: a quick look at rights and encoded PowerShell (FR-G01); command lines stay in memory
                    var (elevated, encoded) = g.Match.Signature.Kind == AgentKind.Agent ? Security.Inspect(p) : (false, false);
                    return new ProcessView(p.Pid, p.ParentPid, p.CreateTime, p.Image,
                        load.ByProcess.TryGetValue(p.Id, out var c) ? Math.Round(c, 1) : null,
                        p.PrivateBytes, p.WorkingSet, assignment.Shared.Contains(p.Id), elevated, encoded);
                })],
                [.. procs.SelectMany(p => endpoints[p.Pid])
                    .Select(e => new PortView(e.Proto.ToString().ToLowerInvariant(), e.Local.ToString(), e.LocalPort, e.Class, e.Pid))
                    .DistinctBy(v => (v.Proto, v.Address, v.Port))
                    .OrderBy(v => v.Port)],
                by ?? Launcher(tree, g.Root), owner);
        }).OrderByDescending(s => s.PrivateBytes).ToList();

        // a process shared by an agent and a service counts as the agent's
        long Distinct(AgentKind kind, ISet<ProcId>? skip = null) => groups
            .Where(g => g.Match.Signature.Kind == kind)
            .SelectMany(g => assignment.BySession.GetValueOrDefault(g.Key) ?? [])
            .DistinctBy(p => p.Id)
            .Where(p => skip?.Contains(p.Id) != true)
            .Sum(p => p.PrivateBytes);
        var agentIds = groups.Where(g => g.Match.Signature.Kind == AgentKind.Agent)
            .SelectMany(g => assignment.BySession.GetValueOrDefault(g.Key) ?? []).Select(p => p.Id).ToHashSet();

        var mem = SystemMemory.Read();
        var system = new SystemView(mem.TotalPhysical, mem.AvailablePhysical, mem.CommitUsed, mem.CommitLimit,
            load.System is { } s ? Math.Round(s, 1) : null, Distinct(AgentKind.Agent), Distinct(AgentKind.Service, agentIds),
            Capacity.Estimate(mem, sessionPeaks ?? []));
        return new ScanResult(started, Math.Round((DateTime.UtcNow - started).TotalMilliseconds), snap.Count, system, sessions)
        {
            All = snap, Endpoints = sockets,
        };
    }

    /// The --probe output, the same on every platform.
    public static string ToJson(ScanResult scan) => System.Text.Json.JsonSerializer.Serialize(scan, new System.Text.Json.JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "pwsh.exe", "powershell.exe", "bash.exe", "sh.exe", "node.exe", "conhost.exe", "OpenConsole.exe", "wsl.exe",
    };

    /// The first non-shell ancestor, by a friendly name.
    internal static string? Launcher(ProcTree tree, ProcInfo root)
    {
        var p = tree.Parent(root);
        for (var i = 0; p != null && i < 16 && Shells.Contains(p.Image); i++) p = tree.Parent(p);
        if (p == null) return null;
        var image = p.Image;
        return image.ToLowerInvariant() switch
        {
            "claude.exe" => L.T("Claude masaüstü", "Claude desktop"),
            "chatgpt.exe" => "Codex app",
            "windowsterminal.exe" => "Terminal",
            "code.exe" => "VS Code",
            "cursor.exe" => "Cursor",
            "explorer.exe" => L.T("Masaüstü", "Desktop"),
            _ => System.IO.Path.GetFileNameWithoutExtension(image).Replace(" Agent IDE", ""),
        };
    }

    static string? Home(string? path, string home) =>
        path != null && home.Length > 0 && (path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(home + "/", StringComparison.Ordinal))
            ? "~" + path[home.Length..] : path;

    // Path and command line of candidate processes, read once per process lifetime instead of on every scan.
    // shortcut: a process that rewrites its own command line later keeps its first one here; fine for matching.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<ProcId, ProcDetail> details = new();

    static ProcDetail? Detail(ProcId id)
    {
        if (details.TryGetValue(id, out var d)) return d;
        d = ProcDetails.Read(id);
        if (d is { AccessDenied: false }) details[id] = d;   // denied may be transient: ask again next time
        return d;
    }

    static void PruneDetails(IReadOnlyList<ProcInfo> alive)
    {
        if (details.IsEmpty) return;
        var live = alive.Select(p => p.Id).ToHashSet();
        foreach (var id in details.Keys)
            if (!live.Contains(id)) details.TryRemove(id, out _);
    }
}
