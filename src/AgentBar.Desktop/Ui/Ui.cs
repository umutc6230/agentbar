// Avalonia port of src/AgentBar/Ui.cs: the same colours, sizes and marks, so the panel looks the same on every OS.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Styling;

namespace AgentBar.Desktop;

/// Label colours on the system's own light or dark theme (same values as the Windows build).
public static class Look
{
    public static bool Light { get; private set; }

    internal static bool UsesLight(string? preference, bool systemLight) => preference switch
    {
        "light" => true,
        "dark" => false,
        _ => systemLight,
    };

    public static void Reload(string? preference)
    {
        var system = Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Light;
        Light = UsesLight(preference, system);
        if (Application.Current is { } app) app.RequestedThemeVariant = Light ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    public static IBrush Fg(double alpha) => Solid(Color.FromArgb((byte)(alpha * 255),
        (byte)(Light ? 0 : 255), (byte)(Light ? 0 : 255), (byte)(Light ? 0 : 255)));

    public static IBrush Primary => Fg(Light ? 0.85 : 0.92);
    public static IBrush Secondary => Fg(0.55);
    public static IBrush Tertiary => Fg(Light ? 0.48 : 0.36);
    public static IBrush Hot => Solid(Light ? Color.FromRgb(0xFF, 0x3B, 0x30) : Color.FromRgb(0xFF, 0x45, 0x3A));
    public static IBrush Warn => Solid(Light ? Color.FromRgb(0xC9, 0x6A, 0x00) : Color.FromRgb(0xFF, 0x9F, 0x0A));
    public static IBrush Accent => Solid(Light ? Color.FromRgb(0x00, 0x7A, 0xFF) : Color.FromRgb(0x0A, 0x84, 0xFF));
    public static IBrush Good => Solid(Light ? Color.FromRgb(0x1E, 0x8E, 0x3E) : Color.FromRgb(0x30, 0xD1, 0x58));
    public static IBrush Claude => Solid(Color.FromRgb(0xD9, 0x77, 0x57));

    public static IBrush Tint(IBrush brush, double alpha) => brush is ISolidColorBrush s
        ? Solid(Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), s.Color.R, s.Color.G, s.Color.B))
        : Fg(alpha);

    static readonly Dictionary<(int Bucket, bool Light), IBrush> GlowCache = [];

    /// Cached crisp pixel-matrix radial glow brush reflecting RAM/CPU/GPU load.
    public static IBrush PixelRadialBackground(LoadSpec spec)
    {
        var key = (spec.Bucket, Light);
        if (GlowCache.TryGetValue(key, out var cached)) return cached;

        var quantized = LoadGlow.FromIntensity(spec.Bucket / 20.0, Light);
        var pixels = LoadGlow.RenderBgra32(quantized, Light);
        var bmp = new WriteableBitmap(
            new PixelSize(LoadGlow.DefaultWidth, LoadGlow.DefaultHeight),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            var srcStride = LoadGlow.DefaultWidth * 4;
            if (fb.RowBytes == srcStride)
                Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
            else
                for (var y = 0; y < LoadGlow.DefaultHeight; y++)
                    Marshal.Copy(pixels, y * srcStride, fb.Address + y * fb.RowBytes, srcStride);
        }
        var brush = new ImageBrush(bmp)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = AlignmentX.Right,
            AlignmentY = AlignmentY.Top,
        };
        GlowCache[key] = brush;
        return brush;
    }

    /// Subtle load-tinted border brush paired with PixelRadialBackground.
    public static IBrush LoadBorder(LoadSpec spec, bool emphasized = false)
    {
        var (a, r, g, b) = LoadGlow.BorderColor(spec, Light, emphasized);
        return Solid(Color.FromArgb(a, r, g, b));
    }

    public static IBrush PanelBackground => Solid(Light ? Color.FromArgb(0xF0, 0xF3, 0xF3, 0xF3) : Color.FromArgb(0xF0, 0x24, 0x24, 0x27));
    public static IBrush PanelBorder => Light ? Fg(0.14) : Fg(0.22);

    /// Fluent's overlay scroll bars are already thin; keep auto-hide on so they stay subtle across platforms.
    internal static void StyleScrolling(ScrollViewer viewer) => viewer.AllowAutoHide = true;

    // Segoe UI on Windows, the system UI font elsewhere (Avalonia falls back along the list)
    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI, SF Pro Text, Helvetica Neue, Inter, Ubuntu, Cantarell, Noto Sans, DejaVu Sans");

    static IBrush Solid(Color c) => new ImmutableSolidColorBrush(c);

    public static TextBlock Text(string text, double size, IBrush fg, FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = fg, FontFamily = Font, FontWeight = weight ?? FontWeight.Normal,
    };

    public static T With<T>(this T t, Action<T> a) { a(t); return t; }

    public static void Open(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else Process.Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [url]);
        }
        catch (Exception e) { Log.Error("open", e); }
    }

    public static Control Spinner(double size, IBrush brush) => new SpinnerControl(size, brush);

    /// Compact inline sparkline for memory trend history (needs >= 3 samples).
    public static Control Sparkline(IReadOnlyList<long> samples, IBrush stroke, double width = 34, double height = 11)
    {
        var min = samples.Min();
        var max = samples.Max();
        var span = Math.Max(1.0, max - min);
        var pts = new Points();
        for (var i = 0; i < samples.Count; i++)
        {
            var x = samples.Count == 1 ? width : (double)i / (samples.Count - 1) * width;
            var y = max == min ? height / 2.0 : height - 1 - ((samples[i] - min) / span) * (height - 2);
            pts.Add(new Point(x, y));
        }
        return new Polyline
        {
            Points = pts, Stroke = stroke, StrokeThickness = 1.4,
            StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round,
            Width = width, Height = height, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// Thin progress bar: a sliding shimmer when indeterminate, a capsule Track when determinate.
    public static Control AnimatedProgressBar(double? fraction, double height, IBrush fill) =>
        fraction is { } f ? new Track(Math.Max(0.08, Math.Clamp(f, 0, 1)), height, fill) : new ShimmerBar(height, fill);
}

/// The WPF names the ported pages use, mapped onto Avalonia.
public static class FontWeights
{
    public static readonly FontWeight Normal = FontWeight.Normal, Medium = FontWeight.Medium,
        SemiBold = FontWeight.SemiBold, Bold = FontWeight.Bold;
}

public static class Cursors
{
    public static readonly Cursor Hand = new(StandardCursorType.Hand), Arrow = new(StandardCursorType.Arrow);
}

public static class WpfCompat
{
    /// WPF keeps Text and adds runs after it; Avalonia draws either Text or Inlines, so move the text into a run first.
    public static void AddRun(this TextBlock t, Run run)
    {
        t.Inlines ??= [];
        if (t.Inlines.Count == 0 && !string.IsNullOrEmpty(t.Text))
        {
            var text = t.Text;
            t.Text = null;
            t.Inlines.Add(new Run(text));
        }
        t.Inlines.Add(run);
    }

    public static void ScrollToVerticalOffset(this ScrollViewer v, double y) => v.Offset = new Vector(v.Offset.X, y);
}

/// Agent marks (24x24 viewBox, single path); the same data as the Windows build (see Ui.cs there for sources).
public static class Marks
{
    static readonly Dictionary<string, string> Data = new()
    {
        ["claude-code"] = "F1 m4.7144 15.9555 4.7174-2.6471.079-.2307-.079-.1275h-.2307l-.7893-.0486-2.6956-.0729-2.3375-.0971-2.2646-.1214-.5707-.1215-.5343-.7042.0546-.3522.4797-.3218.686.0608 1.5179.1032 2.2767.1578 1.6514.0972 2.4468.255h.3886l.0546-.1579-.1336-.0971-.1032-.0972L6.973 9.8356l-2.55-1.6879-1.3356-.9714-.7225-.4918-.3643-.4614-.1578-1.0078.6557-.7225.8803.0607.2246.0607.8925.686 1.9064 1.4754 2.4893 1.8336.3643.3035.1457-.1032.0182-.0728-.164-.2733-1.3539-2.4467-1.445-2.4893-.6435-1.032-.17-.6194c-.0607-.255-.1032-.4674-.1032-.7285L6.287.1335 6.6997 0l.9957.1336.419.3642.6192 1.4147 1.0018 2.2282 1.5543 3.0296.4553.8985.2429.8318.091.255h.1579v-.1457l.1275-1.706.2368-2.0947.2307-2.6957.0789-.7589.3764-.9107.7468-.4918.5828.2793.4797.686-.0668.4433-.2853 1.8517-.5586 2.9021-.3643 1.9429h.2125l.2429-.2429.9835-1.3053 1.6514-2.0643.7286-.8196.85-.9046.5464-.4311h1.0321l.759 1.1293-.34 1.1657-1.0625 1.3478-.8804 1.1414-1.2628 1.7-.7893 1.36.0729.1093.1882-.0183 2.8535-.607 1.5421-.2794 1.8396-.3157.8318.3886.091.3946-.3278.8075-1.967.4857-2.3072.4614-3.4364.8136-.0425.0304.0486.0607 1.5482.1457.6618.0364h1.621l3.0175.2247.7892.522.4736.6376-.079.4857-1.2142.6193-1.6393-.3886-3.825-.9107-1.3113-.3279h-.1822v.1093l1.0929 1.0686 2.0035 1.8092 2.5075 2.3314.1275.5768-.3218.4554-.34-.0486-2.2039-1.6575-.85-.7468-1.9246-1.621h-.1275v.17l.4432.6496 2.3436 3.5214.1214 1.0807-.17.3521-.6071.2125-.6679-.1214-1.3721-1.9246L14.38 17.959l-1.1414-1.9428-.1397.079-.674 7.2552-.3156.3703-.7286.2793-.6071-.4614-.3218-.7468.3218-1.4753.3886-1.9246.3157-1.53.2853-1.9004.17-.6314-.0121-.0425-.1397.0182-1.4328 1.9672-2.1796 2.9446-1.7243 1.8456-.4128.164-.7164-.3704.0667-.6618.4008-.5889 2.386-3.0357 1.4389-1.882.929-1.0868-.0062-.1579h-.0546l-6.3385 4.1164-1.1293.1457-.4857-.4554.0608-.7467.2307-.2429 1.9064-1.3114Z",
        ["gemini"] = "F1 M11.04 19.32Q12 21.51 12 24q0-2.49.93-4.68.96-2.19 2.58-3.81t3.81-2.55Q21.51 12 24 12q-2.49 0-4.68-.93a12.3 12.3 0 0 1-3.81-2.58 12.3 12.3 0 0 1-2.58-3.81Q12 2.49 12 0q0 2.49-.96 4.68-.93 2.19-2.55 3.81a12.3 12.3 0 0 1-3.81 2.58Q2.49 12 0 12q2.49 0 4.68.96 2.19.93 3.81 2.55t2.55 3.81",
        ["codex"] = "F1 M22.2819 9.8211a5.9847 5.9847 0 0 0-.5157-4.9108 6.0462 6.0462 0 0 0-6.5098-2.9A6.0651 6.0651 0 0 0 4.9807 4.1818a5.9847 5.9847 0 0 0-3.9977 2.9 6.0462 6.0462 0 0 0 .7427 7.0966 5.98 5.98 0 0 0 .511 4.9107 6.051 6.051 0 0 0 6.5146 2.9001A5.9847 5.9847 0 0 0 13.2599 24a6.0557 6.0557 0 0 0 5.7718-4.2058 5.9894 5.9894 0 0 0 3.9977-2.9001 6.0557 6.0557 0 0 0-.7475-7.0729zm-9.022 12.6081a4.4755 4.4755 0 0 1-2.8764-1.0408l.1419-.0804 4.7783-2.7582a.7948.7948 0 0 0 .3927-.6813v-6.7369l2.02 1.1686a.071.071 0 0 1 .038.052v5.5826a4.504 4.504 0 0 1-4.4945 4.4944zm-9.6607-4.1254a4.4708 4.4708 0 0 1-.5346-3.0137l.142.0852 4.783 2.7582a.7712.7712 0 0 0 .7806 0l5.8428-3.3685v2.3324a.0804.0804 0 0 1-.0332.0615L9.74 19.9502a4.4992 4.4992 0 0 1-6.1408-1.6464zM2.3408 7.8956a4.485 4.485 0 0 1 2.3655-1.9728V11.6a.7664.7664 0 0 0 .3879.6765l5.8144 3.3543-2.0201 1.1685a.0757.0757 0 0 1-.071 0l-4.8303-2.7865A4.504 4.504 0 0 1 2.3408 7.872zm16.5963 3.8558L13.1038 8.364 15.1192 7.2a.0757.0757 0 0 1 .071 0l4.8303 2.7913a4.4944 4.4944 0 0 1-.6765 8.1042v-5.6772a.79.79 0 0 0-.407-.667zm2.0107-3.0231l-.142-.0852-4.7735-2.7818a.7759.7759 0 0 0-.7854 0L9.409 9.2297V6.8974a.0662.0662 0 0 1 .0284-.0615l4.8303-2.7866a4.4992 4.4992 0 0 1 6.6802 4.66zM8.3065 12.863l-2.02-1.1638a.0804.0804 0 0 1-.038-.0567V6.0742a4.4992 4.4992 0 0 1 7.3757-3.4537l-.142.0805L8.704 5.459a.7948.7948 0 0 0-.3927.6813zm1.0976-2.3654l2.602-1.4998 2.6069 1.4998v2.9994l-2.5974 1.4997-2.6067-1.4997Z",
        ["grok"] = "M6.469 8.776L16.512 23h-4.464L2.005 8.776H6.47zm-.004 7.9l2.233 3.164L6.467 23H2l4.465-6.324zM22 2.582V23h-3.659V7.764L22 2.582zM22 1l-9.952 14.095-2.233-3.163L17.533 1H22z",
        ["residue"] = "F1 M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0Z M6.2 12a5.8 5.8 0 1 1 11.6 0a5.8 5.8 0 1 1 -11.6 0Z M9.4 12a2.6 2.6 0 1 0 5.2 0a2.6 2.6 0 1 0 -5.2 0Z",
        ["agentbar"] = "F1 M2.4 6a3.6 3.6 0 1 0 7.2 0a3.6 3.6 0 1 0 -7.2 0Z M14.4 18a3.6 3.6 0 1 0 7.2 0a3.6 3.6 0 1 0 -7.2 0Z " +
            "M14.4 6a3.6 3.6 0 1 0 7.2 0a3.6 3.6 0 1 0 -7.2 0Z M16.2 6a1.8 1.8 0 1 1 3.6 0a1.8 1.8 0 1 1 -3.6 0Z " +
            "M4.8 6H7.2V16.8H18V19.2H4.8Z M8 4.8H11.2V7.2H8Z",
    };

    static readonly Dictionary<string, Geometry> Cache = [];

    /// The agent's mark, or its first letter in a small rounded box when there is no licensed mark; a CLI's box
    /// carries a small "c", so Antigravity and Antigravity CLI do not look the same.
    public static Control Image(string agent, string name, double size, IBrush fill)
    {
        if (!Data.TryGetValue(agent, out var data))
        {
            var box = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 4), BorderBrush = fill,
                BorderThickness = new Thickness(1.2), VerticalAlignment = VerticalAlignment.Center,
                Child = Look.Text(name.Length > 0 ? name[..1].ToUpperInvariant() : "?", size * 0.62, fill, FontWeight.Bold)
                    .With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }),
            };
            if (!Agents.IsCli(name)) return box;
            var cli = new Grid { Width = size, Height = size, Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
            cli.Children.Add(box);
            // hangs outside the box; blue, because amber already means "waits for you"
            cli.Children.Add(Look.Text("c", size * 0.75, Look.Accent, FontWeight.Bold).With(t =>
            {
                t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Bottom;
                t.Margin = new Thickness(0, 0, -size * 0.45, -size * 0.25);
            }));
            return cli;
        }
        if (!Cache.TryGetValue(agent, out var g)) { g = Geometry.Parse(data); Cache[agent] = g; }
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = g, Fill = fill });
        return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
    }
}

