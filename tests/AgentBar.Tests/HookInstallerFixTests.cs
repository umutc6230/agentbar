using System.Text.Json.Nodes;

namespace AgentBar.Tests;

public class HookInstallerFixTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "agentbar-hookfix-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(dir, "settings.json");

    public HookInstallerFixTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }

    static int OurEntries(string path) =>
        JsonNode.Parse(File.ReadAllText(path))!["hooks"]!["Stop"]!.AsArray().Count(e => e!.ToJsonString().Contains("--hook"));

    [Fact]
    public void InstallingFromANewPlaceReplacesTheOldPath()
    {
        File.WriteAllText(SettingsFile, """{"theme":"dark"}""");
        HookInstaller.Install(@"C:\Old\AgentBar.exe", SettingsFile);
        Assert.Equal(@"C:\Old\AgentBar.exe", HookInstaller.InstalledExe(SettingsFile));

        HookInstaller.Install(@"D:\Portable Programlar\AgentBar\AgentBar.exe", SettingsFile);

        Assert.Equal(@"D:\Portable Programlar\AgentBar\AgentBar.exe", HookInstaller.InstalledExe(SettingsFile));
        Assert.Equal(1, OurEntries(SettingsFile));
    }

    [Fact]
    public void RecognisesTheUnixBinaryToo()
    {
        File.WriteAllText(SettingsFile, "{}");
        HookInstaller.Install("/home/u/.local/bin/agentbar", SettingsFile);
        Assert.Equal("/home/u/.local/bin/agentbar", HookInstaller.InstalledExe(SettingsFile));
        HookInstaller.Install("/home/u/.local/bin/agentbar", SettingsFile);
        Assert.Equal(1, OurEntries(SettingsFile));
        HookInstaller.Uninstall(SettingsFile);
        Assert.False(HookInstaller.Installed(SettingsFile));
    }

    [Fact]
    public void FirstBackupIsTheOriginalAndIsKept()
    {
        const string original = """{"theme":"dark"}""";
        File.WriteAllText(SettingsFile, original);
        HookInstaller.Install(@"C:\A\AgentBar.exe", SettingsFile);
        HookInstaller.Uninstall(SettingsFile);
        HookInstaller.Install(@"C:\A\AgentBar.exe", SettingsFile);

        Assert.Equal(original, File.ReadAllText(SettingsFile + ".agentbar.bak"));
        Assert.True(File.Exists(SettingsFile + ".agentbar.prev.bak"));
    }

    [Fact]
    public void LeavesSomeoneElsesHookNamedLikeUsAlone()
    {
        File.WriteAllText(SettingsFile, """{"hooks":{"Stop":[{"hooks":[{"type":"command","command":"notify-agentbar-fan --hook"}]}]}}""");
        Assert.False(HookInstaller.Installed(SettingsFile));
        HookInstaller.Install(@"C:\A\AgentBar.exe", SettingsFile);
        HookInstaller.Uninstall(SettingsFile);
        Assert.Contains("notify-agentbar-fan", File.ReadAllText(SettingsFile));
    }
}
