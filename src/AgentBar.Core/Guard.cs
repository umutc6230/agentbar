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
        "ollama.exe", "ollama app.exe", "ollama", "Code.exe", "code", "Antigravity.exe", "Cursor.exe", "cursor",
        "Docker Desktop.exe", "com.docker.backend.exe", "docker", "ssh-agent.exe", "ssh-agent",
    };

    /// Never a target: OS and shell processes, shared tools, ourselves, other users' sessions (Unix: other uids).
    public static bool AlwaysProtected(ProcInfo p, ISet<string>? userProtected = null, bool serviceChosen = false)
    {
        if (p.Pid <= 0 || p.Pid == Environment.ProcessId) return true;
        if (OperatingSystem.IsWindows())
        {
            if (p.Pid == 4 || p.SessionId != OwnSession || p.SessionId == 0) return true;
        }
        else
        {
            if (p.Pid == 1 || UnixTerminals.Contains(p.Image) || OtherUser(p.Id)) return true;
        }

        return System_.Contains(p.Image)
            || PlatformBackend.Current.IsProtectedSystemImage(p.Image)
            || (!serviceChosen && SharedTools.Contains(p.Image))
            || userProtected?.Contains(p.Image) == true;
    }

    /// Terminal hosts and multiplexers on Linux / macOS: closing one closes every shell inside it (like conhost on Windows).
    static readonly HashSet<string> UnixTerminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "tmux", "tmux: server", "screen", "SCREEN", "zellij", "gnome-terminal-server", "konsole", "xterm", "alacritty",
        "kitty", "wezterm-gui", "foot", "tilix", "terminator", "xfce4-terminal", "ghostty", "Terminal", "iTerm2", "Warp",
        "sshd-session",
    };

    // the owner of a process never changes for its lifetime; bounded by clearing, not by age
    static readonly System.Collections.Concurrent.ConcurrentDictionary<ProcId, bool> otherUser = new();

    static bool OtherUser(ProcId id)
    {
        if (otherUser.Count > 4096) otherUser.Clear();
        return otherUser.GetOrAdd(id, i => PlatformBackend.Current.OwnedByOtherUser(i));
    }

    static readonly int OwnSession = System.Diagnostics.Process.GetCurrentProcess().SessionId;

    /// Why this process may not be closed now, or null.
    public static string? Blocked(ProcInfo p, ProcDetail? detail, ScanResult scan, string? allowSession, ISet<string>? userProtected = null)
    {
        var owners = scan.Sessions.Where(s => s.Processes.Any(x => x.Id == p.Id)).ToList();
        // a service the user picked on purpose: its own shared-tool processes may close, nothing else changes
        var serviceChosen = allowSession != null && owners.Any(s => s.Key == allowSession && s.Kind == AgentKind.Service);
        if (AlwaysProtected(p, userProtected, serviceChosen)) return L.T("Korumalı süreç (sistem, kabuk ya da paylaşılan araç)", "Protected process (system, shell or shared tool)");
        if (detail == null) return L.T("Süreç artık yok ya da başka bir süreç oldu", "The process is gone or is now a different process");
        if (detail.AccessDenied || PlatformBackend.Current.IsElevated(p.Id)) return L.T("Erişim yok (başka kullanıcı ya da yükseltilmiş)", "Access denied (another user or elevated)");
        if (owners.Any(s => s.Kind == AgentKind.Service && s.Key != allowSession)) return L.T("Paylaşılan servise ait", "Belongs to a shared service");
        if (owners.Any(s => s.Key != allowSession)) return L.T("Başka canlı bir oturuma bağlı", "Belongs to another live session");
        return null;
    }
}
