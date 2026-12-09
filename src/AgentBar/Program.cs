using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentBar;

public static class Program
{
    public static readonly string Version =
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

    internal const string About = """
        Product Owner: Umut Çelik
          X:      https://x.com/umutc6230
          GitHub: https://github.com/umutc6230
        Taskbar strip code adapted from https://github.com/umutc6230/winlimitbar (MIT)
        """;

    internal static string Help => $"""
        AgentBar {Version} - what your AI coding agents leave running, on the Windows taskbar.

          AgentBar.exe             start the taskbar strip (one instance per user)
          AgentBar.exe --probe     scan once and print agent sessions, processes, memory and ports as JSON
          AgentBar.exe --mcp       start the read-only stdio MCP server (ports, RAM headroom, project conflicts)
          AgentBar.exe --probe-wsl list agents inside running WSL distributions (read-only)
          AgentBar.exe --install-hook / --uninstall-hook   add or remove the Claude Code hook (Gemini CLI and Codex hooks are managed in Details > Hooks; settings files are backed up)
          AgentBar.exe --hook      agent hook receiver (Claude Code, Gemini CLI, Codex; reads the hook JSON on stdin)
          AgentBar.exe --scan-temp list old temporary folders the cleanup would offer (moves nothing)
          AgentBar.exe --clean-temp  move those folders to the Recycle Bin (re-checked, audited; a folder the
                                   Recycle Bin could not keep is skipped, never deleted for good)
          AgentBar.exe --ai-models fetch and list free OpenRouter models
          AgentBar.exe --ai-test <model>  run a short live test call against OpenRouter
          AgentBar.exe --version
          AgentBar.exe --help

        --probe never prints command lines.

        {About}
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        Log.CatchUnhandled();
        if (args.Length > 0 && args[0] == "--ctrl-c") return Actions.CtrlCHelper(args);
        if (args.Length > 0 && args[0] == "--hook") return Hooks.Receive(Console.In);
        if (args.Length > 0 && args[0] == "--mcp") return McpServer.RunStdio(Version);
        if (args.Contains("--install-hook") || args.Contains("--uninstall-hook"))
        {
            Out().WriteLine(args.Contains("--install-hook") ? HookInstaller.Install(Environment.ProcessPath ?? "AgentBar.exe") : HookInstaller.Uninstall());
            return 0;
        }
        if (args.Contains("--clean-temp"))
        {
            // the user's explicit request: same checks as the card, each folder re-checked, Recycle Bin only, audited
            var rules = (IEnumerable<Cleanup.Rule>)[.. Cleanup.BuiltinRules(), .. Cleanup.UserRules(Settings.Load().TempFolders ?? [])];
            var inUse = Cleanup.PathsInUse(Processes.Snapshot());
            var found = Cleanup.Find(rules, inUse, DateTime.UtcNow);
            var errors = found.Select(c => Cleanup.Recycle(c, inUse)).OfType<string>().ToList();
            var w = Out();
            w.WriteLine($"found {found.Count}, moved to Recycle Bin {found.Count - errors.Count}, freed {L.Bytes(found.Sum(c => c.Bytes))}");
            foreach (var g in errors.GroupBy(e => e)) w.WriteLine($"  {g.Count()} x {g.Key}");
            return errors.Count == 0 ? 0 : 1;
        }
        if (args.Contains("--probe-wsl"))
        {
            // read only: agents inside running WSL distributions (a stopped one is never started)
            var w = Out();
            foreach (var a in Wsl.Scan()) w.WriteLine($"{a.Distro}  pid {a.Pid}  {a.Name}  {L.Bytes(a.RssBytes)}");
            return 0;
        }
        if (args.Contains("--ai-models"))
        {
            // the public OpenRouter model list (no key, nothing of yours is sent)
            var (models, at, warning) = new Ai().Models(refresh: true).GetAwaiter().GetResult();
            var w = Out();
            w.WriteLine(warning ?? $"{models.Count} models, {models.Count(m => m.Free)} free, fetched {at:u}");
            foreach (var m in models.Where(m => m.Free).OrderByDescending(m => m.Context).Take(5)) w.WriteLine($"  {m.Id}  {m.Context / 1000}K");
            return 0;
        }
        if (args.Length > 1 && args[0] == "--ai-test")
        {
            // one short live call with a fake summary; the key comes from the saved key or OPENROUTER_API_KEY
            if (AiKey.ApiKey is not { } k) { Out().WriteLine("no key"); return 1; }
            var r = new Ai().Explain(k, args[1], """{"agent":"Test","kind":"Agent","idle_minutes":45,"memory_mb":900,"processes":["node.exe x2"],"listening_ports":["5173 (Loopback)"],"tags":["Idle 45 min"]}""").GetAwaiter().GetResult();
            Out().WriteLine($"ok={r.Ok} {r.Seconds:0.0}s tokens={r.TokensIn}/{r.TokensOut} cost={r.Cost} cut={r.Truncated}{Environment.NewLine}{r.Text}");
            return r.Ok ? 0 : 1;
        }
        if (args.Contains("--scan-temp"))
        {
            // read only: lists what the Temporary files card would offer, moves nothing
            var found = Cleanup.Find([.. Cleanup.BuiltinRules(), .. Cleanup.UserRules(Settings.Load().TempFolders ?? [])],
                Cleanup.PathsInUse(Processes.Snapshot()), DateTime.UtcNow);
            var w = Out();
            foreach (var g in found.GroupBy(c => c.Rule))
                w.WriteLine($"{g.Key,-14} {g.Count(),5} folders {L.Bytes(g.Sum(c => c.Bytes)),7}{(g.Any(c => c.Truncated) ? "+" : "")}  oldest {g.Min(c => c.NewestUtc).ToLocalTime():yyyy-MM-dd}  in {Path.GetDirectoryName(g.First().Path)}");
            w.WriteLine($"total          {found.Count,5} folders {L.Bytes(found.Sum(c => c.Bytes)),7}");
            return 0;
        }
        if (args.Contains("--probe"))
        {
            Out().WriteLine(ToJson(Scanner.Run()));
            return 0;
        }
        if (args.Contains("--version"))
        {
            Out().WriteLine($"AgentBar {Version}\n{About}");
            return 0;
        }
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Out().WriteLine(Help);
            return 0;
        }

        using var single = new Mutex(true, @"Local\agentbar", out var first);
        if (!first) return 0;
        var settings = Settings.Load();
        L.Configure(settings.Language);
        Theme.Reload(settings.Appearance);
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            // log it and keep the strip on the taskbar instead of vanishing without a trace
            Log.Error("ui", e.Exception);
            e.Handled = true;
        };
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var watcher = new Watcher(a => ui.InvokeAsync(a).Task, a => ui.BeginInvoke(a)) { ReloadTheme = Theme.Reload };
        new StripWindow(watcher).Show();
        Screens.Watch(watcher);
        watcher.Start();
        var code = app.Run();
        watcher.Stop();
        return code;
    }

    internal static string ToJson(ScanResult scan) => JsonSerializer.Serialize(scan, new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    // limitbar-win eec98df src/LimitBar/Program.cs Out()'tan uyarlandi (MIT, THIRD_PARTY_NOTICES.md)
    /// A GUI-subsystem exe has no console of its own: borrow the parent's when stdout is not redirected.
    static TextWriter Out()
    {
        if (!Console.IsOutputRedirected && AttachConsole(-1)) Console.OutputEncoding = Encoding.UTF8;
        return new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    }

    [DllImport("kernel32")]
    static extern bool AttachConsole(int pid);
}

/// Strips on the other monitors' taskbars (Settings > show on all monitors), rebuilt when displays change.
public static class Screens
{
    static readonly List<StripWindow> extra = [];
    static Watcher? watcher;

    public static void Watch(Watcher w)
    {
        watcher = w;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Apply);
        Apply();
    }

    public static void Apply()
    {
        foreach (var s in extra) s.Close();
        extra.Clear();
        if (watcher?.Settings.AllMonitors != true) return;
        foreach (var tray in Native.SecondaryTaskbars())
        {
            var strip = new StripWindow(watcher, tray);
            strip.Show();
            extra.Add(strip);
        }
    }
}
