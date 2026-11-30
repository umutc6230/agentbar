using System.Diagnostics;

namespace AgentBar.Tests;

public class ProcDetailsTests
{
    [Fact]
    public void ReadsPathAndArgumentsOfOurChild()
    {
        using var child = StartPing();
        try
        {
            var info = Processes.Snapshot().Single(p => p.Pid == child.Id);
            var d = ProcDetails.Read(info.Id);

            Assert.NotNull(d);
            Assert.False(d.AccessDenied);
            Assert.Equal(Path.Combine(Environment.SystemDirectory, "PING.EXE"), d.Path, ignoreCase: true);
            Assert.EndsWith("-n 30 127.0.0.1", d.CommandLine);
        }
        finally
        {
            child.Kill();   // our own fixture process, nothing else
            child.WaitForExit();
        }
    }

    [Fact]
    public void WrongCreationTimeIsAnotherProcess()
    {
        var me = Processes.Snapshot().Single(p => p.Pid == Environment.ProcessId);
        Assert.NotNull(ProcDetails.Read(me.Id));
        Assert.Null(ProcDetails.Read(me.Id with { CreateTime = me.CreateTime + 1 }));
    }

    [Fact]
    public void ExitedProcessReadsAsGone()
    {
        using var child = StartPing();
        var id = Processes.Snapshot().Single(p => p.Pid == child.Id).Id;
        child.Kill();
        child.WaitForExit();
        Assert.Null(ProcDetails.Read(id));
    }

    [Fact]
    public void EveryProcessOnTheSystemReadsWithoutThrowing()
    {
        var results = Processes.Snapshot().Select(p => (p, d: ProcDetails.Read(p.Id))).ToList();
        // System and Idle never expose a command line; at least some processes must be readable
        Assert.Contains(results, r => r.d is { Path: not null, CommandLine: not null });
        Assert.All(results.Where(r => r.d is { AccessDenied: false, Path: not null }), r => Assert.True(Path.IsPathRooted(r.d!.Path)));
    }

    static Process StartPing() => Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1")
    {
        CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
    })!;
}

public class SecretsTests
{
    [Theory]
    [InlineData("node cli.js --api-key=sk-or-v1-abcdef1234567890", "node cli.js --api-key=***")]
    [InlineData("tool --token abc123secret --verbose", "tool --token *** --verbose")]
    [InlineData("tool --github-token=\"x y z\"", "tool --github-token=***")]
    [InlineData("curl -H \"Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.abc\"", "curl -H \"Authorization: Bearer ***\"")]
    [InlineData("run ghp_ABCDEFGHIJKLMNOPQRSTUVWXYZ0123", "run ghp_***")]
    [InlineData("x sk-ant-api03-AAAABBBBCCCC", "x sk-ant-***")]
    [InlineData("git clone https://me:hunter2@github.com/a/b", "git clone https://me:***@github.com/a/b")]
    [InlineData("powershell -EncodedCommand SQBFAFgAIAAoAE4AZQB3AC0ATwBiAGoAZQBjAHQAIABOAGUAdAA=", "powershell -EncodedCommand ***")]
    public void MasksCredentials(string input, string expected) => Assert.Equal(expected, Secrets.Mask(input));

    [Theory]
    [InlineData(@"""C:\Program Files\nodejs\node.exe"" C:\Users\u\AppData\Roaming\npm\node_modules\@openai\codex\bin\codex.js")]
    [InlineData("python -m http.server 8000 --bind 127.0.0.1")]
    [InlineData("npx -y @modelcontextprotocol/server-filesystem C:\\work --monkey=banana")]
    public void LeavesOrdinaryCommandLinesAlone(string input) => Assert.Equal(input, Secrets.Mask(input));
}
