using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentBar;

/// The list a click on the dock or the island opens: one line per session, picked with the mouse or with the arrow
/// keys and Enter; Esc or a click elsewhere closes it. Looking at the list marks nothing as seen. What is typed into
/// the search box is forgotten when it closes.
public sealed class SessionPickerWindow : CardWindow
{
    readonly Watcher watcher;
    readonly StripWindow strip;
    readonly StackPanel list = new() { Margin = new Thickness(0, 4, 0, 6) };
    readonly HashSet<string> closed = [];   // found closed by a click, until the next scan drops them
    Func<Rect>? anchor;
    string? agent;      // null: the waiting and finished sessions of every agent
    string? note;
    TextBlock? noteText;
    TextBox? search;
    bool closing;

    public SessionPickerWindow(Watcher watcher, StripWindow strip) : base(300, "AgentBar sessions")
    {
        this.watcher = watcher;
        this.strip = strip;
        Deactivated += (_, _) => { if (!closing) Dismiss(); };
        Closing += (_, _) => closing = true;
        PreviewKeyDown += OnKey;
        PreviewTextInput += (_, e) =>
        {
            // typing anywhere in the list searches
            if (search == null || search.IsKeyboardFocused || e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
            search.Focus();
            search.AppendText(e.Text);
            search.CaretIndex = search.Text.Length;
            e.Handled = true;
        };
    }

    internal bool ShowsAgent(string id) => IsVisible && agent == id;
    internal bool ShowsAttention => IsVisible && agent == null;
    internal IEnumerable<Border> RowsShown => list.Children.OfType<Border>();
    internal TextBox? SearchBox => search;

    /// <param name="failed">The session a click just failed to reach, and why; the list opens to say so.</param>
    internal void OpenAgent(Func<Rect> from, string id, (string Key, FocusResult Why)? failed = null) => Open(from, id, failed);

    internal void OpenAttention(Func<Rect> from, (string Key, FocusResult Why)? failed = null) => Open(from, null, failed);

    void Open(Func<Rect> from, string? id, (string Key, FocusResult Why)? failed)
    {
        anchor = from;
        agent = id;
        closed.Clear();
        note = null;
        if (failed is { } f) Explain(f.Key, f.Why);
        Paint(Body());
        FillRows();
        Reposition();
        if (!IsVisible) Show();
        Native.Activate(this);   // the user opened it: it may take the keyboard
        FocusFirst();
    }

    internal void Dismiss()
    {
        if (!IsVisible) return;
        if (search != null) search.Text = "";
        Hide();
    }

    /// After every scan: closed sessions go, states and numbers follow, the keyboard stays where it was.
    internal void RefreshRows()
    {
        if (!IsVisible || !CanRefresh) return;
        closed.RemoveWhere(k => watcher.Last?.Sessions.Any(s => s.Key == k) != true);
        FillRows();
        Reposition();
    }

    // MARK: content

    FrameworkElement Body()
    {
        var col = new StackPanel();
        var head = new Grid { Margin = new Thickness(12, 7, 8, 5) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Theme.Text(agent == null ? L.T("Bekleyen ve biten oturumlar", "Waiting and finished sessions") : AgentName(agent),
            13, Theme.Primary, FontWeights.SemiBold).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        var close = Button("✕", Dismiss);
        System.Windows.Automation.AutomationProperties.SetName(close, L.T("Kapat", "Close"));
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        col.Children.Add(head);
        search = null;
        if (agent != null) col.Children.Add(SearchRow());
        col.Children.Add(Hairline());
        noteText = Theme.Text("", 11.5, Theme.Secondary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(12, 7, 12, 2); });
        col.Children.Add(noteText);
        if (list.Parent is ScrollViewer old) old.Content = null;
        var scroll = new ScrollViewer { Content = list, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Theme.StyleScrolling(scroll);
        col.Children.Add(scroll);
        return col;
    }

    string AgentName(string id) => watcher.Last?.Sessions.FirstOrDefault(s => s.Agent == id)?.Name
        ?? watcher.Settings.Signatures().FirstOrDefault(s => s.Id == id)?.Name ?? id;

    FrameworkElement SearchRow()
    {
        var hint = L.T("Tüm oturumlarda ara: ajan, PID, proje", "Search all sessions: agent, PID, project");
        var box = new TextBox
        {
            FontSize = 12, FontFamily = Theme.Font, Background = Theme.Fg(0.06), Foreground = Theme.Primary, CaretBrush = Theme.Primary,
            BorderBrush = Theme.PanelBorder, Padding = new Thickness(5, 3, 5, 3), MaxLength = 80, IsUndoEnabled = false,
        };
        System.Windows.Automation.AutomationProperties.SetName(box, hint);
        var ghost = Theme.Text(hint, 11.5, Theme.Tertiary).With(t => { t.IsHitTestVisible = false; t.Margin = new Thickness(9, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
        box.TextChanged += (_, _) =>
        {
            ghost.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            note = null;
            FillRows();
            if (IsVisible) Reposition();
        };
        search = box;
        return new Grid { Margin = new Thickness(12, 0, 12, 8), Children = { box, ghost } };
    }

    void FillRows()
    {
        var focused = (Keyboard.FocusedElement as Border)?.Tag as string;
        list.Children.Clear();
        if (agent == null)
            foreach (var i in watcher.AttentionItems.Where(i => !closed.Contains(i.Session.Key)))
                list.Children.Add(Line(i.Session, $"{i.Session.Name} · {IslandModel.Label(i.Kind)}", StatusIslandWindow.Details(i), StatusIslandWindow.Sign(i.Kind), i));
        else
            foreach (var r in DockModel.Rows(watcher.Last, agent, search?.Text,
                         s => PanelRows.State(s, watcher.IdleFor(s.Key), watcher.HookFor(s)), watcher.HookFor).Where(r => !closed.Contains(r.Session.Key)))
            {
                var s = r.Session;
                var state = r.State == SessionState.Waiting ? IslandModel.Label(AttentionKind.Waiting)
                    : PanelRows.StateChip(s, watcher.IdleFor(s.Key), watcher.HookFor(s)).Text;
                list.Children.Add(Line(s, r.Project is { } p ? $"{s.Name} · {p}" : $"{s.Name} · PID {s.RootPid}",
                    (r.Project != null ? $"PID {s.RootPid} · " : "") + state, r.State == SessionState.Waiting ? StatusIslandWindow.Sign(AttentionKind.Waiting) : null, null));
            }
        var text = note ?? (list.Children.Count > 0 ? null
            : search?.Text.Trim().Length > 0 ? L.T("Eşleşen açık oturum yok.", "No open session matches.")
            : agent == null ? L.T("Bekleyen oturum kalmadı.", "No session needs you.")
            : L.T("Açık oturum yok", "No open session"));
        noteText!.Text = text ?? "";
        noteText.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        noteText.Foreground = note != null ? Theme.Warn : Theme.Secondary;
        if (focused != null)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (IsVisible) (RowsShown.FirstOrDefault(b => (string)b.Tag == focused) ?? RowsShown.FirstOrDefault())?.Focus(); });
    }

    Border Line(SessionView s, string title, string detail, FrameworkElement? sign, AttentionItem? item)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Marks.Image(s.Agent, s.Name, 16, PanelWindow.AgentColour(s.Agent)).With(m => { m.Margin = new Thickness(0, 0, 9, 0); m.VerticalAlignment = VerticalAlignment.Center; }));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Theme.Text(title, 12.5, Theme.Primary, FontWeights.SemiBold).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        words.Children.Add(Theme.Text(detail, 11, sign != null && item?.Kind != AttentionKind.Finished ? Theme.Warn : Theme.Secondary).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        Grid.SetColumn(words, 1);
        g.Children.Add(words);
        if (sign != null)
        {
            sign.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(sign, 2);
            g.Children.Add(sign);
        }
        var memory = DockModel.Memory(s.PrivateBytes);
        var ram = Theme.Text(memory, 11.5, Theme.Secondary).With(t => { t.Margin = new Thickness(8, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
        Grid.SetColumn(ram, 3);
        g.Children.Add(ram);
        var row = Row(g, () => Choose(s, item), chevron: false);
        row.Tag = s.Key;
        row.FocusVisualStyle = null;   // the row draws its own accent border
        System.Windows.Automation.AutomationProperties.SetName(row, $"{title}, {detail}, {memory}");
        return row;
    }

    // MARK: choosing

    /// Goes to exactly this session. If that fails the list stays, says why and never picks another one instead.
    void Choose(SessionView s, AttentionItem? item)
    {
        var r = strip.GoTo(s, item);
        if (r == FocusResult.Shown) { Dismiss(); return; }
        Explain(s.Key, r);
        FillRows();
        Reposition();
    }

    void Explain(string key, FocusResult why)
    {
        if (why == FocusResult.Closed) closed.Add(key);
        note = why == FocusResult.Closed
            ? L.T("Bu oturum kapanmış. Liste yenilendi.", "That session has closed. The list was refreshed.")
            : L.T("Bu oturumun penceresi öne getirilemedi.", "Could not bring this session's window to the front.");
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var rows = RowsShown.ToList();
        var at = rows.FindIndex(b => b.IsKeyboardFocused);
        switch (e.Key)
        {
            case Key.Escape: Dismiss(); break;
            case Key.Down when rows.Count > 0: rows[Math.Min(at + 1, rows.Count - 1)].Focus(); break;
            case Key.Up when at > 0: rows[at - 1].Focus(); break;
            case Key.Up when at == 0 && search != null: search.Focus(); break;
            case Key.Enter when search?.IsKeyboardFocused == true && rows.Count > 0:
                rows[0].Focus();
                rows[0].RaiseEvent(new KeyEventArgs(e.KeyboardDevice, e.InputSource, e.Timestamp, Key.Enter) { RoutedEvent = KeyDownEvent });
                break;
            default: return;
        }
        e.Handled = true;
    }

    void FocusFirst() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        if (!IsVisible) return;
        if (RowsShown.FirstOrDefault() is { } first) first.Focus();
        else if (search != null) search.Focus();
        else Focus();
    });

    void Reposition()
    {
        if (anchor == null) return;
        var from = anchor();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var px = Native.PrimaryWorkArea();
        var work = new DipRect(px.X / scale, px.Y / scale, px.Width / scale, px.Height / scale);
        var at = new DipRect(from.X, from.Y, from.Width, from.Height);
        var h = MeasureHeight(Math.Max(80, Math.Min(work.Height - 16, EdgeLayout.CardRoom(at, work))));
        var (x, y) = EdgeLayout.PlaceCard(at, work, CardWidth, h - 2 * Shadow);
        Left = x - Shadow;
        Top = y - Shadow;
        Height = h;
    }
}
