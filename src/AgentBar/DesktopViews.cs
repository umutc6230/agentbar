using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AgentBar;

/// The optional views on the desktop: the agent dock, the status island and the session picker both open. Owned by
/// the primary strip, which also drives them: they have no scan, no timer and no shortcut of their own. A view that
/// fails is closed and logged; the strip and the panel go on.
public sealed class DesktopViews : IDisposable
{
    readonly Watcher watcher;
    readonly StripWindow strip;
    SessionPickerWindow? picker;
    bool dockFailed, islandFailed, covered, disposed;

    internal AgentDockWindow? Dock { get; private set; }
    internal StatusIslandWindow? Island { get; private set; }

    public DesktopViews(Watcher watcher, StripWindow strip)
    {
        this.watcher = watcher;
        this.strip = strip;
        watcher.Changed += Refresh;
        watcher.SettingsChanged += Apply;
        watcher.AppearanceChanged += Apply;
    }

    public void Dispose()
    {
        disposed = true;
        watcher.Changed -= Refresh;
        watcher.SettingsChanged -= Apply;
        watcher.AppearanceChanged -= Apply;
        CloseDock();
        CloseIsland();
        ClosePicker();
    }

    /// The island is on screen and already says who waits: no notice card for the same event.
    public bool IslandShows => Island is { IsVisible: true };

    /// The dock or the island is on screen and stands in for the strip.
    public bool Showing => Dock is { IsVisible: true } || IslandShows;

    /// The strip's right-click menu, for the views that replace it: without it there would be no way to quit.
    internal ContextMenu StripMenu() => strip.Menu();

    internal SessionPickerWindow Picker => picker ??= new SessionPickerWindow(watcher, strip);
    internal bool PickerOpen => picker is { IsVisible: true };

    /// Opens and closes the views as the settings say; safe to call any number of times.
    public void Apply()
    {
        if (disposed) return;
        var s = watcher.Settings;
        if (!s.AgentDock) { CloseDock(); dockFailed = false; }
        if (!s.StatusIsland) { CloseIsland(); islandFailed = false; }
        if (!s.AgentDock && !s.StatusIsland) ClosePicker();
        if (s.AgentDock && !dockFailed) Guard(() => Dock ??= new AgentDockWindow(watcher, strip, this), DockBroke);
        if (s.StatusIsland && !islandFailed) Guard(() => Island ??= new StatusIslandWindow(watcher, strip, this), IslandBroke);
        Refresh();
    }

    public void Refresh()
    {
        if (disposed) return;
        Guard(() => Dock?.Render(covered), DockBroke);
        Guard(() => Island?.Render(covered), IslandBroke);
        Guard(() => picker?.RefreshRows(), ClosePicker);
    }

    /// Called by the strip's own 250 ms check: follows the screen, its scale and the taskbar, and steps aside for a
    /// full-screen app.
    public void Follow(bool fullScreen)
    {
        if (disposed) return;
        covered = fullScreen;
        if (fullScreen) picker?.Dismiss();
        Guard(() => Dock?.Place(covered), DockBroke);
        Guard(() => Island?.Place(covered), IslandBroke);
    }

    static void Guard(Action work, Action broke)
    {
        try { work(); }
        catch (Exception e)
        {
            Log.Error("desktop view", e);
            try { broke(); } catch (Exception again) { Log.Error("desktop view", again); }
        }
    }

    void DockBroke() { dockFailed = true; CloseDock(); }
    void IslandBroke() { islandFailed = true; CloseIsland(); }
    void CloseDock() { var w = Dock; Dock = null; w?.Close(); }
    void CloseIsland() { var w = Island; Island = null; w?.Close(); }
    void ClosePicker() { var w = picker; picker = null; w?.Close(); }
}

/// What the dock and the island share: a rounded, theme-coloured shape centred on the top or bottom edge of the
/// primary work area. Never activated, not on the taskbar or in Alt+Tab, no animation.
public abstract class EdgeWindow : System.Windows.Window
{
    protected readonly DesktopViews views;
    readonly bool top;
    readonly Border card, shadow;
    readonly Grid root = new();
    string? drawn;
    bool wanted;
    PxRect last;

