using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AgentBar;

/// Rule-based observations inside agent trees (PRD FR-G01). Information only: not a malware verdict.
public static partial class Security
{
    static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase) { "powershell.exe", "pwsh.exe", "pwsh" };
    static readonly ConcurrentDictionary<ProcId, (bool Elevated, bool Encoded)> Cache = new();

    ///Elevation and startup command line never change for a given (Pid, CreateTime): inspect once per process lifetime.
    public static (bool Elevated, bool Encoded) Inspect(ProcInfo p) =>
        Cache.GetOrAdd(p.Id, _ =>
        {
            var elevated = PlatformBackend.Current.IsElevated(p.Id);
            var encoded = Shells.Contains(p.Image) && ProcDetails.Read(p.Id)?.CommandLine is { } cmd && EncodedCommand(cmd);
            return (elevated, encoded);
        });

    /// Drops cached entries of processes no longer in the live snapshot so the dictionary stays bounded.
    public static void Prune(IReadOnlyList<ProcInfo> alive)
    {
        if (Cache.IsEmpty) return;
        var liveIds = alive.Select(p => p.Id).ToHashSet();
        foreach (var id in Cache.Keys)
            if (!liveIds.Contains(id)) Cache.TryRemove(id, out _);
    }

    internal static int CachedCount => Cache.Count;

    /// -e, -ec, -enc, -encodedcommand (any prefix PowerShell accepts), with - or /.
    public static bool EncodedCommand(string commandLine) => Encoded().IsMatch(commandLine);

    [GeneratedRegex(@"(?i)(?:^|\s)[-/]e(?:n(?:c(?:o(?:d(?:e(?:d(?:c(?:o(?:m(?:m(?:a(?:n(?:d)?)?)?)?)?)?)?)?)?)?)?)?|c)?\s+[A-Za-z0-9+/=]{8,}")]
    private static partial Regex Encoded();

    /// True when the process token is elevated. Unknown (no access) counts as not elevated: an elevated process we
    /// cannot open is reported by the access-denied path instead.
    public static bool IsElevated(int pid) => PlatformBackend.Current.IsElevated(new ProcId(pid, 0));

    internal static bool WindowsIsElevated(ProcId id)
    {
        var pid = id.Pid;
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(h, 0x0008 /* TOKEN_QUERY */, out var token)) return false;
            try
            {
                return GetTokenInformation(token, 20 /* TokenElevation */, out var elevation, 4, out _) && elevation != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(h);
        }
    }

    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("advapi32", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int length, out int returned);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
}
