namespace AgentBar;

/// Agent: a coding agent session. Service: shared infrastructure (a model server, an agent server) that is
/// shown but never treated as a leftover of one session.
public enum AgentKind { Agent, Service }

/// How an agent is recognised. A process matches when its image name is listed, its path contains one of
/// <see cref="PathHas"/> (if any), its command line contains one of <see cref="CmdHas"/> (if any) and none of
/// <see cref="CmdNot"/>. Markers are lower case with backslashes.
/// <param name="GroupByParent">Matches started by the same parent application (its processes of one image)
/// are one session: an app that runs several helper servers. Off by default: Claude desktop and TermFlow
/// start one claude.exe per session.</param>
public sealed record Signature(
    string Id, string Name, AgentKind Kind, string[] Images,
    string[]? PathHas = null, string[]? CmdHas = null, string[]? CmdNot = null, bool GroupByParent = false);

/// <param name="ImageOnly">Only the image name matched (path and command line unknown or not required):
/// weak evidence, shown as such.</param>
public sealed record AgentMatch(Signature Signature, bool ImageOnly);

public static class Agents
{
    // Collected from real installs on Windows 11, 2026-11-30. First match wins: services before agents.
    public static readonly IReadOnlyList<Signature> Builtin =
    [
        new("ollama", "Ollama", AgentKind.Service, ["ollama.exe", "ollama app.exe"]),
        new("lmstudio", "LM Studio", AgentKind.Service, ["LM Studio.exe", "lms.exe"]),
        new("litellm", "LiteLLM proxy", AgentKind.Service, ["litellm.exe", "litellm-proxy.exe"]),
        new("ccr", "Claude Code Router", AgentKind.Service, ["node.exe"], CmdHas: [@"\@musistudio\claude-code-router\"]),
        // the IDE's exe run as Node for its own stdio MCP servers, one pair per agent session
        new("mcp-server", "MCP server", AgentKind.Service, ["TermFlow Agent IDE.exe"], CmdHas: [@"\termflow agent ide\mcp\"]),
        new("termflow", "TermFlow Agent IDE", AgentKind.Service, ["TermFlow Agent IDE.exe"], GroupByParent: true),   // Electron helpers: one app
        new("opencode-server", "OpenCode server", AgentKind.Service, ["opencode.exe"],
            CmdHas: ["opencode.exe serve", "opencode.exe\" serve", "opencode serve", "opencode\" serve"]),   // the subcommand, not a word in a prompt
        new("claude-desktop", "Claude Desktop", AgentKind.Service, ["claude.exe"], PathHas: [@"\windowsapps\claude_"], GroupByParent: true),
        new("chatgpt-desktop", "ChatGPT Desktop", AgentKind.Service, ["chatgpt.exe"], GroupByParent: true),
        new("windows-mcp", "Windows MCP", AgentKind.Service, ["windows-mcp.exe"]),
        new("mcp-server", "MCP server", AgentKind.Service, ["node.exe"],
            CmdHas: ["@modelcontextprotocol\\", "@playwright\\mcp", "foldex-mcp", @"\rea-agents\scripts\rea.mjs", "firebase-tools"]),

        // npm (bin\claude.exe), native installer (~\.local\bin, on Unix a link into ~/.local/share/claude/versions), the
        // folder npm moves a running copy to while it updates (.claude-code-<random>), the copy the Claude desktop app runs, the VS Code extension's bundled one and the Homebrew cask.
        new("claude-code", "Claude Code", AgentKind.Agent, ["claude.exe"],
            PathHas: [@"\@anthropic-ai\claude-code\", @"\@anthropic-ai\.claude-code-", @"\.local\bin\claude", @"\appdata\roaming\claude\claude-code\", @"\application support\claude\claude-code\",
                @"\.local\share\claude\versions\", @"\extensions\anthropic.claude-code-", @"\caskroom\claude-code"]),
        new("claude-code", "Claude Code", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@anthropic-ai\claude-code\cli.js"]),

        // desktop app: ChatGPT.exe runs codex.exe app-server and exec-server side by side, one session
        new("codex", "Codex", AgentKind.Agent, ["codex.exe"], PathHas: [@"\openai.codex_"], GroupByParent: true),
        // npm: node codex.js starts vendor\...\codex.exe; Homebrew cask and formula
        new("codex", "Codex", AgentKind.Agent, ["codex.exe"], PathHas: [@"\@openai\codex", @"\@openai\.codex-", @"\caskroom\codex\", @"\cellar\codex\", @"\homebrew\bin\codex"]),
        new("codex", "Codex", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@openai\codex\bin\codex.js"]),

        new("opencode", "OpenCode", AgentKind.Agent, ["opencode.exe"]),
        new("gemini", "Gemini CLI", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@google\gemini-cli\"]),
        // Antigravity IDE: its agents run in the bundled language server; the IDE window itself is not an agent
        new("antigravity", "Antigravity", AgentKind.Agent, ["language_server.exe"], PathHas: [@"\programs\antigravity\resources\bin\"]),
        new("agy", "Antigravity CLI", AgentKind.Agent, ["agy.exe"]),
        new("grok", "Grok Build", AgentKind.Agent, ["grok.exe"], PathHas: [@"\.grok\bin\"]),

        // more CLIs found installed on Windows 11 (npm global, ~\bin, ~\.local\bin, Python Scripts), 2026-11-30
        new("copilot", "GitHub Copilot CLI", AgentKind.Agent, ["copilot.exe"], PathHas: [@"\@github\copilot"]),
        new("copilot", "GitHub Copilot CLI", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@github\copilot\"]),
        new("qwen", "Qwen Code", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@qwen-code\qwen-code\"]),
        new("pi", "Pi", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@mariozechner\pi-coding-agent\"]),
        new("openclaude", "OpenClaude", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@gitlawb\openclaude\"]),
        new("dsh", "DeepSeek dsh", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@deepseek-ai\dsh\"]),
        new("magnitude", "Magnitude", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@magnitudedev\cli\"]),
        new("codebuff", "Codebuff", AgentKind.Agent, ["node.exe"], CmdHas: [@"\node_modules\codebuff\"]),
        new("freebuff", "Freebuff", AgentKind.Agent, ["node.exe"], CmdHas: [@"\node_modules\freebuff\"]),
        new("command-code", "Command Code", AgentKind.Agent, ["node.exe"], CmdHas: [@"\node_modules\command-code\"]),
        new("claude-forge", "Claude Forge", AgentKind.Agent, ["node.exe"], CmdHas: [@"\node_modules\claude-forge\"]),
        new("claude-forge", "Claude Forge", AgentKind.Agent, ["claude-forge-py.exe"]),
        new("agent-forge", "Agent Forge", AgentKind.Agent, ["node.exe"], CmdHas: [@"\node_modules\agent-forge\"]),
        new("agent-forge", "Agent Forge", AgentKind.Agent, ["agent-forge-py.exe"]),
        new("wrongstack", "WrongStack", AgentKind.Agent, ["node.exe"], CmdHas: [@"\node_modules\wrongstack\"]),
        new("cline", "Cline CLI", AgentKind.Agent, ["node.exe"], CmdHas: [@"\node_modules\cline\"]),
        new("amp", "Amp", AgentKind.Agent, ["node.exe"], CmdHas: [@"\@sourcegraph\amp\"]),
        new("agent-desktop", "Agent Desktop", AgentKind.Agent, ["agent-desktop-win32-x64.exe", "agent-desktop-win32-arm64.exe"]),
        new("droid", "Factory Droid", AgentKind.Agent, ["droid.exe"]),
        new("goose", "Goose", AgentKind.Agent, ["goose.exe"]),
        new("crush", "Crush", AgentKind.Agent, ["crush.exe"]),
        new("aider", "Aider", AgentKind.Agent, ["aider.exe"]),
        new("crewai", "CrewAI", AgentKind.Agent, ["crewai.exe"]),
        new("hermes", "Hermes Agent", AgentKind.Agent, ["hermes-agent.exe"]),
        new("tiny-agents", "Tiny Agents", AgentKind.Agent, ["tiny-agents.exe"]),
    ];

    /// Stdio MCP servers: each one runs for the session that started it.
    public static bool IsMcpServer(string agent) => agent is "mcp-server" or "windows-mcp";

    /// The command-line variant of a product that also has an app (Antigravity and Antigravity CLI): letter marks add a small "c".
    public static bool IsCli(string name) => name.EndsWith(" CLI", StringComparison.Ordinal);

    static readonly HashSet<string> Images =
        Builtin.SelectMany(s => s.Images).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// Worth opening a handle for: only these get a path and command line read.
    public static bool IsCandidate(ProcInfo p) =>
        Images.Contains(p.Image) || (!p.Image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Images.Contains(p.Image + ".exe"));

    static bool MatchesImage(string[] sigImages, string procImage) =>
        sigImages.Contains(procImage, StringComparer.OrdinalIgnoreCase)
        || (!procImage.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && sigImages.Contains(procImage + ".exe", StringComparer.OrdinalIgnoreCase));

    public static AgentMatch? Match(ProcInfo p, ProcDetail? d, IReadOnlyList<Signature>? signatures = null)
    {
        var path = Norm(d?.Path);
        var cmd = Norm(d?.CommandLine);
        foreach (var s in signatures ?? Builtin)
        {
            if (!MatchesImage(s.Images, p.Image)) continue;
            if (s.PathHas is { Length: > 0 } ph && (path == null || !ph.Any(path.Contains))) continue;
            if (s.CmdHas is { Length: > 0 } ch && (cmd == null || !ch.Any(cmd.Contains))) continue;
            if (s.CmdNot is { Length: > 0 } cn && cmd != null && cn.Any(cmd.Contains)) continue;
            var imageOnly = s.PathHas is not { Length: > 0 } && s.CmdHas is not { Length: > 0 };
            return new AgentMatch(s, imageOnly);
        }
        return null;
    }

    /// One session per root: a matched process whose ancestor matched the same agent belongs to that
    /// ancestor's session (npm codex.js starting codex.exe). A different agent nested inside starts its own.
    public static List<(ProcInfo Proc, AgentMatch Match)> Roots(ProcTree tree, IReadOnlyDictionary<ProcId, AgentMatch> matches)
    {
        var roots = new List<(ProcInfo, AgentMatch)>();
        foreach (var (id, m) in matches)
        {
            if (tree.Get(id) is not { } p) continue;
            var nested = false;
            for (var (up, depth) = (tree.Parent(p), 0); up != null && depth < 64; up = tree.Parent(up), depth++)
            {
                if (matches.TryGetValue(up.Id, out var am) && am.Signature.Id == m.Signature.Id)
                {
                    nested = true;
                    break;
                }
            }
            if (!nested) roots.Add((p, m));
        }
        return roots;
    }

    static string? Norm(string? s) => s?.Replace('/', '\\').ToLowerInvariant();
}
