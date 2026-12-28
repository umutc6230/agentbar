// limitbar-win eec98df src/LimitBar/Ui.cs'ten uyarlandi (MIT, THIRD_PARTY_NOTICES.md)
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using ScrollTrack = System.Windows.Controls.Primitives.Track;
using WpfPath = System.Windows.Shapes.Path;

namespace AgentBar;

/// Label colours on the taskbar's own light or dark theme.
public static class Theme
{
    public static bool Light { get; private set; }

    internal static bool UsesLight(string? preference, bool windowsLight) => preference switch
    {
        "light" => true,
        "dark" => false,
        _ => windowsLight,
    };

    public static void Reload(string? preference) => Light = UsesLight(preference, Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1);

    public static Brush Fg(double alpha) => Solid(Color.FromArgb((byte)(alpha * 255),
        (byte)(Light ? 0 : 255), (byte)(Light ? 0 : 255), (byte)(Light ? 0 : 255)));

    public static Brush Primary => Fg(Light ? 0.85 : 0.92);
    public static Brush Secondary => Fg(0.55);
    public static Brush Tertiary => Fg(Light ? 0.48 : 0.36);   // AA-ish on both panel backgrounds
    public static Brush Hot => Solid(Light ? Color.FromRgb(0xFF, 0x3B, 0x30) : Color.FromRgb(0xFF, 0x45, 0x3A));
    public static Brush Warn => Solid(Light ? Color.FromRgb(0xC9, 0x6A, 0x00) : Color.FromRgb(0xFF, 0x9F, 0x0A));
    public static Brush Accent => Solid(Light ? Color.FromRgb(0x00, 0x7A, 0xFF) : Color.FromRgb(0x0A, 0x84, 0xFF));
    public static Brush Good => Solid(Light ? Color.FromRgb(0x1E, 0x8E, 0x3E) : Color.FromRgb(0x30, 0xD1, 0x58));
    public static Brush Claude => Solid(Color.FromRgb(0xD9, 0x77, 0x57));

