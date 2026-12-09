using System.Runtime.CompilerServices;

namespace AgentBar.Core.Tests;

static class TestLogPath
{
    /// Tests never write to the user's real error log.
    [ModuleInitializer]
    internal static void Init() =>
        global::AgentBar.Log.Path = Path.Combine(Path.GetTempPath(), "agentbar-test-logs", Guid.NewGuid().ToString("N"), "agentbar.log");
}