/// A capsule meter: track at 16 % of the label colour, fill at least as wide as it is tall once non-zero.
public sealed class Track(double fraction, double height, IBrush fill) : Control
{
    protected override Size MeasureOverride(Size available) => new(0, height);

    public override void Render(DrawingContext dc)
    {
        var w = Bounds.Width;
        var r = height / 2;
        dc.DrawRectangle(Look.Fg(0.16), null, new Rect(0, 0, w, height), r, r);
        var fw = Math.Max(fraction > 0 ? height : 0, w * Math.Clamp(fraction, 0, 1));
        if (fw > 0) dc.DrawRectangle(fill, null, new Rect(0, 0, Math.Min(fw, w), height), r, r);
    }
}

/// Redraws every frame while on screen; phase comes from TickCount64 so a re-render never stutters.
public abstract class Animated : Control
{
    bool attached;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        Next();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false;
        base.OnDetachedFromVisualTree(e);
    }

    void Next() => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ =>
    {
        if (!attached) return;
        InvalidateVisual();
        Next();
    });
}

/// A 240-degree arc turning once every 850 ms over a faint ring.
public sealed class SpinnerControl(double size, IBrush brush) : Animated
{
    protected override Size MeasureOverride(Size available) => new(size, size);

    public override void Render(DrawingContext dc)
    {
        var stroke = Math.Max(1.6, size * 0.14);
        var c = new Point(size / 2, size / 2);
        var r = (size - stroke) / 2;
        dc.DrawEllipse(null, new Pen(Look.Fg(0.16), stroke), c, r, r);
        var start = Environment.TickCount64 % 850 / 850.0 * 2 * Math.PI - Math.PI / 2;
        var end = start + 240 * Math.PI / 180;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(c.X + r * Math.Cos(start), c.Y + r * Math.Sin(start)), false);
            ctx.ArcTo(new Point(c.X + r * Math.Cos(end), c.Y + r * Math.Sin(end)), new Size(r, r), 0, true, SweepDirection.Clockwise);
            ctx.EndFigure(false);
        }
        dc.DrawGeometry(null, new Pen(brush, stroke, lineCap: PenLineCap.Round), geo);
    }
}