    public static Brush Tint(Brush brush, double alpha)
    {
        if (brush is SolidColorBrush s)
            return Solid(Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), s.Color.R, s.Color.G, s.Color.B));
        return Fg(alpha);
    }

    static readonly Dictionary<(int Bucket, bool Light), Brush> GlowCache = [];

    /// Cached crisp pixel-matrix radial glow brush reflecting RAM/CPU/GPU load.
    public static Brush PixelRadialBackground(LoadSpec spec)
    {
        var key = (spec.Bucket, Light);
        if (GlowCache.TryGetValue(key, out var cached)) return cached;

        var quantized = LoadGlow.FromIntensity(spec.Bucket / 20.0, Light);
        var pixels = LoadGlow.RenderBgra32(quantized, Light);
        var bmp = BitmapSource.Create(
            LoadGlow.DefaultWidth, LoadGlow.DefaultHeight, 96, 96,
            PixelFormats.Pbgra32, null, pixels, LoadGlow.DefaultWidth * 4);
        bmp.Freeze();
        var brush = new ImageBrush(bmp)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = AlignmentX.Right,
            AlignmentY = AlignmentY.Top,
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        brush.Freeze();
        GlowCache[key] = brush;
        return brush;
    }

    /// Subtle load-tinted border brush paired with PixelRadialBackground.
    public static Brush LoadBorder(LoadSpec spec, bool emphasized = false)
    {
        var (a, r, g, b) = LoadGlow.BorderColor(spec, Light, emphasized);
        return Solid(Color.FromArgb(a, r, g, b));
    }

    // shortcut: a flat translucent fill, not a live acrylic blur (DWM backdrops do not work on WPF layered windows).
    public static Brush PanelBackground => HighContrast ? Surface : Solid(Light ? Color.FromArgb(0xF0, 0xF3, 0xF3, 0xF3) : Color.FromArgb(0xF0, 0x24, 0x24, 0x27));
    /// The same colour without transparency, for views that sit on any wallpaper; plain white or black in high contrast.
    public static Brush Surface => HighContrast ? (Light ? Brushes.White : Brushes.Black)
        : Solid(Light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x24, 0x24, 0x27));
    public static bool HighContrast => SystemParameters.HighContrast;
    public static Brush LoadColour(LoadSpec spec) => Solid(Color.FromRgb(spec.R, spec.G, spec.B));
    public static Brush PanelBorder => Light ? Fg(0.14) : Fg(0.22);

    internal const double ScrollBarHitWidth = 9;
    internal const double ScrollPillRestWidth = 2.0;
    internal const double ScrollPillHoverWidth = 4.0;

    internal static void StyleScrolling(ScrollViewer viewer)
    {
        if (SystemParameters.HighContrast) return;

        viewer.Template = OverlayScrollViewerTemplate();
        viewer.Loaded += (_, _) => WireOverlayScrollBar(viewer);
        if (viewer.IsLoaded) WireOverlayScrollBar(viewer);
    }

    static ControlTemplate OverlayScrollViewerTemplate()
    {
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetValue(Panel.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));

        var presenter = new FrameworkElementFactory(typeof(ScrollContentPresenter), "PART_ScrollContentPresenter");
        presenter.SetValue(ScrollContentPresenter.CanContentScrollProperty, new TemplateBindingExtension(ScrollViewer.CanContentScrollProperty));
        presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
        presenter.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ContentControl.ContentTemplateProperty));
        presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        grid.AppendChild(presenter);

        var bar = new FrameworkElementFactory(typeof(ScrollBar), "PART_VerticalScrollBar");
        bar.SetValue(ScrollBar.OrientationProperty, Orientation.Vertical);
        bar.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        bar.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);
        bar.SetValue(Panel.ZIndexProperty, 1);
        bar.SetValue(FrameworkElement.WidthProperty, ScrollBarHitWidth);
        bar.SetValue(FrameworkElement.MinWidthProperty, 0.0);
        bar.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 6, 1.0, 6));
        bar.SetValue(FrameworkElement.CursorProperty, Cursors.Arrow);
        bar.SetValue(Control.BackgroundProperty, Brushes.Transparent);
        bar.SetValue(RangeBase.MinimumProperty, 0.0);
        bar.SetValue(RangeBase.MaximumProperty, new TemplateBindingExtension(ScrollViewer.ScrollableHeightProperty));
        bar.SetValue(ScrollBar.ViewportSizeProperty, new TemplateBindingExtension(ScrollViewer.ViewportHeightProperty));
        bar.SetValue(UIElement.VisibilityProperty, new TemplateBindingExtension(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty));
        bar.SetBinding(RangeBase.ValueProperty, new Binding("VerticalOffset")
        {
            Mode = BindingMode.OneWay,
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
        });
        bar.SetValue(FrameworkElement.StyleProperty, ScrollBarStyle());
        grid.AppendChild(bar);

        return new ControlTemplate(typeof(ScrollViewer)) { VisualTree = grid };
    }

    static Style ScrollBarStyle()
    {
        var root = new FrameworkElementFactory(typeof(Grid));
        root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

        var rail = new FrameworkElementFactory(typeof(Border), "PART_Rail");
        rail.SetValue(FrameworkElement.WidthProperty, ScrollPillHoverWidth);
        rail.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        rail.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0.5, 1));
        rail.SetValue(Border.CornerRadiusProperty, new CornerRadius(ScrollPillHoverWidth / 2));
        rail.SetValue(Border.BackgroundProperty, Fg(Light ? 0.045 : 0.055));
        rail.SetValue(UIElement.OpacityProperty, 0.0);
        rail.SetValue(UIElement.IsHitTestVisibleProperty, false);
        root.AppendChild(rail);

        var track = new FrameworkElementFactory(typeof(ScrollTrack), "PART_Track");
        track.SetValue(ScrollTrack.IsDirectionReversedProperty, true);
        track.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(InitializeScrollTrack));
        root.AppendChild(track);

        var template = new ControlTemplate(typeof(ScrollBar)) { VisualTree = root };
        var style = new Style(typeof(ScrollBar));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }

    static void InitializeScrollTrack(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollTrack track) EnsureScrollTrack(track);
    }

    static Border? EnsureScrollTrack(ScrollTrack track)
    {
        if (track.Thumb != null)
            return track.Thumb.Template?.FindName("PART_Pill", track.Thumb) as Border;

        var slot = new FrameworkElementFactory(typeof(Grid));
        slot.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

        var lane = new FrameworkElementFactory(typeof(Grid));
        lane.SetValue(FrameworkElement.WidthProperty, ScrollPillHoverWidth);
        lane.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        lane.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0.5, 1));

        var pill = new FrameworkElementFactory(typeof(Border), "PART_Pill");
        pill.SetValue(FrameworkElement.WidthProperty, ScrollPillRestWidth);
        pill.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(ScrollPillHoverWidth / 2));
        pill.SetValue(Border.BackgroundProperty, Fg(0.26));
        pill.SetValue(UIElement.OpacityProperty, Light ? 0.50 : 0.48);
        lane.AppendChild(pill);
        slot.AppendChild(lane);

        var thumb = new Thumb
        {
            MinHeight = 24,
            Focusable = false,
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = slot },
        };
        track.Thumb = thumb;
        track.DecreaseRepeatButton = PageButton(ScrollBar.PageUpCommand);
        track.IncreaseRepeatButton = PageButton(ScrollBar.PageDownCommand);
        thumb.ApplyTemplate();
        return thumb.Template.FindName("PART_Pill", thumb) as Border;
    }

    static void WireOverlayScrollBar(ScrollViewer viewer)
    {
        if (viewer.Tag is string tag && tag == "overlay-wired") return;
        viewer.ApplyTemplate();
        if (viewer.Template?.FindName("PART_VerticalScrollBar", viewer) is not ScrollBar bar) return;
        viewer.Tag = "overlay-wired";

        bar.ApplyTemplate();
        var rail = bar.Template?.FindName("PART_Rail", bar) as Border;
        var track = bar.Template?.FindName("PART_Track", bar) as ScrollTrack;
        var pill = track != null ? EnsureScrollTrack(track) : null;
        var thumb = track?.Thumb;

        var restBrush = Fg(0.26);
        var hoverBrush = Fg(Light ? 0.36 : 0.40);
        var dragBrush = Fg(Light ? 0.50 : 0.54);
        var restOpacity = Light ? 0.50 : 0.48;
        var viewerOpacity = Light ? 0.82 : 0.80;
        var dragging = false;
        var wheelActive = false;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(140));

        void Animate(UIElement? el, DependencyProperty prop, double to)
        {
            if (el == null) return;
            el.BeginAnimation(prop, new DoubleAnimation(to, dur) { EasingFunction = ease });
        }

        void UpdateVisuals()
        {
            if (pill == null && track != null)
            {
                pill = EnsureScrollTrack(track);
                thumb = track.Thumb;
            }
            var barActive = dragging || bar.IsMouseOver;
            var viewerActive = barActive || wheelActive || viewer.IsMouseOver;

            if (pill != null)
            {
                pill.Background = dragging ? dragBrush : barActive ? hoverBrush : restBrush;
                Animate(pill, FrameworkElement.WidthProperty, barActive ? ScrollPillHoverWidth : ScrollPillRestWidth);
                Animate(pill, UIElement.OpacityProperty, barActive ? 1.0 : viewerActive ? viewerOpacity : restOpacity);
            }
            Animate(rail, UIElement.OpacityProperty, barActive ? 1.0 : 0.0);
        }

        var wakeTimer = new DispatcherTimer(DispatcherPriority.Background, viewer.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(900),
        };
        wakeTimer.Tick += (_, _) =>
        {
            wakeTimer.Stop();
            wheelActive = false;
            UpdateVisuals();
        };

        viewer.MouseEnter += (_, _) => UpdateVisuals();
        viewer.MouseLeave += (_, _) => UpdateVisuals();
        bar.MouseEnter += (_, _) => UpdateVisuals();
        bar.MouseLeave += (_, _) => UpdateVisuals();
        viewer.ScrollChanged += (_, e) =>
        {
            if (Math.Abs(e.VerticalChange) < 0.1) return;
            wheelActive = true;
            UpdateVisuals();
            wakeTimer.Stop();
            wakeTimer.Start();
        };
        if (thumb != null)
        {
            thumb.DragStarted += (_, _) => { dragging = true; UpdateVisuals(); };
            thumb.DragCompleted += (_, _) => { dragging = false; UpdateVisuals(); };
        }
        viewer.Unloaded += (_, _) => wakeTimer.Stop();
    }

    static RepeatButton PageButton(RoutedCommand command) => new()
    {
        Command = command,
        Focusable = false,
        Template = new ControlTemplate(typeof(RepeatButton))
        {
            VisualTree = BorderVisual(Brushes.Transparent, new Thickness(), 0),
        },
    };

    static FrameworkElementFactory BorderVisual(Brush fill, Thickness margin, double radius)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, fill);
        border.SetValue(FrameworkElement.MarginProperty, margin);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        return border;
    }
    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");

    static Brush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static TextBlock Text(string text, double size, Brush fg, FontWeight? weight = null)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, Foreground = fg, FontFamily = Font, FontWeight = weight ?? FontWeights.Normal,
        };
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    public static T With<T>(this T t, Action<T> a) { a(t); return t; }

    public static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    /// Compact inline sparkline for memory trend history (needs >= 3 samples).
    public static FrameworkElement Sparkline(IReadOnlyList<long> samples, Brush stroke, double width = 34, double height = 11)
    {
        var min = samples.Min();
        var max = samples.Max();
        var span = Math.Max(1.0, max - min);
        var pts = new PointCollection(samples.Count);
        for (var i = 0; i < samples.Count; i++)
        {
            var x = samples.Count == 1 ? width : (double)i / (samples.Count - 1) * width;
            var y = max == min ? height / 2.0 : height - 1 - ((samples[i] - min) / span) * (height - 2);
            pts.Add(new Point(x, y));
        }
        return new Polyline
        {
            Points = pts, Stroke = stroke, StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = width, Height = height, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    static readonly Geometry HourglassShape = Geometry.Parse("F1 M1 0H11V1.6H10.2C10.2 4.4 8.4 5.4 7.4 6C8.4 6.6 10.2 7.6 10.2 10.4H11V12H1V10.4H1.8C1.8 7.6 3.6 6.6 4.6 6C3.6 5.4 1.8 4.4 1.8 1.6H1Z");

    /// "Waits for you", drawn by us so it stays readable at 8 px.
    public static FrameworkElement Hourglass(double size, Brush fill) => new WpfPath
    {
        Data = HourglassShape, Fill = fill, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
    };

    /// Smoothly rotating 240-degree arc spinner; phase-synced to TickCount64 so re-renders never stutter.
    public static FrameworkElement Spinner(double size, Brush brush)
    {
        var stroke = Math.Max(1.6, size * 0.14);
        var cx = size / 2;
        var cy = size / 2;
        var r = (size - stroke) / 2;

        var track = new Ellipse
        {
            Width = size - stroke, Height = size - stroke,
            Stroke = Fg(0.16), StrokeThickness = stroke,
        };
        Canvas.SetLeft(track, stroke / 2);
        Canvas.SetTop(track, stroke / 2);

        var fig = new PathFigure { StartPoint = new Point(cx, cy - r), IsClosed = false };
        fig.Segments.Add(new ArcSegment(
            new Point(cx - r * 0.8660254, cy + r * 0.5),
            new Size(r, r), 0, isLargeArc: true, SweepDirection.Clockwise, isStroked: true));
        var geo = new PathGeometry([fig]);
        geo.Freeze();

        var rot = new RotateTransform(0, cx, cy);
        var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = -TimeSpan.FromMilliseconds(Environment.TickCount64 % 850),
        };
        rot.BeginAnimation(RotateTransform.AngleProperty, anim);

        var arc = new WpfPath
        {
            Data = geo, Stroke = brush, StrokeThickness = stroke,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = rot,
        };

        var canvas = new Canvas
        {
            Width = size, Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        canvas.Children.Add(track);
        canvas.Children.Add(arc);
        return canvas;
    }

    /// Thin animated progress bar: sliding shimmer when indeterminate, capsule Track when determinate.
    public static FrameworkElement AnimatedProgressBar(double? fraction, double height, Brush fill)
    {
        if (fraction is { } f)
            return new Track(Math.Max(0.08, Math.Clamp(f, 0, 1)), height, fill);

        var c = fill is SolidColorBrush s ? s.Color : Colors.DodgerBlue;
        var grad = new LinearGradientBrush(
            [new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0),
             new GradientStop(c, 0.5),
             new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1)],
            new Point(0, 0.5), new Point(1, 0.5));
        grad.Freeze();

        var barWidth = 96.0;
        var tx = new TranslateTransform();
        var anim = new DoubleAnimation(-barWidth, 290, TimeSpan.FromMilliseconds(1200))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = -TimeSpan.FromMilliseconds(Environment.TickCount64 % 1200),
        };
        tx.BeginAnimation(TranslateTransform.XProperty, anim);

        var pill = new Border
        {
            Width = barWidth, Height = height, CornerRadius = new CornerRadius(height / 2),
            Background = grad, RenderTransform = tx,
        };
        var canvas = new Canvas { Height = height, ClipToBounds = true };
        canvas.Children.Add(pill);
        return new Border
        {
            Height = height, CornerRadius = new CornerRadius(height / 2),
            Background = Fg(0.14), ClipToBounds = true, Child = canvas,
        };
    }
}

