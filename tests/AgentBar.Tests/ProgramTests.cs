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

    [Theory]
    [InlineData(null, "tr-TR", true)]
    [InlineData(null, "en-GB", false)]
    [InlineData(null, "de-DE", false)]
    [InlineData("tr", "en-US", true)]
    [InlineData("en", "tr-TR", false)]
    [InlineData("unknown", "tr-TR", true)]
    public void LanguagePreferenceUsesWindowsAsTheDefault(string? preference, string windowsLanguage, bool turkish) =>
        Assert.Equal(turkish, L.UsesTurkish(preference, System.Globalization.CultureInfo.GetCultureInfo(windowsLanguage)));
}