    protected EdgeWindow(DesktopViews views, string title, bool top, double height)
    {
        this.views = views;
        this.top = top;
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = 0;
        shadow = new Border
        {
            CornerRadius = new CornerRadius(height / 2), Margin = new Thickness(EdgeLayout.Pad),
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Direction = 270, Opacity = 0.4 },
        };
        card = new Border { CornerRadius = new CornerRadius(height / 2), Margin = new Thickness(EdgeLayout.Pad), Height = height, BorderThickness = new Thickness(1) };
        root.Children.Add(shadow);
        root.Children.Add(card);
        Content = root;
        SourceInitialized += (_, _) =>
        {
            Native.MakeToolWindow(this);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(KeepClick);
        };
        ContextMenuOpening += (_, _) => ComeForward();
        MouseLeftButtonDown += (_, _) => { if (views.PickerOpen) views.Picker.Dismiss(); };   // beside the buttons, which handle their own
    }

    /// While the list is open a left click must not activate this window: the list would hide itself in the middle of
    /// the press and Windows would drop the click. The button that was clicked closes or replaces the list.
    IntPtr KeepClick(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmMouseActivate = 0x21, WmLButtonDown = 0x201, MaNoActivate = 3;
        if (msg != WmMouseActivate || (lParam.ToInt64() >> 16 & 0xFFFF) != WmLButtonDown || !views.PickerOpen) return IntPtr.Zero;
        handled = true;
        return MaNoActivate;
    }

    protected void Rounding(double radius) => card.CornerRadius = shadow.CornerRadius = new CornerRadius(radius);

    /// Everything the drawing depends on; null hides the view. The same text means nothing to redraw.
    protected abstract string? Look();
    protected abstract FrameworkElement Draw();
    /// Changes that need no redraw, such as the numbers in a tooltip.
    protected virtual void Touch() { }
    /// True while a redraw would lose the user's press or drag.
    protected virtual bool Busy => menu is { IsOpen: true } || IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed;

    ContextMenu? menu;   // the last one opened
    IntPtr before;       // the window that was in front when it opened

    /// A menu of a window that is not in front does not hear a click in another app and would stay open.
    protected void ComeForward()
    {
        if (Native.TakeFront(new WindowInteropHelper(this).Handle) is var w && w != IntPtr.Zero) before = w;
    }

    /// The view is not redrawn under an open menu; it catches up when the menu closes.
    protected ContextMenu Track(ContextMenu m)
    {
        m.Opened += (_, _) => menu = m;
        m.Closed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            views.Refresh();
            if (menu is { IsOpen: true }) return;
            Native.GiveBackFront(new WindowInteropHelper(this).Handle, before);
            before = IntPtr.Zero;
        });
        return m;
    }

    public void Render(bool covered)
    {
        if (Busy) return;
        var look = Look();
        wanted = look != null;
        if (look != null)
        {
            look = $"{look}|{Theme.Light}|{Theme.HighContrast}|{L.Culture.Name}";
            if (look != drawn)
            {
                card.Background = shadow.Background = Theme.Surface;   // the same: the border lets the shape behind it through
                card.BorderBrush = Theme.HighContrast ? Theme.Primary : Theme.PanelBorder;
                shadow.Visibility = Theme.HighContrast ? Visibility.Collapsed : Visibility.Visible;
                card.Child = Draw();
                card.ContextMenu = Track(views.StripMenu());
                root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                drawn = look;
            }
            Touch();
        }
        Place(covered);
    }

    public virtual void Place(bool covered)
    {
        if (!wanted || covered)
        {
            if (IsVisible) Hide();
            return;
        }
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var at = EdgeLayout.Place(Native.PrimaryWorkArea(), scale, root.DesiredSize.Width, root.DesiredSize.Height, top);
        // compared with where the window really is: Windows moves windows itself when a screen comes or goes
        var real = Native.Rect(hwnd);
        if (IsVisible && at == last && at == new PxRect(real.Left, real.Top, real.Width, real.Height)) return;
        last = at;
        Left = at.X / scale;
        Top = at.Y / scale;
        Width = at.Width / scale;
        Height = at.Height / scale;
        if (!IsVisible) Show();
        Native.SetTopmost(hwnd, at.X, at.Y, at.Width, at.Height);
    }

    /// An element of this window (else the whole shape) as the opener of a card, in device-independent screen units.
    protected Rect Anchor(FrameworkElement? e)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        static Rect OnScreen(FrameworkElement x) => new(x.PointToScreen(new Point(0, 0)), x.PointToScreen(new Point(x.ActualWidth, x.ActualHeight)));
        if (!IsVisible) return new Rect((last.X + last.Width / 2) / scale, last.Y / scale, 1, last.Height / scale);
        var visible = OnScreen(card);
        var own = e != null && e.IsDescendantOf(card) ? OnScreen(e) : visible;
        // the element's place across, the whole shape's height: cards keep clear of the dock
        return new Rect(own.Left / scale, visible.Top / scale, own.Width / scale, visible.Height / scale);
    }
}

/// A clickable part of the dock or the island. It never takes the keyboard focus; screen readers can invoke it.
sealed class FlatButton : Button
{
    static readonly ControlTemplate Bare = MakeTemplate();

    public FlatButton(string name, Action click)
    {
        Template = Bare;
        Focusable = false;
        Cursor = Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(this, name);
        Click += (_, _) => click();
        MouseEnter += (_, _) => Background = Theme.Fg(0.08);
        MouseLeave += (_, _) => Background = Brushes.Transparent;
        Background = Brushes.Transparent;
    }

    static ControlTemplate MakeTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var t = new ControlTemplate(typeof(Button)) { VisualTree = border };
        t.Seal();
        return t;
    }
}
