using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AgentBar;

/// Hard guards (PRD FR-A02): what may never be closed, whatever the user clicks. Not configurable downwards.
public static class Guard
{
    static readonly HashSet<string> System_ = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Registry", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe",
        "services.exe", "lsass.exe", "svchost.exe", "dwm.exe", "explorer.exe", "fontdrvhost.exe", "sihost.exe",
        "ctfmon.exe", "conhost.exe", "OpenConsole.exe", "WindowsTerminal.exe", "audiodg.exe", "spoolsv.exe",
    };

    /// Shared tools: never a leftover and never closed by accident, but a service the user picks on purpose
    /// (Ollama from the services card) may be closed.
    static readonly HashSet<string> SharedTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "ollama.exe", "ollama app.exe", "Code.exe", "Antigravity.exe", "Cursor.exe", "Docker Desktop.exe", "com.docker.backend.exe",
        // not "Claude.exe" / "ChatGPT.exe": the same names are Claude Code's and Codex's own binaries. The desktop
        // apps are never inside an agent's tree (they are its parents), so they are never a target anyway.
        "ssh-agent.exe",
    };

    /// Never a target: OS and shell processes, shared tools, ourselves, other users' sessions.
    public static bool AlwaysProtected(ProcInfo p, ISet<string>? userProtected = null, bool serviceChosen = false) =>
        p.Pid is 0 or 4 || p.Pid == Environment.ProcessId || p.SessionId != OwnSession || p.SessionId == 0
        || System_.Contains(p.Image) || !serviceChosen && SharedTools.Contains(p.Image) || userProtected?.Contains(p.Image) == true;

    static readonly int OwnSession = System.Diagnostics.Process.GetCurrentProcess().SessionId;

    /// Why this process may not be closed now, or null.
    public static string? Blocked(ProcInfo p, ProcDetail? detail, ScanResult scan, string? allowSession, ISet<string>? userProtected = null)
    {
        var owners = scan.Sessions.Where(s => s.Processes.Any(x => x.Id == p.Id)).ToList();
        // a service the user picked on purpose: its own shared-tool processes may close, nothing else changes
        var serviceChosen = allowSession != null && owners.Any(s => s.Key == allowSession && s.Kind == AgentKind.Service);
        if (AlwaysProtected(p, userProtected, serviceChosen)) return L.T("Korumalı süreç (sistem, kabuk ya da paylaşılan araç)", "Protected process (system, shell or shared tool)");
        if (detail == null) return L.T("Süreç artık yok ya da başka bir süreç oldu", "The process is gone or is now a different process");
        if (detail.AccessDenied) return L.T("Erişim yok (başka kullanıcı ya da yükseltilmiş)", "Access denied (another user or elevated)");
        if (owners.Any(s => s.Kind == AgentKind.Service && s.Key != allowSession)) return L.T("Paylaşılan servise ait", "Belongs to a shared service");
        if (owners.Any(s => s.Key != allowSession)) return L.T("Başka canlı bir oturuma bağlı", "Belongs to another live session");
        return null;
    }
}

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
        nodes.AddRange(tree.Descendants(target.Id).Where(p => !Guard.AlwaysProtected(p, userProtected, serviceChosen) || p.Image is "conhost.exe" or "OpenConsole.exe"));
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
        if (ProcDetails.Read(plan.Target.Id) is not { AccessDenied: false } detail)
            return Log(plan, force, ActionResult.AlreadyExited, L.T("Süreç zaten kapanmış", "Already exited"));
        var scan = rescan();
        if (Guard.Blocked(plan.Target, detail, scan, plan.SessionKey, userProtected) is { } why)
            return Log(plan, force, ActionResult.Blocked, why);
        try { Audit.Write(new AuditEntry(DateTime.UtcNow, force ? "force-close" : "close", plan.Target.Image, plan.Target.Pid, plan.Target.CreateTime, "started", plan.Title)); }
        catch (Exception e) { return (ActionResult.Blocked, L.T("Denetim kaydı yazılamıyor, müdahale yapılmadı: ", "Audit log not writable, nothing done: ") + e.Message); }

        if (!force)
        {
            if (!Native.CloseWindows(plan.Tree.Select(p => p.Pid).ToHashSet()))
                CtrlC(plan, exe);
            if (WaitGone(plan.Target.Id, TimeSpan.FromSeconds(5)))
                return Finish(plan, force);
            return Log(plan, force, ActionResult.NeedsForce, L.T("5 sn içinde kapanmadı", "Did not close within 5 s"));
        }
        // bottom up, each node checked again by creation time
        foreach (var p in plan.Tree.AsEnumerable().Reverse()) Native.Terminate(p.Id);
        WaitGone(plan.Target.Id, TimeSpan.FromSeconds(2));
        return Finish(plan, force);
    }

    static (ActionResult, string) Finish(ActionPlan plan, bool force)
    {
        var left = plan.Tree.Where(p => ProcDetails.Read(p.Id) != null).ToList();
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
    static void CtrlC(ActionPlan plan, string? exe)
    {
        exe ??= Environment.ProcessPath;
        if (exe == null || !exe.EndsWith("AgentBar.exe", StringComparison.OrdinalIgnoreCase)) return;
        var allowed = string.Join(",", plan.Tree.Select(p => p.Pid));
        using var helper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
        {
            ArgumentList = { "--ctrl-c", plan.Target.Pid.ToString(), plan.Target.CreateTime.ToString(), allowed },
            UseShellExecute = false, CreateNoWindow = true,
        });
        helper?.WaitForExit(3000);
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
        Native.FreeConsole();
        if (!Native.AttachConsole(pid)) return 2;
        try
        {
            var list = new uint[64];
            var n = Native.GetConsoleProcessList(list, (uint)list.Length);
            if (list.Take((int)n).Any(p => p != Environment.ProcessId && !allowed.Contains((int)p))) return 3;
            Native.SetConsoleCtrlHandler(IntPtr.Zero, true);
            Native.GenerateConsoleCtrlEvent(0, 0);
            Thread.Sleep(300);
            return 0;
        }
        finally
        {
            Native.FreeConsole();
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

/// %LOCALAPPDATA%\agentbar: settings, state, audit.
public static class AppData
{
    public static readonly string Dir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agentbar");

    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}

static partial class Native
{
    [DllImport("kernel32", SetLastError = true)] public static extern bool AttachConsole(int pid);
    [DllImport("kernel32")] public static extern bool FreeConsole();
    [DllImport("kernel32")] public static extern uint GetConsoleProcessList(uint[] list, uint count);
    [DllImport("kernel32")] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32")] public static extern bool GenerateConsoleCtrlEvent(uint ev, uint group);
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32")] static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);

    /// Lets a tool window take the keyboard (the settings text box), until it is hidden again.
    public static void Activate(System.Windows.Window w)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var ex = GetWindowLongPtr(h, -20).ToInt64() & ~0x08000000L;
        SetWindowLongPtr(h, -20, new IntPtr(ex));
        SetForegroundWindow(h);
    }

    /// Terminates one process, but only if it is still the same process (creation time).
    public static bool Terminate(ProcId id)
    {
        var h = OpenProcess(0x0001 | 0x1000, false, id.Pid);   // TERMINATE | QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return false;
        try
        {
            return GetProcessTimes(h, out var c, out var e, out _, out _) && c == id.CreateTime && e == 0 && TerminateProcess(h, 1);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// Posts WM_CLOSE to the visible top-level windows of these processes; false when none has one.
    public static bool CloseWindows(ISet<int> pids)
    {
        var any = false;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pids.Contains((int)pid) && IsWindowVisible(h)) { PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); any = true; }
            return true;
        }, IntPtr.Zero);
        return any;
    }
}
