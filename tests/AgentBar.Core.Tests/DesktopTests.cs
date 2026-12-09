using AgentBar.Desktop;
using Xunit;

namespace AgentBar.Core.Tests;

public sealed class DesktopTests
{
    [Fact]
    public void FindsTheWindowOfAProcessInWmctrlOutput()
    {
        const string list = "0x04600003  0 4242   host  Terminal - claude\n0x05200007  0 777    host  Editor\n";
        Assert.Equal("0x04600003", Native.WindowOf(list, 4242));
        Assert.Equal("0x05200007", Native.WindowOf(list, 777));
        Assert.Null(Native.WindowOf(list, 42));
    }

    [Fact]
    public void AutostartEntriesStartThisBinary()
    {
        var entry = Login.DesktopEntry("/opt/agent bar/agentbar");
        Assert.Contains("Exec=\"/opt/agent bar/agentbar\"", entry);
        Assert.Contains("Type=Application", entry);
        var plist = Login.Plist("/Applications/A&B/agentbar");
        Assert.Contains("<string>/Applications/A&amp;B/agentbar</string>", plist);
        Assert.Contains("<key>RunAtLoad</key><true/>", plist);
    }

    [Fact]
    public void ThemePreferenceBeatsTheSystem()
    {
        Assert.True(Look.UsesLight("light", systemLight: false));
        Assert.False(Look.UsesLight("dark", systemLight: true));
        Assert.True(Look.UsesLight(null, systemLight: true));
    }
}
