using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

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

          AgentBar.exe --version
          AgentBar.exe --help

        The taskbar strip and --probe are not built yet (see PRD.md, milestones M0 and M1).

        {About}
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--version"))
        {
            Out().WriteLine($"AgentBar {Version}\n{About}");
            return 0;
        }
        // shortcut: until the strip exists (M1) every start just prints the help
        Out().WriteLine(Help);
        return 0;
    }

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
