namespace AgentBar;

public enum MemoryLevel { Ok, Low, Critical }

public sealed record StripAgent(string Agent, string Name, int Sessions, bool Waiting = false);

/// What the taskbar strip shows, computed from a scan (PRD 6.2). No WPF here, so it is testable.
/// <param name="Agents">One entry per agent kind, in a fixed order; empty when nothing runs.</param>
/// <param name="Level">Free RAM below 2 x reserve: Low (amber); below the reserve: Critical (red).</param>
/// <param name="Degraded">The last scan failed; the numbers are from an older one.</param>
public sealed record StripModel(IReadOnlyList<StripAgent> Agents, long AgentBytes, MemoryLevel Level, bool Degraded, int Residues = 0)
{
    public const int MaxMarks = 5;

    public bool TooMany => Agents.Count > MaxMarks;

    public int SessionCount => Agents.Sum(a => a.Sessions);

    public static StripModel From(ScanResult? scan, bool degraded, int residues = 0, Func<SessionView, bool>? waiting = null)
    {
        if (scan == null) return new([], 0, MemoryLevel.Ok, degraded);
        var order = AgentBar.Agents.Builtin.Select(s => s.Id).Distinct().ToList();
        // services (Ollama, an OpenCode server) are shared infrastructure: the panel lists them, the strip does not
        var agents = scan.Sessions
            .Where(s => s.Kind == AgentKind.Agent)
            .GroupBy(s => s.Agent)
            .Select(g => new StripAgent(g.Key, g.First().Name, g.Count(), waiting != null && g.Any(waiting)))
            .OrderBy(a => order.IndexOf(a.Agent) is var i && i >= 0 ? i : int.MaxValue)
            .ThenBy(a => a.Agent)
            .ToList();
        var reserve = scan.System.Capacity.Reserve;
        var free = scan.System.AvailablePhysical;
        var level = free < reserve ? MemoryLevel.Critical : free < 2 * reserve ? MemoryLevel.Low : MemoryLevel.Ok;
        return new(agents, scan.System.AgentPrivateBytes, level, degraded, residues);
    }

    /// What a screen reader says for the strip.
    public string Describe() => Agents.Count == 0
        ? L.T("Açık ajan yok", "No agents running")
        : L.T($"{SessionCount} ajan oturumu, {L.Bytes(AgentBytes)} bellek", $"{SessionCount} agent sessions, {L.Bytes(AgentBytes)} memory")
          + (Level == MemoryLevel.Ok ? "" : L.T(", boş RAM az", ", free memory low"))
          + (Agents.Any(a => a.Waiting) ? L.T(", onay bekleyen oturum var", ", a session waits for you") : "")
          + (Residues > 0 ? L.T($", {Residues} kalıntı adayı", $", {Residues} leftover candidates") : "")
          + (Degraded ? L.T(", tarama hatası", ", scan error") : "");
}
