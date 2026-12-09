namespace AgentBar;

/// Memory growth summary for a live session over a recent rolling window.
public sealed record MemoryTrend(long DeltaBytes, TimeSpan Window, double RateMbPerMin, bool Growing, IReadOnlyList<long> Samples);

/// Keeps a lightweight 30-minute ring buffer of private bytes per session (~1 point per 30 s) to detect
/// silent memory leaks in long-running agents, dev servers or MCP servers without extra OS calls.
public sealed class MemoryTrendTracker
{
    public static readonly TimeSpan Retention = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan AnalysisWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan SampleSpacing = TimeSpan.FromSeconds(25);
    public static readonly TimeSpan MinGrowthWindow = TimeSpan.FromMinutes(4);
    public const long MinGrowthBytes = 256L << 20;      // +256 MB with >= 25% growth
    public const long AbsoluteGrowthBytes = 512L << 20; // or +512 MB regardless of baseline

    readonly Dictionary<string, List<(DateTime AtUtc, long Bytes)>> history = [];

    /// Records the latest private-byte measurement for a session.
    public void Record(string key, long privateBytes, DateTime nowUtc)
    {
        if (!history.TryGetValue(key, out var list))
        {
            list = [];
            history[key] = list;
        }
        if (list.Count == 0 || nowUtc - list[^1].AtUtc >= SampleSpacing)
            list.Add((nowUtc, privateBytes));
        else
            list[^1] = (list[^1].AtUtc, privateBytes);

        var cutoff = nowUtc - Retention;
        while (list.Count > 2 && list[0].AtUtc < cutoff) list.RemoveAt(0);
    }

    /// Removes buffers for sessions that have exited.
    public void Prune(ISet<string> liveKeys)
    {
        foreach (var k in history.Keys.Where(k => !liveKeys.Contains(k)).ToList())
            history.Remove(k);
    }

    /// Analyzes recent memory growth and returns up to 12 sparkline samples; null when fewer than 2 points exist.
    public MemoryTrend? Analyze(string key, DateTime nowUtc)
    {
        if (!history.TryGetValue(key, out var list) || list.Count < 2) return null;
        var latest = list[^1];
        var windowStart = nowUtc - AnalysisWindow;
        var baseline = list.FirstOrDefault(p => p.AtUtc >= windowStart);
        if (baseline.AtUtc == default) baseline = list[0];
        var window = latest.AtUtc - baseline.AtUtc;
        var delta = latest.Bytes - baseline.Bytes;
        var rate = window.TotalMinutes > 0.1 ? (delta / (1024.0 * 1024.0)) / window.TotalMinutes : 0;
        var pct = baseline.Bytes > 0 ? (double)delta / baseline.Bytes : 0;
        var growing = window >= MinGrowthWindow
            && ((delta >= MinGrowthBytes && pct >= 0.25) || delta >= AbsoluteGrowthBytes);
        var spark = list.Count <= 12
            ? list.Select(x => x.Bytes).ToList()
            : list.Skip(list.Count - 12).Select(x => x.Bytes).ToList();
        return new MemoryTrend(delta, window, Math.Round(rate, 1), growing, spark);
    }
}