/// Agent marks (24x24 viewBox, single path). Claude, OpenAI and Gemini from simple-icons 15.10.0 (CC0-1.0),
/// xAI from @lobehub/icons-static-svg 1.70.0 (MIT), via limitbar-win; the AgentBar mark is our own.
public static class Marks
{
    static readonly Dictionary<string, string> Data = new()
    {
        ["claude-code"] = "F1 m4.7144 15.9555 4.7174-2.6471.079-.2307-.079-.1275h-.2307l-.7893-.0486-2.6956-.0729-2.3375-.0971-2.2646-.1214-.5707-.1215-.5343-.7042.0546-.3522.4797-.3218.686.0608 1.5179.1032 2.2767.1578 1.6514.0972 2.4468.255h.3886l.0546-.1579-.1336-.0971-.1032-.0972L6.973 9.8356l-2.55-1.6879-1.3356-.9714-.7225-.4918-.3643-.4614-.1578-1.0078.6557-.7225.8803.0607.2246.0607.8925.686 1.9064 1.4754 2.4893 1.8336.3643.3035.1457-.1032.0182-.0728-.164-.2733-1.3539-2.4467-1.445-2.4893-.6435-1.032-.17-.6194c-.0607-.255-.1032-.4674-.1032-.7285L6.287.1335 6.6997 0l.9957.1336.419.3642.6192 1.4147 1.0018 2.2282 1.5543 3.0296.4553.8985.2429.8318.091.255h.1579v-.1457l.1275-1.706.2368-2.0947.2307-2.6957.0789-.7589.3764-.9107.7468-.4918.5828.2793.4797.686-.0668.4433-.2853 1.8517-.5586 2.9021-.3643 1.9429h.2125l.2429-.2429.9835-1.3053 1.6514-2.0643.7286-.8196.85-.9046.5464-.4311h1.0321l.759 1.1293-.34 1.1657-1.0625 1.3478-.8804 1.1414-1.2628 1.7-.7893 1.36.0729.1093.1882-.0183 2.8535-.607 1.5421-.2794 1.8396-.3157.8318.3886.091.3946-.3278.8075-1.967.4857-2.3072.4614-3.4364.8136-.0425.0304.0486.0607 1.5482.1457.6618.0364h1.621l3.0175.2247.7892.522.4736.6376-.079.4857-1.2142.6193-1.6393-.3886-3.825-.9107-1.3113-.3279h-.1822v.1093l1.0929 1.0686 2.0035 1.8092 2.5075 2.3314.1275.5768-.3218.4554-.34-.0486-2.2039-1.6575-.85-.7468-1.9246-1.621h-.1275v.17l.4432.6496 2.3436 3.5214.1214 1.0807-.17.3521-.6071.2125-.6679-.1214-1.3721-1.9246L14.38 17.959l-1.1414-1.9428-.1397.079-.674 7.2552-.3156.3703-.7286.2793-.6071-.4614-.3218-.7468.3218-1.4753.3886-1.9246.3157-1.53.2853-1.9004.17-.6314-.0121-.0425-.1397.0182-1.4328 1.9672-2.1796 2.9446-1.7243 1.8456-.4128.164-.7164-.3704.0667-.6618.4008-.5889 2.386-3.0357 1.4389-1.882.929-1.0868-.0062-.1579h-.0546l-6.3385 4.1164-1.1293.1457-.4857-.4554.0608-.7467.2307-.2429 1.9064-1.3114Z",
        ["gemini"] = "F1 M11.04 19.32Q12 21.51 12 24q0-2.49.93-4.68.96-2.19 2.58-3.81t3.81-2.55Q21.51 12 24 12q-2.49 0-4.68-.93a12.3 12.3 0 0 1-3.81-2.58 12.3 12.3 0 0 1-2.58-3.81Q12 2.49 12 0q0 2.49-.96 4.68-.93 2.19-2.55 3.81a12.3 12.3 0 0 1-3.81 2.58Q2.49 12 0 12q2.49 0 4.68.96 2.19.93 3.81 2.55t2.55 3.81",
        ["codex"] = "F1 M22.2819 9.8211a5.9847 5.9847 0 0 0-.5157-4.9108 6.0462 6.0462 0 0 0-6.5098-2.9A6.0651 6.0651 0 0 0 4.9807 4.1818a5.9847 5.9847 0 0 0-3.9977 2.9 6.0462 6.0462 0 0 0 .7427 7.0966 5.98 5.98 0 0 0 .511 4.9107 6.051 6.051 0 0 0 6.5146 2.9001A5.9847 5.9847 0 0 0 13.2599 24a6.0557 6.0557 0 0 0 5.7718-4.2058 5.9894 5.9894 0 0 0 3.9977-2.9001 6.0557 6.0557 0 0 0-.7475-7.0729zm-9.022 12.6081a4.4755 4.4755 0 0 1-2.8764-1.0408l.1419-.0804 4.7783-2.7582a.7948.7948 0 0 0 .3927-.6813v-6.7369l2.02 1.1686a.071.071 0 0 1 .038.052v5.5826a4.504 4.504 0 0 1-4.4945 4.4944zm-9.6607-4.1254a4.4708 4.4708 0 0 1-.5346-3.0137l.142.0852 4.783 2.7582a.7712.7712 0 0 0 .7806 0l5.8428-3.3685v2.3324a.0804.0804 0 0 1-.0332.0615L9.74 19.9502a4.4992 4.4992 0 0 1-6.1408-1.6464zM2.3408 7.8956a4.485 4.485 0 0 1 2.3655-1.9728V11.6a.7664.7664 0 0 0 .3879.6765l5.8144 3.3543-2.0201 1.1685a.0757.0757 0 0 1-.071 0l-4.8303-2.7865A4.504 4.504 0 0 1 2.3408 7.872zm16.5963 3.8558L13.1038 8.364 15.1192 7.2a.0757.0757 0 0 1 .071 0l4.8303 2.7913a4.4944 4.4944 0 0 1-.6765 8.1042v-5.6772a.79.79 0 0 0-.407-.667zm2.0107-3.0231l-.142-.0852-4.7735-2.7818a.7759.7759 0 0 0-.7854 0L9.409 9.2297V6.8974a.0662.0662 0 0 1 .0284-.0615l4.8303-2.7866a4.4992 4.4992 0 0 1 6.6802 4.66zM8.3065 12.863l-2.02-1.1638a.0804.0804 0 0 1-.038-.0567V6.0742a4.4992 4.4992 0 0 1 7.3757-3.4537l-.142.0805L8.704 5.459a.7948.7948 0 0 0-.3927.6813zm1.0976-2.3654l2.602-1.4998 2.6069 1.4998v2.9994l-2.5974 1.4997-2.6067-1.4997Z",
        ["grok"] = "M6.469 8.776L16.512 23h-4.464L2.005 8.776H6.47zm-.004 7.9l2.233 3.164L6.467 23H2l4.465-6.324zM22 2.582V23h-3.659V7.764L22 2.582zM22 1l-9.952 14.095-2.233-3.163L17.533 1H22z",
        // a leftover: a ring with its centre still lit
        ["residue"] = "F1 M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0Z M6.2 12a5.8 5.8 0 1 1 11.6 0a5.8 5.8 0 1 1 -11.6 0Z M9.4 12a2.6 2.6 0 1 0 5.2 0a2.6 2.6 0 1 0 -5.2 0Z",
        // AgentBar: root (left), kept child (bottom right), leftover (top right, a ring) and a broken edge
        ["agentbar"] = "F1 M2.4 6a3.6 3.6 0 1 0 7.2 0a3.6 3.6 0 1 0 -7.2 0Z M14.4 18a3.6 3.6 0 1 0 7.2 0a3.6 3.6 0 1 0 -7.2 0Z " +
            "M14.4 6a3.6 3.6 0 1 0 7.2 0a3.6 3.6 0 1 0 -7.2 0Z M16.2 6a1.8 1.8 0 1 1 3.6 0a1.8 1.8 0 1 1 -3.6 0Z " +
            "M4.8 6H7.2V16.8H18V19.2H4.8Z M8 4.8H11.2V7.2H8Z",
    };

