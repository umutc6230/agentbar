using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AgentBar.Desktop;

/// The few window calls the ported pages make, done the Linux / macOS way.
static class Native
{
    public static void Activate(Window w) => w.Activate();

    /// Brings the window of the session (or of what started it: a terminal, an IDE) to the front: macOS through
    /// System Events, Linux through wmctrl (X11; Wayland has no such call). False when nothing could be raised.
    public static bool FocusLauncher(ScanResult scan, ProcId root)
    {
        var tree = new ProcTree(scan.All);
        var p = tree.Get(root);
        var windows = OperatingSystem.IsLinux() ? Run("wmctrl", "-lp") : null;
        for (var i = 0; p != null && i < 16; i++, p = tree.Parent(p))
        {
            if (OperatingSystem.IsMacOS())
            {
                if (Run("osascript", "-e", $"tell application \"System Events\" to set frontmost of (first process whose unix id is {p.Pid}) to true") != null) return true;
            }
            else if (windows != null && WindowOf(windows, p.Pid) is { } id)
                return Run("wmctrl", "-i", "-a", id) != null;
        }
        return false;
    }

    /// `wmctrl -lp` lines: "0x04600003  0 12345 host title"; the first window of the pid.
    internal static string? WindowOf(string wmctrl, int pid) => wmctrl.Split('\n')
        .Select(l => l.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries))
        .FirstOrDefault(c => c.Length >= 3 && c[2] == pid.ToString(System.Globalization.CultureInfo.InvariantCulture))?[0];

    static string? Run(string exe, params string[] args)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            if (proc == null) return null;
            var output = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(3000)) { try { proc.Kill(true); } catch (Exception) { } return null; }
            return proc.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception) { return null; }   // tool not installed
    }
}

public static class InputCompat
{
    /// WPF's PreviewMouseDown: runs before the control (a TextBox marks its own press handled).
    public static void OnPreviewPointerDown(this Control c, Action a) =>
        c.AddHandler(InputElement.PointerPressedEvent, (_, _) => a(), RoutingStrategies.Tunnel);

    public static T Tip<T>(this T c, object? tip) where T : Control
    {
        ToolTip.SetTip(c, tip);
        return c;
    }
}
