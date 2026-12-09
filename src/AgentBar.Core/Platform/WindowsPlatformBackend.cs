namespace AgentBar;

public sealed class WindowsPlatformBackend : IPlatformBackend
{
    static readonly HashSet<string> ProtectedImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "smss.exe", "csrss.exe", "wininit.exe", "services.exe",
        "lsass.exe", "lsaiso.exe", "winlogon.exe", "fontdrvhost.exe", "dwm.exe",
        "explorer.exe", "svchost.exe", "memory compression", "secure system",
    };

    public string Name => "Windows";

    public string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agentbar");

    public string ConfigDirectory => DataDirectory;

    public bool IsProtectedSystemImage(string image) => ProtectedImages.Contains(image);

    public List<ProcInfo> SnapshotProcesses() => Processes.WindowsSnapshot();

    public ProcDetail? ReadProcessDetails(ProcId id) => ProcDetails.WindowsRead(id);

    public List<Endpoint> SnapshotPorts() => Ports.WindowsSnapshot();

    public SystemMemory ReadSystemMemory() => SystemMemory.WindowsRead();

    public bool IsElevated(ProcId id) => Security.WindowsIsElevated(id);

    public bool RequestGentleClose(ProcId id) => false;

    public bool ForceTerminate(ProcId id) => false;
}
