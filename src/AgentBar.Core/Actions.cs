using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AgentBar;

public enum ActionResult { Success, Partial, Failed, Blocked, Expired, AlreadyExited, NeedsForce }

/// One planned close (PRD FR-A01): target identity, everything that will close with it, 60 s to confirm.
public sealed record ActionPlan(
    Guid Id, ProcInfo Target, IReadOnlyList<ProcInfo> Tree, IReadOnlyList<int> Ports, string Title,
    string? SessionKey, DateTime ExpiresUtc, string? Blocked)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    public bool Expired(DateTime nowUtc) => nowUtc >= ExpiresUtc;
}

public static class Actions
{
    /// Plans closing <paramref name="target"/> and all its descendants. <paramref name="sessionKey"/> is the
    /// session being closed on purpose (its own processes are then allowed).
    public static ActionPlan Plan(ProcInfo target, string title, string? sessionKey, ScanResult scan, DateTime nowUtc,
        ISet<string>? userProtected = null)
    {
        var tree = new ProcTree(scan.All);
        var nodes = new List<ProcInfo> { target };
        var serviceChosen = sessionKey != null && scan.Sessions.Any(s => s.Key == sessionKey && s.Kind == AgentKind.Service);
        // a shared service started from this session (a model server, an app) is left running, not closed with it
        var keep = scan.Sessions.Where(s => s.Kind == AgentKind.Service && s.Key != sessionKey && !Guard.ClosesWith(s, sessionKey, scan))
            .SelectMany(s => s.Processes.Take(1)).Select(p => p.Id).ToHashSet();
        nodes.AddRange(tree.Descendants(target.Id, keep).Where(p => !Guard.AlwaysProtected(p, userProtected, serviceChosen) || p.Image is "conhost.exe" or "OpenConsole.exe"));
        var pids = nodes.Select(n => n.Pid).ToHashSet();
        var ports = scan.Endpoints.Where(e => e.IsListener && pids.Contains(e.Pid)).Select(e => e.LocalPort).Distinct().Order().ToList();
        var blocked = Guard.Blocked(target, ProcDetails.Read(target.Id), scan, sessionKey, userProtected);
        return new ActionPlan(Guid.NewGuid(), target, nodes, ports, title, sessionKey, nowUtc + ActionPlan.Ttl, blocked);
    }

    /// Runs a confirmed plan. Gentle first (WM_CLOSE / Ctrl+C); <paramref name="force"/> only after a second
    /// confirmation. Identity and guards are checked again right before acting; no audit, no action.
    public static (ActionResult Result, string Detail) Execute(ActionPlan plan, bool force, Func<ScanResult> rescan, string? exe = null, ISet<string>? userProtected = null)
    {
        if (plan.Expired(DateTime.UtcNow)) return Log(plan, force, ActionResult.Expired, L.T("Planın süresi doldu", "The plan expired"));
        var detail = ProcDetails.Read(plan.Target.Id);
        if (detail?.AccessDenied == true)
            return Log(plan, force, ActionResult.Blocked, L.T("Erişim reddedildi", "Access denied"));
        if (detail == null)
            return Log(plan, force, ActionResult.AlreadyExited, L.T("Süreç zaten kapanmış", "Already exited"));
        var scan = rescan();
        if (scan.All.All(p => p.Id != plan.Target.Id))
            return Log(plan, force, ActionResult.Blocked, L.T("Hedef doğrulanamadı", "Cannot verify target"));
        if (Guard.Blocked(plan.Target, ProcDetails.Read(plan.Target.Id), scan, plan.SessionKey, userProtected) is { } why)
            return Log(plan, force, ActionResult.Blocked, why);
        if (plan.Expired(DateTime.UtcNow)) return Log(plan, force, ActionResult.Expired, "Expired");
        if (CheckTree(plan, scan, userProtected, ProcDetails.Read) is { } reason)
            return Log(plan, force, ActionResult.Blocked, reason);
        try { Audit.Write(new AuditEntry(DateTime.UtcNow, force ? "force-close" : "close", plan.Target.Image, plan.Target.Pid, plan.Target.CreateTime, "started", plan.Title)); }
        catch (Exception e) { return (ActionResult.Blocked, L.T("Denetim kaydı yazılamıyor, müdahale yapılmadı: ", "Audit log not writable, nothing done: ") + e.Message); }

        if (!force)
        {
            PlatformBackend.Current.RequestGentleClose(plan.Target.Id, [.. plan.Tree.Select(p => p.Id)], exe);
            if (WaitGone(plan.Target.Id, TimeSpan.FromSeconds(5)))
                return Finish(plan, force);
            return Log(plan, force, ActionResult.NeedsForce, L.T("5 sn içinde kapanmadı", "Did not close within 5 s"));
        }
        // bottom up, each node checked again by creation time
        foreach (var p in plan.Tree.Reverse())
        {
            if (ConsoleHost(p) || ProcDetails.Read(p.Id) == null) continue;
            if (plan.Expired(DateTime.UtcNow)) return Log(plan, true, ActionResult.Expired, "Expired");
            if (Guard.Blocked(p, ProcDetails.Read(p.Id), scan, plan.SessionKey, userProtected) is { } block)
                return Log(plan, true, ActionResult.Blocked, block);
            PlatformBackend.Current.ForceTerminate(p.Id);
        }
        WaitGone(plan.Target.Id, TimeSpan.FromSeconds(2));
        return Finish(plan, force);
    }

