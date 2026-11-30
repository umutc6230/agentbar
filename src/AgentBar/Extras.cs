using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AgentBar;

/// An agent process inside a running WSL distribution. Read only: AgentBar never acts inside WSL.
public sealed record WslAgent(string Distro, int Pid, string Name, long RssBytes);

public static class Wsl
{
    static readonly (string Marker, string Name)[] Markers =
    [
        ("@anthropic-ai/claude-code", "Claude Code"), ("claude", "Claude Code"), ("@openai/codex", "Codex"), ("codex", "Codex"), ("opencode", "OpenCode"),
        ("gemini-cli", "Gemini CLI"), ("ollama", "Ollama"),
    ];

    /// Running distributions only (`wsl -l --running` starts nothing). Command lines are matched here and dropped.
    public static List<WslAgent> Scan()
    {
        var result = new List<WslAgent>();
        var list = Run(["-l", "--running", "-q"], Encoding.Unicode);
        if (list == null) return result;
        foreach (var distro in list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(d => d.Length > 0 && !d.Contains(' ')))
        {
            var ps = Run(["-d", distro, "-e", "ps", "-eo", "pid=,rss=,args="], Encoding.UTF8);
            if (ps == null) continue;
            result.AddRange(Parse(distro, ps));
        }
        return result;
    }

    /// `ps -eo pid=,rss=,args=` lines to agents. rss is KiB.
    public static IEnumerable<WslAgent> Parse(string distro, string ps)
    {
        foreach (var line in ps.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !int.TryParse(parts[0], out var pid) || !long.TryParse(parts[1], out var rss)) continue;
            var cmd = parts[2].ToLowerInvariant();
            if (cmd.StartsWith("ps ")) continue;
            var exe = cmd.Split(' ')[0];
            foreach (var (marker, name) in Markers)
            {
                // the program itself, or a node script of that package; never a word inside an argument
                if (Path.GetFileName(exe) == marker || cmd.Contains("/" + marker + "/") || cmd.Contains("/node_modules/" + marker))
                {
                    yield return new WslAgent(distro, pid, name, rss * 1024);
                    break;
                }
            }
        }
    }

    static string? Run(string[] args, Encoding enc)
    {
        try
        {
            var psi = new ProcessStartInfo("wsl.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = enc };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(true); } catch (Exception) { } return null; }
            return p.ExitCode == 0 ? output.Result.Replace("\0", "") : null;
        }
        catch (Exception) { return null; }
    }
}

/// JSON / CSV export of the current sessions and the audit log (PRD FR-L02). No command lines.
public static class Export
{
    public static string Write(Watcher w, bool json)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AgentBar");
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var path = Path.Combine(dir, $"agentbar-{stamp}.{(json ? "json" : "csv")}");
            var audit = Audit.Read();
            if (json)
            {
                var doc = new
                {
                    exportedUtc = DateTime.UtcNow,
                    scan = w.Last,
                    residues = w.Residues.Select(r => new { r.Proc.Pid, r.Proc.Image, r.SessionName, r.Score, r.Reasons, r.Ports }),
                    audit,
                };
                File.WriteAllText(path, JsonSerializer.Serialize(doc, new JsonSerializerOptions
                {
                    WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                }));
            }
            else
            {
                var sb = new StringBuilder("kind,time_utc,agent_or_action,name_or_image,pid,private_bytes,result\n");
                foreach (var s in w.Last?.Sessions ?? [])
                    sb.AppendLine($"session,{w.Last!.AtUtc:O},{Csv(s.Agent)},{Csv(s.Name)},{s.RootPid},{s.PrivateBytes},{s.Kind}");
                foreach (var e in audit)
                    sb.AppendLine($"audit,{e.AtUtc:O},{Csv(e.Action)},{Csv(e.Image)},{e.Pid},,{Csv(e.Result)}");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            }
            return L.T($"Kaydedildi: {path}", $"Saved: {path}");
        }
        catch (Exception e)
        {
            return L.T("Dışa aktarılamadı: ", "Export failed: ") + e.Message;
        }
    }

    static string Csv(string v) => v.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
}

static partial class Native
{
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

    /// Brings the window of the session (or of what started it: Claude desktop, TermFlow, a terminal) to the
    /// front. False when none of them has a visible window.
    public static bool FocusLauncher(ScanResult scan, ProcId root)
    {
        var tree = new ProcTree(scan.All);
        var p = tree.Get(root);
        for (var i = 0; p != null && i < 16; i++, p = tree.Parent(p))
        {
            var found = IntPtr.Zero;
            var pid = p.Pid;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var owner);
                if (owner == pid && IsWindowVisible(h) && GetWindowText(h) is { Length: > 0 }) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) continue;
            if (IsIconic(found)) ShowWindow(found, 9);   // SW_RESTORE
            // a background process may not take the foreground: a synthetic Alt press lets it (documented trick)
            keybd_event(0x12, 0, 0, IntPtr.Zero);
            keybd_event(0x12, 0, 2, IntPtr.Zero);
            return SetForegroundWindow(found);
        }
        return false;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);

    static string GetWindowText(IntPtr h)
    {
        var sb = new StringBuilder(64);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }
}
