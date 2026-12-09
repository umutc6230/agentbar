using System.Diagnostics;

namespace AgentBar.Desktop;

/// "Launch at login": an XDG autostart entry on Linux, a LaunchAgent on macOS. Per user, no admin.
public static class Login
{
    static string Exe => Environment.ProcessPath ?? "agentbar";
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    static string? EntryPath =>
        OperatingSystem.IsMacOS() ? Path.Combine(Home, "Library", "LaunchAgents", "dev.agentbar.plist")
        : OperatingSystem.IsLinux() ? Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Home, ".config"), "autostart", "agentbar.desktop")
        : null;   // Windows runs the WPF build, which has its own Run key switch

    public static bool Enabled
    {
        get => EntryPath is { } p && File.Exists(p) && File.ReadAllText(p).Contains(Exe, StringComparison.Ordinal);
        set
        {
            if (EntryPath is not { } p) return;
            if (!value) { File.Delete(p); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, OperatingSystem.IsMacOS() ? Plist(Exe) : DesktopEntry(Exe));
        }
    }

    internal static string DesktopEntry(string exe) =>
        "[Desktop Entry]\nType=Application\nName=AgentBar\nExec=\"" + exe.Replace("\"", "\\\"") + "\"\nX-GNOME-Autostart-enabled=true\nNoDisplay=true\n";

    internal static string Plist(string exe) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
        "<plist version=\"1.0\"><dict><key>Label</key><string>dev.agentbar</string><key>ProgramArguments</key><array><string>" +
        System.Security.SecurityElement.Escape(exe) + "</string></array><key>RunAtLoad</key><true/></dict></plist>\n";
}