    // Console hosts belong in the Ctrl+C allow-list only, never in the force targets.
    static bool ConsoleHost(ProcInfo p) => p.Image is "conhost.exe" or "OpenConsole.exe";

    public static string? CheckTree(ActionPlan plan, ScanResult scan, ISet<string>? protect, Func<ProcId, ProcDetail?> read)
    {
        var descendants = new ProcTree(scan.All).Descendants(plan.Target.Id).ToDictionary(x => x.Id);
        foreach (var node in plan.Tree.Where(n => n.Id != plan.Target.Id && !ConsoleHost(n)))
        {
            if (read(node.Id) is not { } detail) continue;
            if (!descendants.TryGetValue(node.Id, out var live))
                return L.T("Süreç ağacı değişti", "Process tree changed");
            if (Guard.Blocked(live, detail, scan, plan.SessionKey, protect) is { } why)
                return $"{live.Image} ({live.Pid}): {why}";
        }
        return null;
    }

    static (ActionResult, string) Finish(ActionPlan plan, bool force)
    {
        var left = plan.Tree.Where(p => !ConsoleHost(p) && ProcDetails.Read(p.Id) != null).ToList();
        return left.Count == 0
            ? Log(plan, force, ActionResult.Success, L.T("Kapandı", "Closed"))
            : ProcDetails.Read(plan.Target.Id) == null
                ? Log(plan, force, ActionResult.Partial, L.T("Açık kalan: ", "Still running: ") + string.Join(", ", left.Select(p => $"{p.Image} {p.Pid}")))
                : Log(plan, force, ActionResult.Failed, L.T("Süreç kapanmadı", "The process did not close"));
    }

    static (ActionResult, string) Log(ActionPlan plan, bool force, ActionResult r, string detail)
    {
        try { Audit.Write(new AuditEntry(DateTime.UtcNow, force ? "force-close" : "close", plan.Target.Image, plan.Target.Pid, plan.Target.CreateTime, r.ToString(), detail)); }
        catch (Exception) { }   // the start entry was written; a lost result line must not hide the result
        return (r, detail);
    }

