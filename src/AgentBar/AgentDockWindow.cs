using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AgentBar;

/// The agent dock (Settings > Display): one icon per agent with its open sessions and state, pinned agents first,
/// "+N" for what does not fit, and the overview panel at the end. It only shows sessions and goes to them; it never
/// starts or closes anything.
public sealed class AgentDockWindow : EdgeWindow
{
    readonly Watcher watcher;
    readonly StripWindow strip;
    readonly Dictionary<string, TextBlock> tips = [];
    readonly Dictionary<string, FrameworkElement> cells = [];   // openers by agent id, "+" and "panel": redrawn cells keep their name
    List<DockItem> items = [], shown = [], hidden = [];
    int slots;

    public AgentDockWindow(Watcher watcher, StripWindow strip, DesktopViews views) : base(views, "AgentBar dock", top: false, EdgeLayout.DockHeight)
    {
        this.watcher = watcher;
        this.strip = strip;
        Rounding(14);
    }

    SessionState State(SessionView s) => PanelRows.State(s, watcher.IdleFor(s.Key), watcher.HookFor(s));

    int SlotsNow() => EdgeLayout.DockSlots(Native.PrimaryWorkArea().Width, VisualTreeHelper.GetDpi(this).DpiScaleX);

    protected override string Look()
    {
        slots = SlotsNow();
        items = DockModel.Items(watcher.Last, watcher.Settings.DockPins, watcher.Settings.Signatures(), State);
        (shown, hidden) = DockModel.Fit(items, slots);
        return string.Join(';', shown.Select(i => $"{i.Agent},{i.Name},{i.Sessions},{i.Working},{i.Waiting},{i.Pinned},{Load(i)?.Bucket}"))
            + $"+{hidden.Count},{hidden.Sum(i => i.Waiting)}";
    }

    public override void Place(bool covered)
    {
        // another resolution or scale fits another number of icons
        if (!covered && IsVisible && SlotsNow() != slots) { Render(covered); return; }
        base.Place(covered);
    }

    protected override void Touch()
    {
        foreach (var i in shown)
            if (tips.TryGetValue(i.Agent, out var t)) t.Text = i.Describe();
    }

    LoadSpec? Load(DockItem i) => i.Active && watcher.Settings.PixelLoadGlow && !Theme.HighContrast
        ? LoadGlow.ForBytes(i.Bytes, watcher.Last!.System.TotalPhysical, null, false, Theme.Light)
        : null;

