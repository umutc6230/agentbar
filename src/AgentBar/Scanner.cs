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

public sealed record ProcessView(int Pid, int ParentPid, string Image, double? Cpu, long PrivateBytes, long WorkingSet, bool Shared);

public sealed record PortView(string Proto, string Address, int Port, AddressClass Class, int Pid);

public sealed record SessionView(
    string Key, string Agent, string Name, AgentKind Kind, bool ImageOnly, int RootPid, DateTime StartedUtc,
    string? Path, double? Cpu, long PrivateBytes, long WorkingSet,
    IReadOnlyList<ProcessView> Processes, IReadOnlyList<PortView> Ports);

/// <param name="Cpu">Whole machine, 0-100; null without a second sample.</param>
/// <param name="AgentPrivateBytes">Agent sessions (not services), each process counted once.</param>
/// <param name="ServicePrivateBytes">Shared services such as Ollama, each process counted once.</param>
public sealed record SystemView(
    long TotalPhysical, long AvailablePhysical, long CommitUsed, long CommitLimit, double? Cpu,
    long AgentPrivateBytes, long ServicePrivateBytes, CapacityEstimate Capacity);

public sealed record ScanResult(DateTime AtUtc, double ElapsedMs, int ProcessCount, SystemView System, IReadOnlyList<SessionView> Sessions);

/// One full scan: processes (twice, for CPU), agent matching, ownership, memory, ports. No command line leaves
/// this method: it is used for matching and dropped.
public static class Scanner
{
    /// <param name="cpu">A sampler kept between scans (the strip): CPU comes from the previous scan, no wait.
    /// Without one (--probe) the scan samples twice, <paramref name="cpuIntervalMs"/> apart.</param>
    public static ScanResult Run(IReadOnlyList<Signature>? signatures = null, int cpuIntervalMs = 1000, CpuSampler? cpu = null)
    {
        var started = DateTime.UtcNow;
        if (cpu == null)
        {
            cpu = new CpuSampler();
            cpu.Sample(Processes.Snapshot(), DateTime.UtcNow.Ticks);
            Thread.Sleep(cpuIntervalMs);
        }
        var snap = Processes.Snapshot();
        var load = cpu.Sample(snap, DateTime.UtcNow.Ticks);
        var tree = new ProcTree(snap);

        var matches = new Dictionary<ProcId, AgentMatch>();
        var paths = new Dictionary<ProcId, string?>();
        var images = (signatures ?? Agents.Builtin).SelectMany(s => s.Images).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in snap.Where(p => images.Contains(p.Image)))
        {
            var d = ProcDetails.Read(p.Id);
            if (Agents.Match(p, d, signatures) is not { } m) continue;
            matches[p.Id] = m;
            paths[p.Id] = d?.Path;
        }

        var groups = Sessions.Group(tree, Agents.Roots(tree, matches));
        var assignment = Ownership.Assign(
            tree,
            [.. groups.Select(g => (g.Key, g.Root.Id)), .. groups.SelectMany(g => g.ExtraRoots.Select(r => (g.Key, r.Id)))]);

        var endpoints = Ports.Snapshot().Where(e => e.IsListener || e.Proto == Proto.Udp).ToLookup(e => e.Pid);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sessions = groups.Select(g =>
        {
            var procs = assignment.BySession.GetValueOrDefault(g.Key) ?? [];
            double? cpuSum = procs.Count > 0 && procs.All(p => load.ByProcess.ContainsKey(p.Id))
                ? Math.Round(procs.Sum(p => load.ByProcess[p.Id]), 1)
                : null;
            return new SessionView(
                g.Key, g.Match.Signature.Id, g.Match.Signature.Name, g.Match.Signature.Kind, g.Match.ImageOnly,
                g.Root.Pid, DateTime.FromFileTimeUtc(g.Root.CreateTime), Home(paths.GetValueOrDefault(g.Root.Id), home),
                cpuSum, procs.Sum(p => p.PrivateBytes), procs.Sum(p => p.WorkingSet),
                [.. procs.Select(p => new ProcessView(p.Pid, p.ParentPid, p.Image,
                    load.ByProcess.TryGetValue(p.Id, out var c) ? Math.Round(c, 1) : null,
                    p.PrivateBytes, p.WorkingSet, assignment.Shared.Contains(p.Id)))],
                [.. procs.SelectMany(p => endpoints[p.Pid])
                    .Select(e => new PortView(e.Proto.ToString().ToLowerInvariant(), e.Local.ToString(), e.LocalPort, e.Class, e.Pid))
                    .DistinctBy(v => (v.Proto, v.Address, v.Port))
                    .OrderBy(v => v.Port)]);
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
        // shortcut: no session peak history yet, so capacity stays "not enough samples" until state.json (M1)
        var system = new SystemView(mem.TotalPhysical, mem.AvailablePhysical, mem.CommitUsed, mem.CommitLimit,
            load.System is { } s ? Math.Round(s, 1) : null, Distinct(AgentKind.Agent), Distinct(AgentKind.Service, agentIds),
            Capacity.Estimate(mem, []));
        return new ScanResult(started, Math.Round((DateTime.UtcNow - started).TotalMilliseconds), snap.Count, system, sessions);
    }

    static string? Home(string? path, string home) =>
        path != null && path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
}
