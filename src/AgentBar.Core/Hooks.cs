using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBar;

/// The last thing an agent session told us through its hooks (PRD 7.8): Claude Code, Gemini CLI or Codex. Only
/// the event name, the working folder and the time are kept: never prompts, tool input or notification text.
public sealed record HookState(string Event, string? Cwd, DateTime AtUtc)
{
    /// Waiting for the user: Claude Code / Gemini "Notification" (Gemini sends it for tool permission prompts),
    /// Codex "PermissionRequest". Cleared by the next prompt, turn end, or the session using CPU again.
    public bool InputRequired => Event is "Notification" or "PermissionRequest";

    /// The agent finished its turn (Claude Code / Codex "Stop", Gemini CLI "AfterAgent").
    public bool Finished => Event is "Stop" or "AfterAgent";

    public string? Project => Cwd is { Length: > 0 } c ? Path.GetFileName(c.TrimEnd('\\', '/')) : null;
}

public static class Hooks
{
    public static string Dir => Path.Combine(AppData.Dir, "events");

    static readonly HashSet<string> Kept =
        ["Notification", "PermissionRequest", "UserPromptSubmit", "BeforeAgent", "AfterAgent", "PreToolUse", "PostToolUse", "Stop", "SessionStart", "SessionEnd"];

    /// Hook payloads are UTF-8; Console.In would read them in the console's code page and garble folder names.
    public static int ReceiveStdin()
    {
        using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        return Receive(stdin);
    }

    /// Notifications that ask the user something: a permission or an MCP question. Claude Code also sends one when it
    /// has been done for a minute (idle_prompt) or signed in; Gemini and older versions may send no type.
    internal static bool AsksUser(string? notificationType) =>
        notificationType is null or "elicitation_dialog" || notificationType.Contains("permission", StringComparison.OrdinalIgnoreCase);