    protected override FrameworkElement Draw()
    {
        tips.Clear();
        cells.Clear();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(EdgeLayout.DockGap / 2, 0, EdgeLayout.DockGap / 2, 0) };
        foreach (var i in shown) row.Children.Add(AgentCell(i));
        if (hidden.Count > 0) row.Children.Add(MoreCell());
        if (row.Children.Count > 0)
            row.Children.Add(new Rectangle { Width = 1, Height = 22, Fill = Theme.Fg(0.18), Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(PanelCell());

        var host = new Grid();
        host.Children.Add(row);
        marker = new Border
        {
            Width = 2, Height = EdgeLayout.DockIcon, CornerRadius = new CornerRadius(1), Background = Theme.Accent, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        host.Children.Add(marker);
        return host;
    }

    // MARK: cells

    FlatButton Cell(string key, string name, FrameworkElement content, Action click)
    {
        var cell = new FlatButton(name, click) { Width = EdgeLayout.Cell, Height = EdgeLayout.DockHeight - 2, Content = content };
        cells[key] = cell;
        return cell;
    }

    /// Where a card opened from this cell belongs; a cell that is gone by now leaves its place to "+N", then the dock.
    Func<Rect> At(string key) => () => Anchor(cells.GetValueOrDefault(key) ?? cells.GetValueOrDefault("+"));

    static Border Tile(FrameworkElement mark, Brush background, Brush border)
    {
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Width = EdgeLayout.DockIcon, Height = EdgeLayout.DockIcon, CornerRadius = new CornerRadius(9), Child = mark, Background = background,
            BorderBrush = border, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    FlatButton AgentCell(DockItem i)
    {
        var g = new Grid();
        var load = Load(i);
        g.Children.Add(Tile(Marks.Image(i.Agent, i.Name, 19, PanelWindow.AgentColour(i.Agent)),
            load is { } l ? Theme.Tint(Theme.LoadColour(l), 0.16) : Theme.Fg(0.06), load is { } b ? Theme.LoadBorder(b) : Theme.Fg(0.12)));
        if (i.Active)
        {
            // on the left: the small "c" of a command-line agent hangs out at the right
            g.Children.Add(Badge(Theme.Text(i.Sessions.ToString(), 10, Theme.Primary, FontWeights.SemiBold), Theme.Surface, Theme.Fg(0.35),
                HorizontalAlignment.Left, VerticalAlignment.Bottom));
            g.Children.Add(i.Waiting > 0 ? WaitingBadge(i.Waiting) : StateMark(i.Working > 0));
        }
        else g.Opacity = 0.45;

        var cell = Cell(i.Agent, i.Describe().Replace("\n", ", "), g, () => Activate(i.Agent));
        var tip = Theme.Text(i.Describe(), 11.5, SystemColors.InfoTextBrush);
        tips[i.Agent] = tip;
        cell.ToolTip = new ToolTip { Content = tip, Placement = PlacementMode.Top };
        cell.ContextMenu = PinMenu(i);
        cell.ContextMenu.PlacementTarget = cell;
        cell.ContextMenu.Placement = PlacementMode.Top;
        if (i.Pinned) MakeDraggable(cell, i.Agent);
        return cell;
    }

    static Border Badge(FrameworkElement content, Brush background, Brush border, HorizontalAlignment h, VerticalAlignment v)
    {
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            MinWidth = 15, Height = 15, CornerRadius = new CornerRadius(7.5), Padding = new Thickness(3, 0, 3, 0), Background = background,
            BorderBrush = border, BorderThickness = new Thickness(1), Child = content, HorizontalAlignment = h, VerticalAlignment = v,
            Margin = new Thickness(0, 3, 0, 3), IsHitTestVisible = false,
        };
    }

    /// An hourglass and a number: the state is readable without telling colours apart.
    static Border WaitingBadge(int count)
    {
        var ink = Theme.Light ? Brushes.White : Brushes.Black;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(Theme.Hourglass(8, ink).With(p => p.Margin = new Thickness(0, 0, 2, 0)));
        sp.Children.Add(Theme.Text(count.ToString(), 10, ink, FontWeights.Bold).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        return Badge(sp, Theme.Warn, Theme.Surface, HorizontalAlignment.Right, VerticalAlignment.Top);
    }

    /// Under the icon: a filled dot while a session works, a ring when all are quiet.
    static Ellipse StateMark(bool working) => new()
    {
        Width = 5, Height = 5, Fill = working ? Theme.Good : Brushes.Transparent, Stroke = working ? Theme.Good : Theme.Secondary, StrokeThickness = 1,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1),
    };

    FlatButton PanelCell()
    {
        var name = L.T("Genel bakış", "Overview");
        var mark = Tile(Marks.Image("agentbar", "AgentBar", 17, Theme.Primary), Brushes.Transparent, Brushes.Transparent);
        var cell = Cell("panel", name, new Grid { Children = { mark } }, () =>
        {
            views.Picker.Dismiss();
            strip.TogglePanel(At("panel"));
        });
        cell.ToolTip = new ToolTip { Content = name, Placement = PlacementMode.Top };
        return cell;
    }

    FlatButton MoreCell()
    {
        var waiting = hidden.Sum(i => i.Waiting);
        var g = new Grid();
        g.Children.Add(Tile(Theme.Text($"+{hidden.Count}", 12.5, Theme.Primary, FontWeights.SemiBold), Theme.Fg(0.06), Theme.Fg(0.12)));
        if (waiting > 0) g.Children.Add(WaitingBadge(waiting));
        var name = L.T($"{hidden.Count} ajan daha", $"{hidden.Count} more agents") + (waiting > 0 ? L.T($" · {waiting} yanıt bekliyor", $" · {waiting} waiting for you") : "");
        FlatButton cell = null!;
        cell = Cell("+", name, g, () =>
        {
            views.Picker.Dismiss();
            ComeForward();
            var menu = Menu();
            menu.PlacementTarget = cell;
            menu.Placement = PlacementMode.Top;
            foreach (var i in hidden)
            {
                var line = i.Name + (i.Active ? $"  ×{i.Sessions}" : "") + (i.Waiting > 0 ? L.T($"  ·  {i.Waiting} yanıt bekliyor", $"  ·  {i.Waiting} waiting for you") : "");
                var entry = new MenuItem { Header = new TextBlock { Text = line, Opacity = i.Active ? 1 : 0.55 }, ToolTip = i.Describe() };
                System.Windows.Automation.AutomationProperties.SetName(entry, line);
                entry.Click += (_, _) => Activate(i.Agent);
                // the same right-click menu as on an icon
                entry.PreviewMouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    menu.IsOpen = false;
                    PinMenu(i).With(m => { m.PlacementTarget = cell; m.Placement = PlacementMode.Top; }).IsOpen = true;
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        });
        cell.ToolTip = new ToolTip { Content = name, Placement = PlacementMode.Top };
        return cell;
    }

    // MARK: actions

    /// One open session: go to it. Several: let the user choose. None: say so; nothing is started.
    void Activate(string agent)
    {
        var picker = views.Picker;
        if (picker.ShowsAgent(agent)) { picker.Dismiss(); return; }
        var rows = DockModel.Rows(watcher.Last, agent, null, State, watcher.HookFor);
        if (rows.Count != 1) { picker.OpenAgent(At(agent), agent); return; }
        var session = rows[0].Session;
        if (strip.GoTo(session) is var r and not FocusResult.Shown) picker.OpenAgent(At(agent), agent, (session.Key, r));
        else picker.Dismiss();
    }

    ContextMenu PinMenu(DockItem i)
    {
        var m = Menu();
        void Add(string header, Func<List<string>> change, bool enabled = true)
        {
            var e = new MenuItem { Header = header, IsEnabled = enabled };
            e.Click += (_, _) => SavePins(change());
            m.Items.Add(e);
        }
        var pins = watcher.Settings.DockPins;
        if (!i.Pinned)
        {
            Add(L.T("Sabitle", "Pin"), () => DockModel.Pin(watcher.Settings.DockPins, i.Agent));
            return m;
        }
        Add(L.T("Sabitlemeyi kaldır", "Unpin"), () => DockModel.Unpin(watcher.Settings.DockPins, i.Agent));
        // the same as dragging, for those who cannot drag
        var order = items.Where(x => x.Pinned).Select(x => x.Agent).ToList();
        var at = order.IndexOf(i.Agent);
        if (order.Count > 1)
        {
            Add(L.T("Sola taşı", "Move left"), () => DockModel.Reorder(watcher.Settings.DockPins, order, i.Agent, at - 1), at > 0);
            Add(L.T("Sağa taşı", "Move right"), () => DockModel.Reorder(watcher.Settings.DockPins, order, i.Agent, at + 2), at < order.Count - 1);
        }
        return m;
    }

    void SavePins(List<string> pins)
    {
        watcher.Settings = watcher.Settings with { DockPins = pins };
        try { watcher.Settings.Save(); }
        catch (Exception e) { Log.Error("settings", e); }   // the order still holds until AgentBar quits
        watcher.NotifySettingsChanged();
    }

    // MARK: drag to reorder

    Border? marker;
    string? dragged;
    int gap;

    protected override bool Busy => dragged != null || base.Busy;

    ContextMenu Menu() => Track(new ContextMenu());

    void MakeDraggable(FlatButton cell, string agent)
    {
        Point? from = null;
        cell.PreviewMouseLeftButtonDown += (_, e) => from = e.GetPosition(this);
        cell.PreviewMouseMove += (_, e) =>
        {
            if (from is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var dx = e.GetPosition(this).X - start.X;
            if (dragged == null && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance * 2) return;
            var pins = shown.TakeWhile(i => i.Pinned).Select(i => i.Agent).ToList();
            var at = pins.IndexOf(agent);
            if (at < 0) return;
            dragged = agent;
            cell.RenderTransform = new TranslateTransform(dx, 0);
            cell.Opacity = 0.7;
            Panel.SetZIndex(cell, 1);
            gap = EdgeLayout.DropGap((at + 0.5) * EdgeLayout.Cell + dx, pins.Count);
            marker!.Margin = new Thickness(EdgeLayout.DockGap / 2 + gap * EdgeLayout.Cell - 1, 0, 0, 0);
            marker.Visibility = gap == at || gap == at + 1 ? Visibility.Collapsed : Visibility.Visible;
        };
        void Finish(bool drop)
        {
            from = null;
            if (dragged == null) return;
            var pins = shown.TakeWhile(i => i.Pinned).Select(i => i.Agent).ToList();
            dragged = null;
            cell.RenderTransform = Transform.Identity;
            cell.Opacity = 1;
            Panel.SetZIndex(cell, 0);
            marker!.Visibility = Visibility.Collapsed;
            if (drop) Dispatcher.BeginInvoke(() => SavePins(DockModel.Reorder(watcher.Settings.DockPins, pins, agent, gap)));
        }
        cell.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (dragged == null) { from = null; return; }
            e.Handled = true;   // a drop is not a click
            Finish(drop: true);
            cell.ReleaseMouseCapture();
        };
        cell.LostMouseCapture += (_, _) => Finish(drop: false);
    }
}
