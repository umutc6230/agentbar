namespace AgentBar;

/// Platform-specific system backend for process, port, memory, and safe termination operations.
public interface IPlatformBackend
{
    string Name { get; }
    string DataDirectory { get; }
    string ConfigDirectory { get; }

    List<ProcInfo> SnapshotProcesses();
    ProcDetail? ReadProcessDetails(ProcId id);
    List<Endpoint> SnapshotPorts();
    SystemMemory ReadSystemMemory();
    bool IsElevated(ProcId id);
    /// Asks the target to exit on its own (window close, Ctrl+C or SIGTERM). <paramref name="tree"/> is everything the
    /// plan may touch; <paramref name="helperExe"/> is our own exe for the Windows Ctrl+C helper.
    bool RequestGentleClose(ProcId target, IReadOnlyList<ProcId> tree, string? helperExe = null);
    /// Ends the process at once, but only if it is still the same process (creation time).
    bool ForceTerminate(ProcId id);
    /// Runs as another OS user (Unix: a different real uid). Windows uses the session id instead.
    bool OwnedByOtherUser(ProcId id);
    bool IsProtectedSystemImage(string image);
}

public static class PlatformBackend
{
    static IPlatformBackend? _override;
    static readonly Lazy<IPlatformBackend> _default = new(CreateDefault);

    public static IPlatformBackend Current => _override ?? _default.Value;

    /// Allows tests to substitute a deterministic platform backend.
    internal static IDisposable Use(IPlatformBackend backend)
    {
        var previous = _override;
        _override = backend;
        return new Scope(previous);
    }

    static IPlatformBackend CreateDefault()
    {
        if (OperatingSystem.IsWindows()) return new WindowsPlatformBackend();
        if (OperatingSystem.IsLinux()) return new LinuxPlatformBackend();
        if (OperatingSystem.IsMacOS()) return new MacOsPlatformBackend();
        throw new PlatformNotSupportedException($"Unsupported OS: {Environment.OSVersion}");
    }

    sealed class Scope(IPlatformBackend? previous) : IDisposable
    {
        public void Dispose() => _override = previous;
    }
}
