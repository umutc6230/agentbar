namespace AgentBar.Tests;

public class ProgramTests
{
    [Fact]
    public void HelpAndVersionCarryTheProductOwner()
    {
        Assert.Contains("Product Owner: Umut Çelik", Program.About);
        Assert.Contains("https://x.com/umutc6230", Program.About);
        Assert.Contains("https://github.com/umutc6230", Program.About);
        Assert.Contains(Program.About, Program.Help);
    }

    [Fact]
    public void VersionComesFromTheAssembly() => Assert.Equal("0.1.0", Program.Version);
}