    static bool WaitGone(ProcId id, TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until)
        {
            if (ProcDetails.Read(id) == null) return true;
            Thread.Sleep(200);
        }
        return ProcDetails.Read(id) == null;
    }

    /// Ctrl+C through our own helper process, so this GUI process never attaches to a console.
    /// True when the helper delivered it.
    internal static bool CtrlC(ProcId target, IReadOnlyList<ProcId> tree, string? exe)
    {
        exe ??= Environment.ProcessPath;
        if (exe == null || !exe.EndsWith("AgentBar.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var allowed = string.Join(",", tree.Select(p => p.Pid));
        using var helper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
        {
            ArgumentList = { "--ctrl-c", target.Pid.ToString(), target.CreateTime.ToString(), allowed },
            UseShellExecute = false, CreateNoWindow = true,
        });
        return helper != null && helper.WaitForExit(3000) && helper.ExitCode == 0;
    }

    /// Runs the helper and returns its exit code (tests).
    internal static int CtrlCHelperExit(string exe, ProcInfo target, IEnumerable<int> allowed)
    {
        using var helper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
        {
            ArgumentList = { "--ctrl-c", target.Pid.ToString(), target.CreateTime.ToString(), string.Join(",", allowed) },
            UseShellExecute = false, CreateNoWindow = true,
        })!;
        helper.WaitForExit(5000);
        return helper.ExitCode;
    }

    /// The --ctrl-c helper: attach to the target's console and send Ctrl+C, but only if every process on that
    /// console is part of the plan (a shared console would interrupt something else, e.g. a live agent).
    public static int CtrlCHelper(string[] args)
    {
        if (args.Length < 4 || !int.TryParse(args[1], out var pid) || !long.TryParse(args[2], out var ctime)) return 64;
        var allowed = args[3].Split(',').Select(int.Parse).ToHashSet();
        if (ProcDetails.Read(new ProcId(pid, ctime)) is not { AccessDenied: false }) return 2;
        WinConsole.FreeConsole();
        if (!WinConsole.AttachConsole(pid)) return 2;
        try
        {
            var list = new uint[64];
            var n = WinConsole.GetConsoleProcessList(list, (uint)list.Length);
            if (n == 0 || n > list.Length) return 3;
            if (list.Take((int)n).Any(p => p != Environment.ProcessId && !allowed.Contains((int)p))) return 3;
            WinConsole.SetConsoleCtrlHandler(IntPtr.Zero, true);
            WinConsole.GenerateConsoleCtrlEvent(0, 0);
            Thread.Sleep(300);
            return 0;
        }
        finally
        {
            WinConsole.FreeConsole();
        }
    }
}

public sealed record AuditEntry(DateTime AtUtc, string Action, string Image, int Pid, long CreateTime, string Result, string Detail);

/// Append-only audit log (PRD FR-L01). No command lines, no paths. Writing fails loudly so callers can refuse
/// to act (fail-closed).
public static class Audit
{
    public static string Path { get; set; } = System.IO.Path.Combine(AppData.Dir, "audit.jsonl");
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    static readonly object Lock = new();
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static void Write(AuditEntry e)
    {
        lock (Lock)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            using var f = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(e, Json) + "\n");
            f.Write(bytes);
            f.Flush(true);
        }
    }

    public static List<AuditEntry> Read()
    {
        lock (Lock)
        {
            if (!File.Exists(Path)) return [];
            return File.ReadAllLines(Path).Select(l =>
            {
                try { return JsonSerializer.Deserialize<AuditEntry>(l, Json); } catch (JsonException) { return null; }
            }).OfType<AuditEntry>().ToList();
        }
    }

    /// Drops entries older than <see cref="Keep"/>; returns how many were removed.
    public static int Prune(DateTime nowUtc, TimeSpan? keep = null)
    {
        lock (Lock)
        {
            var all = Read();
            var kept = all.Where(e => nowUtc - e.AtUtc <= (keep ?? Keep)).ToList();
            if (kept.Count == all.Count) return 0;
            AppData.WriteAtomic(Path, string.Concat(kept.Select(e => JsonSerializer.Serialize(e, Json) + "\n")));
            return all.Count - kept.Count;
        }
    }
}

static class WinConsole
{
    [DllImport("kernel32", SetLastError = true)] public static extern bool AttachConsole(int pid);
    [DllImport("kernel32")] public static extern bool FreeConsole();
    [DllImport("kernel32")] public static extern uint GetConsoleProcessList(uint[] list, uint count);
    [DllImport("kernel32")] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32")] public static extern bool GenerateConsoleCtrlEvent(uint ev, uint group);
}
