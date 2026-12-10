using Xunit;

namespace AgentBar.Core.Tests;

public class LoadGlowTests
{
    static SessionView Service(long ramMb, double? cpu = 0) => new(
        "svc:100:1", "svc", "Test Service", AgentKind.Service, false, 100, DateTime.UtcNow.AddMinutes(-5),
        null, cpu, ramMb * 1024L * 1024L, ramMb * 1024L * 1024L, [], []);

    [Fact]
    public void ServiceRamScalesAcrossTiers()
    {
        const long total16G = 16L * 1024 * 1024 * 1024;
        var low = LoadGlow.ForService(Service(80), total16G, null, null, light: false);
        var mid = LoadGlow.ForService(Service(611), total16G, null, null, light: false);
        var high = LoadGlow.ForService(Service(1536), total16G, null, null, light: false);

        Assert.Equal(LoadTier.Low, low.Tier);
        Assert.Equal(LoadTier.Moderate, mid.Tier);
        Assert.Equal(LoadTier.High, high.Tier);
        Assert.True(low.Intensity < mid.Intensity && mid.Intensity < high.Intensity);
        Assert.True(high.R > high.B); // warm/red for high load
        Assert.True(low.B >= low.R);  // cool/teal for low load
    }

    [Fact]
    public void CpuVramAndGrowingTrendBoostLoad()
    {
        const long total16G = 16L * 1024 * 1024 * 1024;
        var baseSpec = LoadGlow.ForService(Service(100, cpu: 0), total16G, null, null, light: false);
        var hotCpu = LoadGlow.ForService(Service(100, cpu: 40), total16G, null, null, light: false);
        var heavyVram = LoadGlow.ForService(Service(100, cpu: 0), total16G, (10, 2L * 1024 * 1024 * 1024), null, light: false);
        var growing = LoadGlow.ForService(Service(400, cpu: 0), total16G, null,
            new MemoryTrend(100_000_000, TimeSpan.FromMinutes(2), 50, true, [300_000_000, 350_000_000, 400_000_000]), light: false);
        var flat = LoadGlow.ForService(Service(400, cpu: 0), total16G, null, null, light: false);

        Assert.Equal(LoadTier.High, hotCpu.Tier);
        Assert.Equal(LoadTier.High, heavyVram.Tier);
        Assert.True(hotCpu.Intensity > baseSpec.Intensity);
        Assert.True(growing.Intensity > flat.Intensity);
    }

    [Fact]
    public void MemoryGroupMapsLoadSpec()
    {
        var small = new MemoryGroup("tiny.exe", 80L * 1024 * 1024, 80L * 1024 * 1024, 0.005, [], [], null, null, null);
        var huge = new MemoryGroup("big.exe", 2200L * 1024 * 1024, 2200L * 1024 * 1024, 0.14, [], [], null, null, null);

        var sSpec = LoadGlow.ForMemoryGroup(small, light: true);
        var hSpec = LoadGlow.ForMemoryGroup(huge, light: true);

        Assert.Equal(LoadTier.Low, sSpec.Tier);
        Assert.Equal(LoadTier.High, hSpec.Tier);
        Assert.True(hSpec.Bucket > sSpec.Bucket);
    }

    [Fact]
    public void RenderBgra32ProducesValidPremultipliedRadialPixels()
    {
        var spec = LoadGlow.FromIntensity(0.9, light: false);
        var buf = LoadGlow.RenderBgra32(spec, light: false);

        Assert.Equal(LoadGlow.DefaultWidth * LoadGlow.DefaultHeight * 4, buf.Length);

        // Premultiplied alpha invariant: every RGB channel <= alpha
        for (var i = 0; i < buf.Length; i += 4)
        {
            var a = buf[i + 3];
            Assert.True(buf[i] <= a && buf[i + 1] <= a && buf[i + 2] <= a);
        }

        // Alpha near upper-right radial origin must exceed far bottom-left corner
        var hotOff = (32 * LoadGlow.DefaultWidth + 288) * 4;
        var coldOff = (148 * LoadGlow.DefaultWidth + 4) * 4;
        Assert.True(buf[hotOff + 3] > buf[coldOff + 3]);

        // High tier border is more visible than low tier border
        var highBorder = LoadGlow.BorderColor(spec, light: false);
        var lowBorder = LoadGlow.BorderColor(LoadGlow.FromIntensity(0.1, light: false), light: false);
        Assert.True(highBorder.A > lowBorder.A);
    }

    [Fact]
    public void ForBytesAndSettingsToggleWork()
    {
        const long total16G = 16L * 1024 * 1024 * 1024;
        var small = LoadGlow.ForBytes(90L * 1024 * 1024, total16G, 0, false, light: false);
        var big = LoadGlow.ForBytes(1400L * 1024 * 1024, total16G, 12, true, light: false);
        Assert.True(big.Intensity > small.Intensity);
        Assert.Equal(LoadTier.High, big.Tier);

        var legacy = Settings.Parse("""{"ProtectedImages":[],"Notifications":true}""");
        Assert.True(legacy.PixelLoadGlow);
        var disabled = Settings.Parse("""{"ProtectedImages":[],"Notifications":true,"PixelLoadGlow":false}""");
        Assert.False(disabled.PixelLoadGlow);
    }
}
