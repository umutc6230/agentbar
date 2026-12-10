namespace AgentBar;

/// Visual load tier for service and memory cards.
public enum LoadTier { Low, Moderate, Elevated, High }

/// Normalized load intensity and RGB tint used to render pixel radial card backgrounds.
public readonly record struct LoadSpec(double Intensity, LoadTier Tier, byte R, byte G, byte B)
{
    /// Quantized bucket (0..20) for cheap brush caching without rebuilding bitmaps every refresh.
    public int Bucket => Math.Clamp((int)Math.Round(Intensity * 20), 0, 20);
}

/// Computes RAM/CPU/GPU load intensity and renders a crisp Bayer-dithered pixel radial BGRA32 texture.
/// Lives in Core so Windows WPF and Linux/macOS Avalonia render identical pixel backgrounds.
public static class LoadGlow
{
    public const int DefaultWidth = 340;
    public const int DefaultHeight = 160;
    public const int DefaultCell = 4;

    static readonly double[,] Bayer4 =
    {
        {  0 / 16.0,  8 / 16.0,  2 / 16.0, 10 / 16.0 },
        { 12 / 16.0,  4 / 16.0, 14 / 16.0,  6 / 16.0 },
        {  3 / 16.0, 11 / 16.0,  1 / 16.0,  9 / 16.0 },
        { 15 / 16.0,  7 / 16.0, 13 / 16.0,  5 / 16.0 },
    };

    /// Computes load intensity for a background service card from RAM, VRAM, CPU, GPU and growth trend.
    public static LoadSpec ForService(SessionView s, long totalPhysical, (double Util, long Vram)? gpu, MemoryTrend? trend, bool light)
    {
        var ramMb = s.PrivateBytes / (1024.0 * 1024.0);
        var absRam = SmoothRamScore(ramMb);
        var shareScore = totalPhysical > 0 ? Math.Clamp((double)s.PrivateBytes / totalPhysical / 0.11, 0, 1) : 0;
        var vramScore = gpu is { Vram: > 0 } ? Math.Clamp(gpu.Value.Vram / (1024.0 * 1024.0) / 2048.0, 0, 1) : 0;
        var cpuScore = s.Cpu is { } cpu ? Math.Clamp(cpu / 45.0, 0, 1) : 0;
        var gpuScore = gpu is { Util: > 0 } ? Math.Clamp(gpu.Value.Util / 55.0, 0, 1) : 0;

        var raw = Math.Max(Math.Max(absRam, shareScore), Math.Max(vramScore, Math.Max(cpuScore, gpuScore)));
        if (trend is { Growing: true }) raw += 0.08;
        return FromIntensity(raw, light);
    }

    /// Computes load intensity for a RAM-hogs group card from its private bytes and share of physical RAM.
    public static LoadSpec ForMemoryGroup(MemoryGroup g, bool light)
    {
        var ramMb = g.PrivateBytes / (1024.0 * 1024.0);
        var absRam = SmoothRamScore(ramMb);
        var shareScore = Math.Clamp(g.ShareOfPhysical / 0.12, 0, 1);
        return FromIntensity(Math.Max(absRam, shareScore), light);
    }

    /// Computes load intensity from aggregate RAM bytes, optional CPU %, and optional growth flag (agent rows, leftovers).
    public static LoadSpec ForBytes(long privateBytes, long totalPhysical, double? cpu, bool growing, bool light)
    {
        var ramMb = privateBytes / (1024.0 * 1024.0);
        var absRam = SmoothRamScore(ramMb);
        var shareScore = totalPhysical > 0 ? Math.Clamp((double)privateBytes / totalPhysical / 0.11, 0, 1) : 0;
        var cpuScore = cpu is { } c ? Math.Clamp(c / 45.0, 0, 1) : 0;
        var raw = Math.Max(Math.Max(absRam, shareScore), cpuScore);
        if (growing) raw += 0.08;
        return FromIntensity(raw, light);
    }

    public static LoadSpec FromIntensity(double raw, bool light)
    {
        var intensity = Math.Clamp(raw, 0.08, 1.0);
        var tier = intensity switch
        {
            >= 0.78 => LoadTier.High,
            >= 0.55 => LoadTier.Elevated,
            >= 0.32 => LoadTier.Moderate,
            _ => LoadTier.Low,
        };
        var (r, g, b) = Palette(intensity, light);
        return new LoadSpec(intensity, tier, r, g, b);
    }

    /// Subtle load-tinted border ARGB for a card.
    public static (byte A, byte R, byte G, byte B) BorderColor(LoadSpec spec, bool light, bool emphasized = false)
    {
        var alpha = spec.Tier switch
        {
            LoadTier.High => light ? 0.42 : 0.44,
            LoadTier.Elevated => light ? 0.32 : 0.34,
            LoadTier.Moderate => light ? 0.24 : 0.25,
            _ => emphasized ? (light ? 0.22 : 0.24) : (light ? 0.14 : 0.15),
        };
        return ((byte)Math.Clamp(Math.Round(alpha * 255), 0, 255), spec.R, spec.G, spec.B);
    }

