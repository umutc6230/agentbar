namespace AgentBar;

/// Which processes belong to which session, and the memory they add up to.
/// <param name="BySession">Root first, then its descendants and associated processes.</param>
/// <param name="Shared">Processes that belong to more than one session.</param>
/// <param name="TotalPrivateBytes">Each process counted once, however many sessions list it.</param>
public sealed record Assignment(
    IReadOnlyDictionary<string, IReadOnlyList<ProcInfo>> BySession,
    IReadOnlySet<ProcId> Shared,
    long TotalPrivateBytes,
    long TotalWorkingSet)
{
    public long PrivateBytes(string session) => BySession.TryGetValue(session, out var l) ? l.Sum(p => p.PrivateBytes) : 0;
}

public static class Ownership
{
    /// A process belongs to the nearest session root above it. <paramref name="associations"/> adds processes
    /// a session uses without having started them (a shared MCP server, a port it talks to).
    public static Assignment Assign(
        ProcTree tree,
        IReadOnlyList<(string Session, ProcId Root)> roots,
        IEnumerable<(string Session, ProcId Proc)>? associations = null)
    {
        var rootIds = roots.Select(r => r.Root).ToHashSet();
        var members = new Dictionary<string, List<ProcInfo>>();
        var sessionsOf = new Dictionary<ProcId, HashSet<string>>();

        void Add(string session, ProcInfo p)
        {
            if (!sessionsOf.TryGetValue(p.Id, out var set)) sessionsOf[p.Id] = set = [];
            if (!set.Add(session)) return;
            if (!members.TryGetValue(session, out var list)) members[session] = list = [];
            list.Add(p);
        }

        foreach (var (session, rootId) in roots)
        {
            if (tree.Get(rootId) is not { } root) continue;   // exited since the snapshot
            Add(session, root);
            foreach (var p in tree.Descendants(rootId, rootIds)) Add(session, p);
        }
        foreach (var (session, procId) in associations ?? [])
            if (tree.Get(procId) is { } p) Add(session, p);

        var distinct = sessionsOf.Keys.Select(id => tree.Get(id)!).ToList();
        return new Assignment(
            members.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ProcInfo>)kv.Value),
            sessionsOf.Where(kv => kv.Value.Count > 1).Select(kv => kv.Key).ToHashSet(),
            distinct.Sum(p => p.PrivateBytes),
            distinct.Sum(p => p.WorkingSet));
    }
}
