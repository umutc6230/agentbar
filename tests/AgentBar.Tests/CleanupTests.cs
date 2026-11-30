using System.Diagnostics;

namespace AgentBar.Tests;

[Collection("audit")]
public class CleanupTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "agentbar-cleanup-" + Guid.NewGuid().ToString("N"));
    readonly string outside = Path.Combine(Path.GetTempPath(), "agentbar-outside-" + Guid.NewGuid().ToString("N"));
    readonly string oldAudit = Audit.Path;
    static readonly DateTime TwoDaysAgo = DateTime.UtcNow.AddDays(-2);

    public CleanupTests()
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        Audit.Path = Path.Combine(root, "..", "agentbar-cleanup-audit-" + Guid.NewGuid().ToString("N") + ".jsonl");
    }

    public void Dispose()
    {
        Audit.Path = oldAudit;
        foreach (var d in new[] { root, outside })
            try { Directory.Delete(d, true); } catch (Exception) { }
    }

    string Old(string name, string? file = "data.bin")
    {
        var d = Path.Combine(root, name);
        Directory.CreateDirectory(d);
        if (file != null)
        {
            var f = Path.Combine(d, file);
            File.WriteAllBytes(f, new byte[4096]);
            File.SetLastWriteTimeUtc(f, TwoDaysAgo);
        }
        Directory.SetLastWriteTimeUtc(d, TwoDaysAgo);
        return d;
    }

    Cleanup.Rule Rule => new("test", root, "*");

    [Fact]
    public void OnlyOldUnusedPlainFoldersAreCandidates()
    {
        var old = Old("playwright_chromiumdev_profile-old");
        var fresh = Path.Combine(root, "fresh");
        Directory.CreateDirectory(fresh);
        File.WriteAllText(Path.Combine(fresh, "x"), "new");
        var repo = Old("repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.SetLastWriteTimeUtc(repo, TwoDaysAgo);
        var used = Old("used-by-a-process");

        var found = Cleanup.Find([Rule], new HashSet<string> { Path.Combine(used, "cli.js").ToLowerInvariant() }, DateTime.UtcNow);

        var c = Assert.Single(found);
        Assert.Equal(old, c.Path);
        Assert.Equal(4096, c.Bytes);
        Assert.Equal(root, c.Root);
    }

    [Fact]
    public void JunctionsAreNeverCandidatesNorFollowed()
    {
        File.WriteAllBytes(Path.Combine(outside, "precious.txt"), new byte[100]);
        var link = Path.Combine(root, "link-to-outside");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false })!)
            p.WaitForExit();
        Assert.True(Directory.Exists(link));

        Assert.Empty(Cleanup.Find([Rule], new HashSet<string>(), DateTime.UtcNow.AddDays(10)));
        Assert.NotNull(Cleanup.Check(link, root, new HashSet<string>()));
        Assert.True(File.Exists(Path.Combine(outside, "precious.txt")));
    }

    [Fact]
    public void PathsOutsideTheRootAreRefused()
    {
        Assert.NotNull(Cleanup.Check(outside, root, new HashSet<string>()));
        Assert.NotNull(Cleanup.Check(Path.Combine(root, "..", Path.GetFileName(outside)), root, new HashSet<string>()));
        Assert.NotNull(Cleanup.Check(root, root, new HashSet<string>()));   // never the root itself
    }

    [Fact]
    public void RecycleMovesTheFolderAwayAndAudits()
    {
        var old = Old("puppeteer_dev_profile-test");
        var c = Assert.Single(Cleanup.Find([Rule], new HashSet<string>(), DateTime.UtcNow));
        Assert.Null(Cleanup.Recycle(c, new HashSet<string>()));
        Assert.False(Directory.Exists(old));
        Assert.Contains(Audit.Read(), e => e.Action == "recycle" && e.Result == "Success");
    }

    [Fact]
    public void RecycleChecksAgainAndRefusesAFolderNowInUse()
    {
        var old = Old("npx-cache-entry");
        var c = Assert.Single(Cleanup.Find([Rule], new HashSet<string>(), DateTime.UtcNow));
        var nowUsed = new HashSet<string> { Path.Combine(old, "node_modules", "server.js").ToLowerInvariant() };
        Assert.NotNull(Cleanup.Recycle(c, nowUsed));
        Assert.True(Directory.Exists(old));
    }

    [Fact]
    public void ThisMachineScanIsSafeToRun()
    {
        var found = Cleanup.Find(Cleanup.BuiltinRules(), Cleanup.PathsInUse(Processes.Snapshot()), DateTime.UtcNow);
        Assert.All(found, c => Assert.True(DateTime.UtcNow - c.NewestUtc >= Cleanup.MinAge));
        Assert.All(found, c => Assert.StartsWith(c.Root.TrimEnd('\\'), c.Path, StringComparison.OrdinalIgnoreCase));
    }
}
