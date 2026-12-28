using System.Globalization;

namespace AgentBar;

/// One agent on the dock: a running agent, a pinned one, or both (never two entries for the same agent).
/// <param name="Bytes">Private memory of its sessions, each shared process counted once; 0 when not measurable.</param>
public sealed record DockItem(string Agent, string Name, int Sessions, int Working, int Waiting, long Bytes, bool Pinned)
{
    public bool Active => Sessions > 0;

    /// The tooltip and what a screen reader says.
    public string Describe() => !Active
        ? $"{Name}\n{L.T("Açık oturum yok", "No open session")}"
        : $"{Name}\n" + L.T($"{Sessions} oturum · {Working} çalışıyor · {Waiting} yanıt bekliyor",
              $"{Sessions} open · {Working} working · {Waiting} waiting for you")
          + $"\n{L.T("Bellek", "Memory")} {DockModel.Memory(Bytes)}";
}

/// One line of the session picker.
public sealed record SessionRow(SessionView Session, SessionState State, string? Project);

/// What the agent dock and its session picker show, computed from a scan. No UI here, so it is testable.
public static class DockModel
{
    public const int MaxPins = 64;
    const int MaxIdLength = 128;

    /// Unknown is never shown as 0.
    public static string Memory(long bytes) => bytes > 0 ? L.Bytes(bytes) : "-";

    // MARK: pins

    /// The stored pins without blanks, broken entries and repeats, in the user's order.
    public static List<string> CleanPins(IEnumerable<string?>? pins) => (pins ?? [])
        .Select(p => p?.Trim().ToLowerInvariant() ?? "")
        .Where(p => p.Length is > 0 and <= MaxIdLength && !p.Any(char.IsControl))
        .Distinct()
        .Take(MaxPins)
        .ToList();

    public static List<string> Pin(IEnumerable<string?>? pins, string agent) => CleanPins([.. pins ?? [], agent]);

    public static List<string> Unpin(IEnumerable<string?>? pins, string agent)
    {
        var list = CleanPins(pins);
        list.Remove(agent.ToLowerInvariant());
        return list;
    }

    /// Moves a pin to a gap between the pins on screen: 0 is before the first, <c>shown.Count</c> after the last.
    /// Pins that are not on screen (in the "+N" menu, or of an agent no longer known) keep their place.
    public static List<string> Reorder(IEnumerable<string?>? pins, IReadOnlyList<string> shown, string agent, int gap)
    {
        var list = CleanPins(pins);
        var from = shown.ToList().IndexOf(agent);
        gap = Math.Clamp(gap, 0, shown.Count);
        if (from < 0 || gap == from || gap == from + 1 || !list.Contains(agent)) return list;
        var neighbour = gap < shown.Count ? shown[gap] : shown[^1];
        if (!list.Contains(neighbour)) return list;
        list.Remove(agent);
        list.Insert(list.IndexOf(neighbour) + (gap < shown.Count ? 0 : 1), agent);
        return list;
    }

    // MARK: items

    /// Pinned agents first in the user's order, then the running ones in the strip's order. A pin of an agent
    /// that is neither running nor known (a removed custom rule, a hand-edited file) is left out.
    public static List<DockItem> Items(ScanResult? scan, IEnumerable<string?>? pins, IReadOnlyList<Signature> known,
        Func<SessionView, SessionState> state)
    {
        var running = StripModel.From(scan, degraded: false).Agents;
        var pinned = CleanPins(pins);
        var names = known.Where(k => k.Kind == AgentKind.Agent).GroupBy(k => k.Id).ToDictionary(g => g.Key, g => g.First().Name);

        DockItem Running(StripAgent a, bool pin)
        {
            var sessions = scan!.Sessions.Where(s => s.Kind == AgentKind.Agent && s.Agent == a.Agent).ToList();
            var states = sessions.Select(state).ToList();
            return new DockItem(a.Agent, a.Name, sessions.Count, states.Count(s => s == SessionState.Working),
                states.Count(s => s == SessionState.Waiting), PanelRows.ReclaimableBytes(sessions), pin);
        }

        var items = new List<DockItem>();
        foreach (var id in pinned)
        {
            if (running.FirstOrDefault(a => a.Agent == id) is { } live) items.Add(Running(live, pin: true));
            else if (names.TryGetValue(id, out var name)) items.Add(new DockItem(id, name, 0, 0, 0, 0, Pinned: true));
        }
        items.AddRange(running.Where(a => !pinned.Contains(a.Agent)).Select(a => Running(a, pin: false)));
        return items;
    }

    /// What fits: everything, or one slot less with the rest behind a "+N" button in the last slot.
    public static (List<DockItem> Shown, List<DockItem> Hidden) Fit(IReadOnlyList<DockItem> items, int slots)
    {
        if (items.Count <= slots) return ([.. items], []);
        var n = Math.Max(0, slots - 1);
        return ([.. items.Take(n)], [.. items.Skip(n)]);
    }

    // MARK: session picker

