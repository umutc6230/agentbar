using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBar;

/// The last thing a Claude Code session told us through its hooks (PRD 7.8). Only the event name, the working
/// folder and the time are kept: never prompts, tool input or notification text.
public sealed record HookState(string Event, string? Cwd, DateTime AtUtc)
{
    /// Claude Code waits for the user (a permission prompt or an idle prompt): "Notification" until the next
    /// prompt or tool call.
    public bool InputRequired => Event == "Notification";

    public string? Project => Cwd is { Length: > 0 } c ? Path.GetFileName(c.TrimEnd('\\', '/')) : null;
}

public static class Hooks
{
    public static string Dir => Path.Combine(AppData.Dir, "events");

    static readonly HashSet<string> Kept = ["Notification", "UserPromptSubmit", "PreToolUse", "PostToolUse", "Stop", "SessionStart", "SessionEnd"];

    /// `AgentBar.exe --hook`: run by Claude Code with the hook payload on stdin. Finds the claude.exe that ran
    /// it, writes one small file for that session and exits at once. Never blocks or fails the agent.
    public static int Receive(TextReader stdin)
    {
        try
        {
            var payload = JsonNode.Parse(ReadLimited(stdin, 64 << 10));
            var ev = payload?["hook_event_name"]?.GetValue<string>();
            if (ev == null || !Kept.Contains(ev)) return 0;
            var cwd = payload?["cwd"]?.GetValue<string>();
            if (ClaudeAncestor() is not { } claude) return 0;
            Directory.CreateDirectory(Dir);
            var file = Path.Combine(Dir, $"{claude.Pid}-{claude.CreateTime}.json");
            if (ev == "SessionEnd") { File.Delete(file); return 0; }
            AppData.WriteAtomic(file, JsonSerializer.Serialize(new HookState(ev, cwd, DateTime.UtcNow)));
        }
        catch (Exception)
        {
            // a broken hook must never get in the agent's way
        }
        return 0;
    }

    static string ReadLimited(TextReader r, int max)
    {
        var buf = new char[max];
        var n = r.ReadBlock(buf, 0, max);
        return new string(buf, 0, n);
    }

    /// Our nearest claude.exe ancestor (the hook runs as claude.exe > shell > AgentBar.exe).
    static ProcInfo? ClaudeAncestor()
    {
        var tree = new ProcTree(Processes.Snapshot());
        var me = Processes.Snapshot().First(p => p.Pid == Environment.ProcessId);
        var p = tree.Get(me.Id);
        for (var i = 0; p != null && i < 16; i++)
        {
            p = tree.Parent(p);
            if (p != null && p.Image.Equals("claude.exe", StringComparison.OrdinalIgnoreCase)) return p;
        }
        return null;
    }

    /// Every live session's latest state, keyed by its root process. Files of exited processes are removed.
    public static Dictionary<ProcId, HookState> Read(IReadOnlyList<ProcInfo> alive)
    {
        var result = new Dictionary<ProcId, HookState>();
        if (!Directory.Exists(Dir)) return result;
        var ids = alive.Select(p => p.Id).ToHashSet();
        foreach (var f in Directory.EnumerateFiles(Dir, "*.json"))
        {
            var parts = Path.GetFileNameWithoutExtension(f).Split('-');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var pid) || !long.TryParse(parts[1], out var ct)) continue;
            var id = new ProcId(pid, ct);
            if (!ids.Contains(id))
            {
                try { File.Delete(f); } catch (Exception) { }
                continue;
            }
            try
            {
                if (JsonSerializer.Deserialize<HookState>(File.ReadAllText(f)) is { } s) result[id] = s;
            }
            catch (Exception) { }
        }
        return result;
    }
}

/// Adds or removes AgentBar's hook entries in Claude Code's settings.json, keeping everything else as it was
/// and a backup next to it. Only on the user's click.
public static class HookInstaller
{
    // rare events only: a hook on every tool call would start AgentBar.exe (~0.2 s) before each one
    static readonly string[] Events = ["Notification", "UserPromptSubmit", "Stop", "SessionEnd"];
    static readonly string[] Cleanup = [.. Events, "PreToolUse", "PostToolUse"];

    public static string SettingsPath =>
        Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "settings.json");

    static string Command(string exe) => $"\"{exe}\" --hook";

    public static bool Installed(string? path = null)
    {
        try
        {
            var text = File.ReadAllText(path ?? SettingsPath);
            return text.Contains("--hook") && text.Contains("AgentBar.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    /// Returns a short result for the UI. Throws nothing.
    public static string Install(string exe, string? path = null) => Change(path ?? SettingsPath, root =>
    {
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        root["hooks"] = hooks;
        foreach (var ev in Events)
        {
            var list = hooks[ev] as JsonArray ?? new JsonArray();
            hooks[ev] = list;
            if (list.ToJsonString().Contains("AgentBar.exe", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = Command(exe), ["timeout"] = 5 }),
            });
        }
    }, L.T("Hook kuruldu. Yeni başlayan Claude Code oturumlarında etkin olur.", "Hooks installed. New Claude Code sessions pick them up."));

    public static string Uninstall(string? path = null) => Change(path ?? SettingsPath, root =>
    {
        if (root["hooks"] is not JsonObject hooks) return;
        foreach (var ev in Cleanup)
        {
            if (hooks[ev] is not JsonArray list) continue;
            foreach (var entry in list.ToList())
                if (entry?.ToJsonString().Contains("AgentBar.exe", StringComparison.OrdinalIgnoreCase) == true) list.Remove(entry);
            if (list.Count == 0) hooks.Remove(ev);
        }
        if (hooks.Count == 0) root.Remove("hooks");
    }, L.T("Hook kaldırıldı.", "Hooks removed."));

    static string Change(string path, Action<JsonObject> edit, string done)
    {
        try
        {
            JsonObject root;
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    ?? throw new InvalidDataException("settings.json is not an object");
                File.Copy(path, path + ".agentbar.bak", overwrite: true);
            }
            else root = new JsonObject();
            edit(root);
            AppData.WriteAtomic(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return done;
        }
        catch (Exception e)
        {
            return L.T("Değişiklik yapılmadı: ", "Nothing changed: ") + e.Message;
        }
    }
}
