namespace AgentBar;

/// Parent/child links of one snapshot. A link exists only when <see cref="ProcInfo.IsParentOf"/> holds, so a
/// child whose parent PID was reused by a newer process becomes an orphan instead of a wrong child.
public sealed class ProcTree
{
    readonly Dictionary<ProcId, ProcInfo> byId = [];
    readonly Dictionary<ProcId, ProcInfo> parents = [];
    readonly Dictionary<ProcId, List<ProcInfo>> children = [];

    public ProcTree(IEnumerable<ProcInfo> snapshot)
    {
        var byPid = new Dictionary<int, ProcInfo>();
        foreach (var p in snapshot)
        {
            byId[p.Id] = p;
            byPid[p.Pid] = p;
        }
        foreach (var p in byId.Values)
        {
            if (!byPid.TryGetValue(p.ParentPid, out var parent) || !parent.IsParentOf(p)) continue;
            parents[p.Id] = parent;
            if (!children.TryGetValue(parent.Id, out var list)) children[parent.Id] = list = [];
            list.Add(p);
        }
    }

    public ProcInfo? Get(ProcId id) => byId.GetValueOrDefault(id);

    public ProcInfo? Parent(ProcInfo p) => parents.GetValueOrDefault(p.Id);

    public IReadOnlyList<ProcInfo> Children(ProcId id) => children.TryGetValue(id, out var l) ? l : [];

    /// Its parent has exited: the parent PID is gone or now belongs to a newer process.
    public bool IsOrphan(ProcInfo p) => p.Pid != 0 && p.ParentPid != 0 && !parents.ContainsKey(p.Id);

    /// Everything below <paramref name="root"/>, depth first. Subtrees whose top is in <paramref name="stopAt"/>
    /// are left out (a nested agent owns its own subtree).
    public List<ProcInfo> Descendants(ProcId root, IReadOnlySet<ProcId>? stopAt = null)
    {
        var result = new List<ProcInfo>();
        var seen = new HashSet<ProcId> { root };
        var stack = new Stack<ProcInfo>(Children(root));
        while (stack.TryPop(out var p))
        {
            if (!seen.Add(p.Id) || stopAt?.Contains(p.Id) == true) continue;
            result.Add(p);
            foreach (var c in Children(p.Id)) stack.Push(c);
        }
        return result;
    }
}