    /// Renders a premultiplied BGRA32 pixel-matrix radial glow bitmap for a card background.
    /// The radial center sits near the upper-right RAM readout and expands across the card with load intensity.
    public static byte[] RenderBgra32(LoadSpec spec, bool light, int width = DefaultWidth, int height = DefaultHeight, int cell = DefaultCell)
    {
        var buf = new byte[width * height * 4];
        var cols = Math.Max(1, width / cell);
        var rows = Math.Max(1, height / cell);

        // Base subtle card surface (matches Theme.Fg(0.035) on dark / 0.032 on light)
        var baseCh = light ? 0.0 : 255.0;
        var baseA = light ? 0.032 : 0.035;

        // Radial origin near upper-right where RAM value & sparkline live
        const double cx = 0.85;
        const double cy = 0.22;

        // Glow radius and peak opacity grow with load intensity while keeping text legible
        var radius = 0.36 + spec.Intensity * 0.70;
        var peakAlpha = light
            ? 0.09 + spec.Intensity * 0.18
            : 0.14 + spec.Intensity * 0.24;

        const double levels = 5.0;

        for (var gy = 0; gy < rows; gy++)
        {
            var ny = (gy + 0.5) / rows;
            var dy = (ny - cy) * 0.78;
            for (var gx = 0; gx < cols; gx++)
            {
                var nx = (gx + 0.5) / cols;
                var dx = (nx - cx) * 1.12;
                var dist = Math.Sqrt(dx * dx + dy * dy);
                var t = Math.Clamp(1.0 - dist / radius, 0.0, 1.0);
                var falloff = t * t * (1.25 - 0.25 * t);

                // Ordered Bayer 4x4 dithering into discrete pixel brightness steps
                var scaled = falloff * levels;
                var q = Math.Floor(scaled);
                var frac = scaled - q;
                var dither = Bayer4[gy & 3, gx & 3];
                var step = Math.Clamp((q + (frac > dither ? 1.0 : 0.0)) / levels, 0.0, 1.0);

                var bodyGlowA = step * peakAlpha;
                var grooveGlowA = bodyGlowA * 0.22;

                var bodyPixel = CompositePremul(baseCh, baseA, spec.R, spec.G, spec.B, bodyGlowA);
                var groovePixel = CompositePremul(baseCh, baseA, spec.R, spec.G, spec.B, grooveGlowA);

                var y0 = gy * cell;
                var x0 = gx * cell;
                var y1 = Math.Min(height, y0 + cell);
                var x1 = Math.Min(width, x0 + cell);
                var grooveY = y0 + cell - 1;
                var grooveX = x0 + cell - 1;

                for (var y = y0; y < y1; y++)
                {
                    var isGrooveRow = cell >= 3 && y == grooveY;
                    var rowOff = y * width * 4;
                    for (var x = x0; x < x1; x++)
                    {
                        var p = isGrooveRow || (cell >= 3 && x == grooveX) ? groovePixel : bodyPixel;
                        var off = rowOff + x * 4;
                        buf[off] = p.B;
                        buf[off + 1] = p.G;
                        buf[off + 2] = p.R;
                        buf[off + 3] = p.A;
                    }
                }
            }
        }
        return buf;
    }

    static double SmoothRamScore(double mb) => mb switch
    {
        <= 0 => 0.0,
        <= 150 => 0.18 * (mb / 150.0),
        <= 512 => 0.18 + 0.30 * ((mb - 150.0) / 362.0),
        <= 1024 => 0.48 + 0.24 * ((mb - 512.0) / 512.0),
        <= 1536 => 0.72 + 0.16 * ((mb - 1024.0) / 512.0),
        <= 2048 => 0.88 + 0.12 * ((mb - 1536.0) / 512.0),
        _ => 1.0,
    };

    static (byte R, byte G, byte B) Palette(double t, bool light)
    {
        // Multi-stop heat palette: cool teal -> warm amber -> vivid orange-coral -> hot crimson
        (double Stop, byte R, byte G, byte B)[] stops = light
            ? [
                (0.00, 0x0D, 0x94, 0x88),
                (0.36, 0xD9, 0x77, 0x06),
                (0.70, 0xEA, 0x58, 0x0C),
                (1.00, 0xDC, 0x26, 0x26),
              ]
            : [
                (0.00, 0x18, 0xB4, 0xC4),
                (0.36, 0xFF, 0xA8, 0x18),
                (0.70, 0xFF, 0x62, 0x26),
                (1.00, 0xFF, 0x3B, 0x30),
              ];

        for (var i = 0; i < stops.Length - 1; i++)
        {
            var a = stops[i];
            var b = stops[i + 1];
            if (t <= b.Stop)
            {
                var u = (t - a.Stop) / Math.Max(0.0001, b.Stop - a.Stop);
                return (Lerp(a.R, b.R, u), Lerp(a.G, b.G, u), Lerp(a.B, b.B, u));
            }
        }
        var last = stops[^1];
        return (last.R, last.G, last.B);
    }

    static byte Lerp(byte a, byte b, double u) => (byte)Math.Clamp(Math.Round(a + (b - a) * u), 0, 255);

    static (byte B, byte G, byte R, byte A) CompositePremul(double baseCh, double baseA, byte r, byte g, byte b, double glowA)
    {
        // Porter-Duff source-over: glow over base, output premultiplied BGRA
        var outA = glowA + baseA * (1.0 - glowA);
        if (outA <= 0.0001) return (0, 0, 0, 0);
        var inv = 1.0 - glowA;
        var pr = r * glowA + baseCh * baseA * inv;
        var pg = g * glowA + baseCh * baseA * inv;
        var pb = b * glowA + baseCh * baseA * inv;
        return (
            (byte)Math.Clamp(Math.Round(pb), 0, 255),
            (byte)Math.Clamp(Math.Round(pg), 0, 255),
            (byte)Math.Clamp(Math.Round(pr), 0, 255),
            (byte)Math.Clamp(Math.Round(outA * 255.0), 0, 255)
        );
    }
}