    /// `AgentBar.exe --hook`: run by Claude Code with the hook payload on stdin. Finds the claude.exe that ran
    /// it, writes one small file for that session and exits at once. Never blocks or fails the agent.
    public static int Receive(TextReader stdin)
    {
        try
        {
            var payload = JsonNode.Parse(ReadLimited(stdin, 1 << 20));
            var ev = payload?["hook_event_name"]?.GetValue<string>();
            if (ev == null || !Kept.Contains(ev)) return 0;
            if (ev == "Notification" && !AsksUser(payload?["notification_type"]?.GetValue<string>())) return 0;
            var cwd = payload?["cwd"]?.GetValue<string>();
            if (AgentAncestor() is not { } claude) return 0;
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

    /// The nearest ancestor that is an agent (the hook runs as agent > shell > AgentBar.exe): claude.exe, the
    /// Codex binary, the node process of Gemini CLI... matched with the same signatures as the scanner.
    static ProcInfo? AgentAncestor()
    {
        var snap = Processes.Snapshot();
        var tree = new ProcTree(snap);
        var p = tree.Get(snap.First(x => x.Pid == Environment.ProcessId).Id);
        for (var i = 0; p != null && i < 16; i++)
        {
            p = tree.Parent(p);
            if (p != null && Agents.IsCandidate(p) && Agents.Match(p, ProcDetails.Read(p.Id)) is { Signature.Kind: AgentKind.Agent }) return p;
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

/// One agent's hook settings file. <paramref name="TimeoutMs"/>: Gemini counts milliseconds, the others seconds.
public sealed record HookTarget(string Id, string Name, string Path, string[] Events, bool TimeoutMs = false, bool Async = false, string? Note = null);

/// Adds or removes AgentBar's hook entries in an agent's settings file, keeping everything else as it was and a
/// backup next to it. Only on the user's click. Formats verified against the official docs and the files on this
/// machine (2026-11-30): {"hooks": {Event: [{"hooks": [{"type": "command", "command": ..., "timeout": ...}]}]}}.
public static partial class HookInstaller
{
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string SettingsPath =>
        System.IO.Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } d ? d
            : System.IO.Path.Combine(Home, ".claude"), "settings.json");

    // rare events only: a hook on every tool call would start AgentBar.exe (~0.2 s) before each one
    public static IReadOnlyList<HookTarget> Targets =>
    [
        new("claude", "Claude Code", SettingsPath, ["Notification", "UserPromptSubmit", "Stop", "SessionEnd"]),
        new("gemini", "Gemini CLI", System.IO.Path.Combine(Home, ".gemini", "settings.json"),
            ["Notification", "BeforeAgent", "AfterAgent", "SessionEnd"], TimeoutMs: true),
        new("codex", "Codex", System.IO.Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } c ? c : System.IO.Path.Combine(Home, ".codex"), "hooks.json"),
            ["PermissionRequest", "UserPromptSubmit", "Stop"], Async: true,
            Note: L.T("Codex yeni hook'ları bir kez onaylamanı ister: Codex'te /hooks yazıp AgentBar girdilerine güven.",
                "Codex asks you to trust new hooks once: type /hooks in Codex and trust the AgentBar entries.")),
    ];

    static readonly string[] Cleanup = ["Notification", "PermissionRequest", "UserPromptSubmit", "BeforeAgent", "AfterAgent", "Stop", "SessionEnd", "PreToolUse", "PostToolUse"];

    static string Command(string exe) => $"\"{exe}\" --hook";

    /// Our own command, whichever build wrote it: "C:\...\AgentBar.exe" --hook or "/home/.../agentbar" --hook.
    [System.Text.RegularExpressions.GeneratedRegex(@"(?i)^""([^""]*[\\/]agentbar(?:\.exe)?)"" --hook$")]
    private static partial System.Text.RegularExpressions.Regex OurCommand();

    /// Every "command" string inside a hooks entry.
    static IEnumerable<string> Commands(JsonNode? n) => n switch
    {
        JsonObject o => o.SelectMany(kv => kv.Key == "command" && kv.Value is JsonValue v && v.TryGetValue<string>(out var c) ? [c] : Commands(kv.Value)),
        JsonArray a => a.SelectMany(Commands),
        _ => [],
    };

    static string? OurExe(string command) => OurCommand().Match(command) is { Success: true } m ? m.Groups[1].Value : null;

    static bool IsOurs(JsonNode? entry) => Commands(entry).Any(c => OurExe(c) != null);

    public static bool Installed(string? path = null) => InstalledExe(path) != null;

    /// The exe our installed hook runs, or null when none is installed.
    public static string? InstalledExe(string? path = null)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path ?? SettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return Commands(root?["hooks"]).Select(OurExe).FirstOrDefault(e => e != null);
        }
        catch (Exception) { return null; }
    }

    /// Claude Code (kept for the CLI flag and existing callers).
    public static string Install(string exe, string? path = null) => Install(Targets[0] with { Path = path ?? Targets[0].Path }, exe);

    public static string Uninstall(string? path = null) => Uninstall(Targets[0] with { Path = path ?? Targets[0].Path });

    public static string Install(HookTarget t, string exe) => Change(t.Path, root =>
    {
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        root["hooks"] = hooks;
        foreach (var ev in t.Events)
        {
            var list = hooks[ev] as JsonArray ?? new JsonArray();
            hooks[ev] = list;
            // installing again replaces our entry, so a moved exe is picked up instead of a stale path kept
            foreach (var old in list.Where(IsOurs).ToList()) list.Remove(old);
            var handler = new JsonObject { ["type"] = "command", ["command"] = Command(exe), ["timeout"] = t.TimeoutMs ? 5000 : 5 };
            if (t.Async) handler["async"] = true;   // observe only, never hold the agent
            list.Add(new JsonObject { ["hooks"] = new JsonArray(handler) });
        }
    }, L.T($"{t.Name} hook'u kuruldu. Yeni başlayan oturumlarda etkin olur.", $"{t.Name} hook installed. New sessions pick it up.")
        + (t.Note is { } n ? " " + n : ""));

    public static string Uninstall(HookTarget t) => Change(t.Path, root =>
    {
        if (root["hooks"] is not JsonObject hooks) return;
        foreach (var ev in Cleanup)
        {
            if (hooks[ev] is not JsonArray list) continue;
            foreach (var entry in list.Where(IsOurs).ToList()) list.Remove(entry);
            if (list.Count == 0) hooks.Remove(ev);
        }
        if (hooks.Count == 0) root.Remove("hooks");
    }, L.T($"{t.Name} hook'u kaldırıldı.", $"{t.Name} hook removed."));

    static string Change(string path, Action<JsonObject> edit, string done)
    {
        try
        {
            JsonObject root;
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                    ?? throw new InvalidDataException("settings file is not an object");
                // .agentbar.bak is the file as it was before AgentBar ever changed it and is never overwritten;
                // .agentbar.prev.bak is the state right before this change
                if (!File.Exists(path + ".agentbar.bak")) File.Copy(path, path + ".agentbar.bak");
                else File.Copy(path, path + ".agentbar.prev.bak", overwrite: true);
            }
            else
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                root = new JsonObject();
            }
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