/// The indeterminate bar: a 96 px soft pill sliding across a faint track every 1.2 s.
public sealed class ShimmerBar(double height, IBrush fill) : Animated
{
    protected override Size MeasureOverride(Size available) => new(0, height);

    public override void Render(DrawingContext dc)
    {
        var w = Bounds.Width;
        var r = height / 2;
        using (dc.PushClip(new RoundedRect(new Rect(0, 0, w, height), r)))
        {
            dc.DrawRectangle(Look.Fg(0.14), null, new Rect(0, 0, w, height));
            const double pill = 96;
            var x = -pill + Environment.TickCount64 % 1200 / 1200.0 * (w + pill);
            var c = fill is ISolidColorBrush s ? s.Color : Colors.DodgerBlue;
            var grad = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0), new GradientStop(c, 0.5), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1) },
            };
            dc.DrawRectangle(grad, null, new Rect(x, 0, pill, height), r, r);
        }
    }
}

/// IObservable callback without pulling in System.Reactive.
public sealed class Watch<T>(Action<T> next) : IObserver<T>
{
    public void OnNext(T value) => next(value);
    public void OnError(Exception error) { }
    public void OnCompleted() { }
}

/// WPF's small native radio button, drawn the same on every OS (Fluent's is twice the size and accent red).
public sealed class Radio : Border
{
    public object? Content { get; init; }
    public string? GroupName { get; init; }
    public IBrush Foreground { get; init; } = Look.Primary;
    public double FontSize { get; init; } = 11.5;
    bool? isChecked;
    public event EventHandler? IsCheckedChanged;

    public bool? IsChecked
    {
        get => isChecked;
        set { isChecked = value; Build(); }
    }

    public Radio()
    {
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        Focusable = true;
        PointerReleased += (_, e) => { e.Handled = true; Choose(); };
        KeyDown += (_, e) => { if (e.Key is Key.Space or Key.Enter) { e.Handled = true; Choose(); } };
        AttachedToVisualTree += (_, _) => Build();
    }

    void Choose()
    {
        if (isChecked == true) return;
        IsChecked = true;
        IsCheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    void Build()
    {
        var on = isChecked == true;
        var ring = new Border
        {
            Width = 13, Height = 13, CornerRadius = new CornerRadius(6.5), BorderThickness = new Thickness(1),
            BorderBrush = Look.Fg(on ? 0.85 : 0.6), Background = Look.Fg(0.04), VerticalAlignment = VerticalAlignment.Center,
            Child = on ? new Ellipse { Width = 5, Height = 5, Fill = Look.Primary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
        };
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { ring, Look.Text(Content?.ToString() ?? "", FontSize, Foreground).With(t => { t.Margin = new Thickness(5, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; }) },
        };
        Avalonia.Automation.AutomationProperties.SetName(this, Content?.ToString());
    }
}
