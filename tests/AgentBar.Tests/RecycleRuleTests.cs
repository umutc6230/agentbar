
namespace AgentBar.Tests;

public class RecycleRuleTests
{
    const long GiB = 1L << 30;

    [Fact]
    public void RefusesWhatTheRecycleBinWouldDeleteForGood()
    {
        // network / removable drives have no Recycle Bin
        Assert.NotNull(Cleanup.RecycleRefusal(DriveType.Network, false, null, 500 * GiB, 1 << 20, false));
        Assert.NotNull(Cleanup.RecycleRefusal(DriveType.Removable, false, null, 500 * GiB, 1 << 20, false));
        // "delete immediately" set for the bin
        Assert.NotNull(Cleanup.RecycleRefusal(DriveType.Fixed, true, null, 500 * GiB, 1 << 20, false));
        // size unknown
        Assert.NotNull(Cleanup.RecycleRefusal(DriveType.Fixed, false, null, 500 * GiB, 1 << 20, true));
        // larger than the bin: set limit 1 GiB, or 5 % of the volume by default
        Assert.NotNull(Cleanup.RecycleRefusal(DriveType.Fixed, false, GiB, 500 * GiB, 2 * GiB, false));
        Assert.NotNull(Cleanup.RecycleRefusal(DriveType.Fixed, false, null, 100 * GiB, 5 * GiB, false));
    }

    [Fact]
    public void AllowsAnOrdinaryFolder()
    {
        Assert.Null(Cleanup.RecycleRefusal(DriveType.Fixed, false, null, 500 * GiB, 300L << 20, false));
        Assert.Null(Cleanup.RecycleRefusal(DriveType.Fixed, false, 10 * GiB, 500 * GiB, GiB, false));
    }
}

