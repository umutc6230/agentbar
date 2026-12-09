namespace AgentBar;

public enum AttentionKind { Waiting, Finished }

/// An agent session that wants the user's attention: either waiting for approval or just finished a turn.
public sealed record AttentionItem(SessionView Session, AttentionKind Kind, DateTime AtUtc, string? Project);

/// Tracks sessions waiting for input or freshly finished (via hooks) and cycles through them on quick-jump.
public sealed class AttentionQueue
{
    public static readonly TimeSpan FinishedWindow = TimeSpan.FromMinutes(10);

    readonly HashSet<(string Key, long Ticks)> seenFinished = [];
    string? lastFocusedKey;

    /// Collects current attention items: Waiting (oldest first) before Finished (newest first).
    public IReadOnlyList<AttentionItem> Collect(
        ScanResult scan,
        Func<SessionView, HookState?> hookFor,
        Func<string, TimeSpan?> idleFor,
        DateTime nowUtc)
    {
        var list = new List<AttentionItem>();
        foreach (var s in scan.Sessions)
        {
            if (s.Kind != AgentKind.Agent || s.Processes.Count == 0) continue;
            var h = hookFor(s);
            if (h == null) continue;
            if (h.InputRequired)
            {
                list.Add(new AttentionItem(s, AttentionKind.Waiting, h.AtUtc, h.Project));
            }
            else if (h.Finished && nowUtc - h.AtUtc <= FinishedWindow
                && PanelRows.State(s, idleFor(s.Key), h) != SessionState.Working
                && !seenFinished.Contains((s.Key, h.AtUtc.Ticks)))
            {
                list.Add(new AttentionItem(s, AttentionKind.Finished, h.AtUtc, h.Project));
            }
        }
        return list
            .OrderBy(i => i.Kind == AttentionKind.Waiting ? 0 : 1)
            .ThenBy(i => i.Kind == AttentionKind.Waiting ? i.AtUtc.Ticks : -i.AtUtc.Ticks)
            .ToList();
    }

    /// Picks the next session to jump to, cycling round-robin when multiple sessions wait.
    public AttentionItem? Next(IReadOnlyList<AttentionItem> items)
    {
        if (items.Count == 0) return null;
        var idx = lastFocusedKey == null ? -1 : FindIndex(items, lastFocusedKey);
        var chosen = items[idx >= 0 ? (idx + 1) % items.Count : 0];
        MarkSeen(chosen);
        return chosen;
    }

    /// Records that the user jumped to this item so finished turns are not offered again.
    public void MarkSeen(AttentionItem item)
    {
        lastFocusedKey = item.Session.Key;
        if (item.Kind == AttentionKind.Finished)
            seenFinished.Add((item.Session.Key, item.AtUtc.Ticks));
    }

    /// Drops stale finished markers for sessions that are no longer running.
    public void Prune(ScanResult scan)
    {
        if (seenFinished.Count == 0) return;
        var live = scan.Sessions.Select(s => s.Key).ToHashSet();
        seenFinished.RemoveWhere(x => !live.Contains(x.Key));
    }

    static int FindIndex(IReadOnlyList<AttentionItem> items, string key)
    {
        for (var i = 0; i < items.Count; i++)
            if (items[i].Session.Key == key) return i;
        return -1;
    }
}
