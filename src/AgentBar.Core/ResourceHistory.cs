namespace AgentBar;

public sealed record ProjectUsage(string Folder, int Sessions, long Bytes, double? Cpu);

public sealed class ResourceHistory
{
    readonly Queue<(DateTime At, long Ram, long Cpu)> samples = new();
    readonly HashSet<string> notified = [];
    public long[] Ram => samples.Select(x => x.Ram).ToArray();
    public long[] Cpu => samples.Select(x => x.Cpu).ToArray();
    public TimeSpan Window => samples.Count < 2 ? TimeSpan.Zero : samples.Last().At - samples.Peek().At;

    public void Record(ScanResult scan)
    {
        var system = scan.System;
        if (system.Cpu is not { } cpu) return;
        if (samples.Count > 0 && scan.AtUtc <= samples.Last().At) samples.Clear();
        samples.Enqueue((scan.AtUtc, system.TotalPhysical - system.AvailablePhysical, (long)Math.Round(cpu * 10)));
        while (samples.Count > 180 || scan.AtUtc - samples.Peek().At > TimeSpan.FromMinutes(15)) samples.Dequeue();
    }

    public string? NextGrowth(IEnumerable<SessionView> sessions, Func<string, MemoryTrend?> trend)
    {
        var growing = sessions.Where(s => trend(s.Key)?.Growing == true).ToList();
        notified.IntersectWith(growing.Select(s => s.Key));
        var hit = growing.FirstOrDefault(s => notified.Add(s.Key));
        return hit == null ? null : $"{hit.Name} · +{L.Bytes(trend(hit.Key)!.DeltaBytes)}";
    }

    public static IEnumerable<ProjectUsage> Projects(ScanResult scan, Func<SessionView, HookState?> hooks)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return scan.Sessions.GroupBy(s => hooks(s)?.Cwd is { Length: > 0 } cwd
                ? System.IO.Path.TrimEndingDirectorySeparator(cwd) : "", comparer)
            .Select(group =>
            {
                var processes = group.SelectMany(s => s.Processes).DistinctBy(p => p.Id).ToList();
                return new ProjectUsage(group.Key, group.Count(), processes.Sum(p => p.PrivateBytes),
                    processes.Any(p => p.Cpu == null) ? null : processes.Sum(p => p.Cpu));
            }).OrderByDescending(x => x.Bytes);
    }
}
