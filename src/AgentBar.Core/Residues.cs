namespace AgentBar;

/// A process that outlived the agent session it was seen in (PRD 7.5). A candidate, never a verdict.
/// <param name="Score">Relation to the dead session, 0-100: 0-39 low, 40-69 medium, 70-100 high.</param>
public sealed record ResidueCandidate(
    ProcInfo Proc, string SessionName, string Agent, DateTime RootExitedUtc, int Score,
    IReadOnlyList<string> Reasons, IReadOnlyList<int> Ports)
{
    public string Level => Score >= 70 ? L.T("yüksek", "high") : Score >= 40 ? L.T("orta", "medium") : L.T("düşük", "low");
}

/// Remembers which processes each agent session had while its root was alive; once the root exits and a grace
/// period passes, those still alive and not owned by a live session become leftover candidates.
public sealed class ResidueTracker
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    sealed class Seen(string name, string agent, bool imageOnly, ProcId root)
    {
        public readonly string Name = name, Agent = agent;
        public readonly bool ImageOnly = imageOnly;
        public readonly ProcId Root = root;
        public readonly HashSet<ProcId> Members = [];
        public DateTime? ExitedUtc;
    }

    readonly Dictionary<string, Seen> sessions = [];

    /// Recomputes the candidates for this scan. Shared services never produce candidates (PRD FR-C04); an MCP server
    /// that outlived the session it was started by does.
    public IReadOnlyList<ResidueCandidate> Update(ScanResult scan, DateTime nowUtc, ISet<string>? protectedImages = null)
    {
        var live = scan.Sessions.Where(s => s.Kind == AgentKind.Agent).ToDictionary(s => s.Key);
        foreach (var s in live.Values)
        {
            if (!sessions.TryGetValue(s.Key, out var seen))
                sessions[s.Key] = seen = new Seen(s.Name, s.Agent, s.ImageOnly, s.Processes[0].Id);
            seen.Members.UnionWith(s.Processes.Select(p => p.Id));
            seen.Members.UnionWith(scan.Sessions.Where(x => Guard.ClosesWith(x, s.Key, scan)).SelectMany(x => x.Processes).Select(p => p.Id));
        }
        var alive = scan.All.ToDictionary(p => p.Id);
        // a root that still runs has not ended, it is only no longer matched (a custom agent rule was removed)
        foreach (var seen in sessions.Where(kv => !live.ContainsKey(kv.Key) && !alive.ContainsKey(kv.Value.Root)).Select(kv => kv.Value))
            seen.ExitedUtc ??= nowUtc;

        var owned = scan.Sessions.Where(s => s.Owner != null || !Agents.IsMcpServer(s.Agent)).SelectMany(s => s.Processes).Select(p => p.Id).ToHashSet();
        var tree = new ProcTree(scan.All);
        var ports = scan.Endpoints.Where(e => e.IsListener).ToLookup(e => e.Pid, e => e.LocalPort);
        var result = new List<ResidueCandidate>();
        foreach (var (key, seen) in sessions.ToList())
        {
            if (seen.ExitedUtc is not { } exited) continue;
            var survivors = seen.Members.Where(id => id != seen.Root && alive.ContainsKey(id) && !owned.Contains(id)).ToList();
            if (survivors.Count == 0 && nowUtc - exited > Grace)
            {
                sessions.Remove(key);   // nothing left behind: forget it
                continue;
            }
            if (nowUtc - exited < Grace) continue;
            foreach (var id in survivors)
            {
                var p = alive[id];
                if (Guard.AlwaysProtected(p, protectedImages)) continue;
                var reasons = new List<string> { L.T("Ajan çalışırken onun ağacında görüldü", "Seen in the agent's tree while it ran") };
                var score = 50;
                if (tree.IsOrphan(p)) { score += 15; reasons.Add(L.T("Ebeveyni kapanmış (yetim)", "Its parent has exited (orphan)")); }
                var held = ports[p.Pid].Distinct().Order().ToList();
                if (held.Count > 0) { score += 10; reasons.Add(L.T($"Port tutuyor: {string.Join(", ", held)}", $"Holds port {string.Join(", ", held)}")); }
                if (seen.ImageOnly) { score -= 20; reasons.Add(L.T("Oturum yalnız dosya adıyla tanınmıştı", "The session was matched by file name only")); }
                // descendants of another candidate are listed under it, not twice
                if (tree.Parent(p) is { } parent && survivors.Contains(parent.Id)) continue;
                result.Add(new ResidueCandidate(p, seen.Name, seen.Agent, exited, Math.Clamp(score, 0, 100), reasons, held));
            }
        }
        return result.OrderByDescending(r => r.Score).ThenBy(r => r.Proc.Pid).ToList();
    }
}