    static readonly Dictionary<string, Geometry> Cache = [];

    /// The agent's mark, or its first letter in a small rounded box when there is no licensed mark; a CLI's box
    /// carries a small "c", so Antigravity and Antigravity CLI do not look the same.
    public static FrameworkElement Image(string agent, string name, double size, Brush fill)
    {
        if (!Data.TryGetValue(agent, out var data))
        {
            var box = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 4), BorderBrush = fill,
                BorderThickness = new Thickness(1.2), VerticalAlignment = VerticalAlignment.Center,
                Child = Theme.Text(name[..1].ToUpperInvariant(), size * 0.62, fill, FontWeights.Bold)
                    .With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }),
            };
            if (!Agents.IsCli(name)) return box;
            var cli = new Grid { Width = size, Height = size, Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
            cli.Children.Add(box);
            // hangs outside the box; blue, because amber already means "waits for you"
            cli.Children.Add(Theme.Text("c", size * 0.75, Theme.Accent, FontWeights.Bold).With(t =>
            {
                t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Bottom;
                t.Margin = new Thickness(0, 0, -size * 0.45, -size * 0.25);
            }));
            return cli;
        }
        if (!Cache.TryGetValue(agent, out var g)) { g = Geometry.Parse(data); g.Freeze(); Cache[agent] = g; }
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new WpfPath { Data = g, Fill = fill });
        return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
    }
}

/// A capsule meter: track at 16 % of the label colour, fill at least as wide as it is tall once non-zero.
public sealed class Track(double fraction, double height, Brush fill) : FrameworkElement
{
    protected override Size MeasureOverride(Size available) => new(0, height);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var r = height / 2;
        dc.DrawRoundedRectangle(Theme.Fg(0.16), null, new Rect(0, 0, w, height), r, r);
        var fw = Math.Max(fraction > 0 ? height : 0, w * Math.Clamp(fraction, 0, 1));
        if (fw > 0) dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, Math.Min(fw, w), height), r, r);
    }
}

/// "Launch at login": the per-user Run key, no admin needed.
public static class Login
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            return k?.GetValue("AgentBar") is string s && s.Contains(Environment.ProcessPath ?? "\0", StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue("AgentBar", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("AgentBar", false);
        }
    }
}