    /// The agent's open sessions, those waiting for the user first (longest wait on top), then by start time so the
    /// list does not jump around while the user reads it. With a query: every agent's sessions that match it by
    /// agent name, PID or project folder name; a session without a known project still matches by the others.
    public static List<SessionRow> Rows(ScanResult? scan, string? agent, string? query,
        Func<SessionView, SessionState> state, Func<SessionView, HookState?> hook)
    {
        var terms = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return (scan?.Sessions ?? [])
            .Where(s => s.Kind == AgentKind.Agent)
            .Select(s => new SessionRow(s, state(s), hook(s)?.Project))
            .Where(r => terms.Length == 0
                ? agent == null || r.Session.Agent == agent
                : terms.All(t => Has(r.Session.Name, t) || Has(r.Session.RootPid.ToString(CultureInfo.InvariantCulture), t) || Has(r.Project, t)))
            .OrderBy(r => r.State == SessionState.Waiting ? 0 : 1)
            .ThenBy(r => r.State == SessionState.Waiting ? hook(r.Session)?.AtUtc ?? DateTime.MaxValue : DateTime.MinValue)
            .ThenBy(r => r.Session.StartedUtc)
            .ThenBy(r => r.Session.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// Ignores case and accents, so "ihale" finds "İhale" whatever the interface language.
    static bool Has(string? text, string term) => text != null
        && CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, term, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}

/// What the status island shows: the event that comes first in the attention order, or a short summary.
/// <param name="Event">The session to go to on click; null when nothing needs the user.</param>
/// <param name="More">How many further events wait behind it ("+N").</param>
public sealed record IslandModel(AttentionItem? Event, int More, int Agents, int Sessions, long Bytes)
{
    /// Null when no agent session is open: the island hides.
    /// <param name="closed">Sessions found closed since the scan; their events are left out.</param>
    public static IslandModel? From(ScanResult? scan, IReadOnlyList<AttentionItem> attention, IReadOnlySet<string>? closed = null)
    {
        var strip = StripModel.From(scan, degraded: false);
        if (strip.Agents.Count == 0) return null;
        var items = attention.Where(i => closed?.Contains(i.Session.Key) != true).ToList();
        return new IslandModel(items.FirstOrDefault(), Math.Max(0, items.Count - 1), strip.Agents.Count, strip.SessionCount, strip.AgentBytes);
    }

    public string Text => Event is { } e
        ? $"{e.Session.Name} · {Label(e.Kind)}"
        : L.T($"{Agents} ajan · {Sessions} oturum · {DockModel.Memory(Bytes)}",
            $"{Agents} {(Agents == 1 ? "agent" : "agents")} · {Sessions} {(Sessions == 1 ? "session" : "sessions")} · {DockModel.Memory(Bytes)}");

    /// Only what the agent's own hook reported: never guessed from CPU use.
    public static string Label(AttentionKind kind) => kind == AttentionKind.Waiting
        ? L.T("Yanıt bekliyor", "Waiting for you")
        : L.T("Turunu bitirdi", "Finished its turn");
}

/// A rectangle in physical pixels.
public readonly record struct PxRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// A rectangle in device-independent units.
public readonly record struct DipRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// Where the dock, the island and their cards go. Pure arithmetic, checked at every Windows scale by the tests.
public static class EdgeLayout
{
    // device-independent units
    public const double DockHeight = 48, DockIcon = 32, DockGap = 8, IslandHeight = 34;
    /// Room for the shadow around the visible shape; it is also the distance to the work area's edge, so nothing of
    /// the window, not even its shadow, lies over the taskbar.
    public const double Pad = 8;
    public const double Cell = DockIcon + DockGap;
    /// Half a gap at each end, the separator and the panel button.
    public const double DockExtras = DockGap + 9 + Cell;

    /// How many agent icons fit across the work area next to the panel button.
    public static int DockSlots(int workWidthPx, double scale) =>
        Math.Max(0, (int)Math.Floor((workWidthPx / scale - 2 * Pad - DockExtras) / Cell));

    /// Centred on the top or bottom edge of the work area, never outside it. Sizes include <see cref="Pad"/>.
    public static PxRect Place(PxRect work, double scale, double width, double height, bool top)
    {
        var w = Math.Min(work.Width, (int)Math.Ceiling(width * scale));
        var h = Math.Min(work.Height, (int)Math.Ceiling(height * scale));
        return new PxRect(work.X + (work.Width - w) / 2, top ? work.Y : work.Bottom - h, w, h);
    }

    /// The primary work area without the band an auto-hiding taskbar slides into (Windows does not subtract it).
    public static PxRect ClearOfTaskbar(PxRect work, PxRect monitor, PxRect taskbar)
    {
        if (taskbar.Width < taskbar.Height || taskbar.Y < monitor.Y + monitor.Height / 2) return work;   // side or top
        return work with { Height = Math.Min(work.Bottom, monitor.Bottom - taskbar.Height) - work.Y };
    }

    /// The gap between pins a dragged icon would drop into, from its centre measured from the first pin's cell.
    public static int DropGap(double x, int pins) => Math.Clamp((int)Math.Round(x / Cell, MidpointRounding.AwayFromZero), 0, pins);

    /// A card above or below its opener, on the side with more room, centred on it and kept inside the work area.
    public static (double X, double Y) PlaceCard(DipRect anchor, DipRect work, double width, double height)
    {
        var x = Math.Clamp(anchor.X + anchor.Width / 2 - width / 2, work.X + 8, Math.Max(work.X + 8, work.Right - width - 8));
        var y = OpensDown(anchor, work) ? anchor.Bottom + CardGap : anchor.Y - CardGap - height;
        return (x, Math.Clamp(y, work.Y, Math.Max(work.Y, work.Bottom - height - CardGap)));
    }

    /// The tallest card that fits between its opener and the far edge of the work area.
    public static double CardRoom(DipRect anchor, DipRect work) =>
        (OpensDown(anchor, work) ? work.Bottom - anchor.Bottom : anchor.Y - work.Y) - CardGap - 8;

    const double CardGap = 5;

    static bool OpensDown(DipRect anchor, DipRect work) => anchor.Y + anchor.Height / 2 < work.Y + work.Height / 2;
}
