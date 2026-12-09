using System.Text.Json;
using Avalonia;

namespace AgentBar.Desktop;

public static class Program
{
    public const string Version = "0.1.0";

    [STAThread]
    public static int Main(string[] args)
    {
        Log.CatchUnhandled();
        var settings = Settings.Load();
        L.Configure(settings.Language);

        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "--version" or "-v":
                    Console.WriteLine($"AgentBar {Version} ({PlatformBackend.Current.Name})");
                    Console.WriteLine("Product Owner: Umut Çelik · https://x.com/umutc6230 · https://github.com/umutc6230");
                    return 0;

                case "--help" or "-h":
                    PrintHelp();
                    return 0;

                case "--probe":
                    return RunProbe(settings);

                case "--mcp":
                    return McpServer.RunStdio(Version);

                case "--hook":
                    Hooks.Receive(Console.In);
                    return 0;

                case "--install-hook" or "--uninstall-hook":
                    // every agent with a hook format we know; each settings file is backed up first
                    // agents whose config folder exists (Claude Code always), so no folder is made for a tool that is not used
                    foreach (var t in HookInstaller.Targets.Where(t => t.Id == "claude" || Directory.Exists(Path.GetDirectoryName(t.Path))))
                        Console.WriteLine(args[0] == "--install-hook"
                            ? HookInstaller.Install(t, Environment.ProcessPath ?? "agentbar")
                            : HookInstaller.Uninstall(t));
                    return 0;
            }
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    static int RunProbe(Settings settings)
    {
        var scan = Scanner.Run(settings.Signatures(), cpuIntervalMs: 500);
        var payload = new
        {
            platform = PlatformBackend.Current.Name,
            version = Version,
            scannedUtc = scan.AtUtc,
            system = scan.System,
            sessions = scan.Sessions,
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    static void PrintHelp()
    {
        Console.WriteLine($"""
            AgentBar {Version} ({PlatformBackend.Current.Name})
            AI coding agent process, port, RAM and residue monitor.

            Usage:
              agentbar              Start the menu bar / system tray monitor
              agentbar --probe      Scan once and print redacted JSON to stdout
              agentbar --mcp        Start the read-only stdio MCP server (ports, RAM headroom, conflicts)
              agentbar --hook       Hook receiver for Claude Code, Gemini CLI and Codex (hook JSON on stdin)
              agentbar --install-hook / --uninstall-hook
                                    Add or remove those hooks (settings files are backed up first)
              agentbar --version    Print version information
              agentbar --help       Show this help message

            Product Owner: Umut Çelik
            X:      https://x.com/umutc6230
            GitHub: https://github.com/umutc6230
            """);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
