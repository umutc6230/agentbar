using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentBar;

/// A small card above the strip for notices (PRD 6.6) and optional countdown auto-close prompts:
/// our own window, not a system toast.
public sealed class ToastWindow : CardWindow
{
    static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);
    static readonly TimeSpan CountdownPeek = TimeSpan.FromSeconds(2.5);
    static readonly TimeSpan CountdownLeaveHide = TimeSpan.FromSeconds(1.2);
    const int LastCall = 10;   // the card comes back for the last seconds, so nothing closes unannounced
    readonly DispatcherTimer hide;
    readonly DispatcherTimer peekHide;
    readonly DispatcherTimer countdown;
    readonly HashSet<ProcId> told = [];
    DateTime last = DateTime.MinValue;
    public Action? Clicked { get; set; }
    Action? clickOverride;
    public event Action? CountdownChanged;

    bool countdownActive;
    int secondsLeft;
    TextBlock? countdownTitle;
    IReadOnlyList<AutoIdleCandidate> pending = [];
    Action<IReadOnlyList<AutoIdleCandidate>>? onConfirm;
    Action<IReadOnlyList<AutoIdleCandidate>>? onCancel;

    public bool IsCountdownActive => countdownActive;
    public int CountdownSecondsLeft => countdownActive ? secondsLeft : 0;
    public IReadOnlyList<AutoIdleCandidate> CountdownItems => countdownActive ? pending : [];

    public void CancelCountdown() => FinishCountdown(confirmed: false);
    public void ConfirmCountdownNow() => FinishCountdown(confirmed: true);

    public ToastWindow() : base(280, "AgentBar notice")
    {
        hide = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background, (_, _) => { hide!.Stop(); Hide(); }, Dispatcher);
        peekHide = new DispatcherTimer(CountdownPeek, DispatcherPriority.Background, (_, _) =>
        {
            peekHide!.Stop();
            // Hide the toast card so it does not linger on screen; countdown keeps ticking in the background.
            if (secondsLeft > LastCall) Hide();
        }, Dispatcher);
        countdown = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickCountdown(), Dispatcher);
        MouseEnter += (_, _) => { if (countdownActive) peekHide.Stop(); };
        MouseLeave += (_, _) =>
        {
            if (countdownActive && IsVisible)
            {
                peekHide.Interval = CountdownLeaveHide;
                peekHide.Start();
            }
        };
        MouseLeftButtonUp += (_, _) =>
        {
            if (countdownActive) return;
            var cb = clickOverride ?? Clicked;
            Hide();
            cb?.Invoke();
        };
        Cursor = Cursors.Hand;
    }

    readonly HashSet<string> toldWaiting = [];

    /// These prompts are already on the status island: they get no card, now or after the island is turned off.
    public void SkipWaiting(IEnumerable<string> ids) => toldWaiting.UnionWith(ids);

    /// A Claude Code session started waiting for the user (hook): once per prompt, no cooldown.
    public bool OfferWaiting(IReadOnlyList<(string Id, string Label)> waiting, Rect strip, Rect? workArea = null, Action? onClick = null)
    {
        if (countdownActive) return false;
        var fresh = waiting.Where(w => toldWaiting.Add(w.Id)).ToList();
        if (fresh.Count == 0) return false;
        clickOverride = onClick;
        Show(L.T("Onay bekliyor", "Waiting for you"), string.Join(", ", fresh.Select(f => f.Label)), strip, workArea: workArea,
            hintText: onClick != null ? L.T("Öne getirmek için tıkla (Ctrl+Alt+A)", "Click to focus (Ctrl+Alt+A)") : null);
        return true;
    }

    /// Shows the card for candidates not announced before; returns whether it showed.
    public bool Offer(IReadOnlyList<ResidueCandidate> candidates, Rect strip, Rect? workArea = null)
    {
        if (countdownActive) return false;
        var fresh = candidates.Where(c => c.Score >= 40 && !told.Contains(c.Proc.Id)).ToList();
        if (fresh.Count == 0) return false;
        if (DateTime.UtcNow - last < Cooldown) return false;   // still new after the cooldown
        told.UnionWith(fresh.Select(c => c.Proc.Id));
        last = DateTime.UtcNow;
        clickOverride = null;
        Show(L.T($"{fresh.Count} yeni kalıntı adayı", $"{fresh.Count} new leftover candidates"),
            string.Join(", ", fresh.Take(3).Select(c => $"{c.Proc.Image} ({c.SessionName})")), strip, workArea: workArea);
        return true;
    }

    /// Shows an interactive countdown card for idle agents/services. Cancel snoozes them; expiry or Close Now runs gentle close.
    public bool OfferAutoClose(
        IReadOnlyList<AutoIdleCandidate> candidates,
        int countdownSeconds,
        Rect strip,
        Action<IReadOnlyList<AutoIdleCandidate>> confirm,
        Action<IReadOnlyList<AutoIdleCandidate>> cancel,
        Rect? workArea = null)
    {
        if (countdownActive || candidates.Count == 0) return false;
        countdownActive = true;
        pending = candidates;
        secondsLeft = Math.Clamp(countdownSeconds, 10, 300);
        onConfirm = confirm;
        onCancel = cancel;
        hide.Stop();
        Cursor = Cursors.Arrow;

        var sp = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        countdownTitle = Theme.Text(CountdownHeader(candidates.Count, secondsLeft), 12.5, Theme.Warn, FontWeights.SemiBold)
            .With(t => t.TextWrapping = TextWrapping.Wrap);
        sp.Children.Add(countdownTitle);

        var ramGain = PanelRows.ReclaimRamLabel(PanelRows.ReclaimableBytes(candidates.Select(c => c.Session)));
        sp.Children.Add(Theme.Text(ramGain, 11.5, Theme.Primary, FontWeights.SemiBold)
            .With(t => t.Margin = new Thickness(0, 3, 0, 0)));

        var summary = string.Join(", ", candidates.Take(3).Select(c => $"{c.Session.Name} ({(int)c.IdleFor.TotalMinutes} {L.T("dk", "m")})"));
        if (candidates.Count > 3) summary += $" +{candidates.Count - 3}";
        sp.Children.Add(Theme.Text(summary, 11, Theme.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 8); }));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ActionPill(L.T("İptal", "Cancel"), Theme.Secondary, () => FinishCountdown(confirmed: false)));
        buttons.Children.Add(ActionPill(L.T("Şimdi Kapat", "Close Now"), Theme.Warn, () => FinishCountdown(confirmed: true))
            .With(b => b.Margin = new Thickness(6, 0, 0, 0)));
        sp.Children.Add(buttons);

        ShowContent(sp, strip, autoHide: false, workArea: workArea);
        peekHide.Interval = CountdownPeek;
        peekHide.Start();
        countdown.Start();
        CountdownChanged?.Invoke();
        return true;
    }

    /// Brief info toast (e.g. after auto-close completes).
    public void ShowInfo(string title, string body, Rect strip, Rect? workArea = null)
    {
        if (countdownActive) return;
        clickOverride = null;
        Show(title, body, strip, hint: false, workArea: workArea, duration: TimeSpan.FromSeconds(3));
    }

    void TickCountdown()
    {
        if (!countdownActive) { countdown.Stop(); return; }
        secondsLeft--;
        if (secondsLeft <= 0)
        {
            FinishCountdown(confirmed: true);
            return;
        }
        if (secondsLeft <= LastCall && !IsVisible) base.Show();
        if (IsVisible && countdownTitle != null) countdownTitle.Text = CountdownHeader(pending.Count, secondsLeft);
        CountdownChanged?.Invoke();
    }

    void FinishCountdown(bool confirmed)
    {
        if (!countdownActive) return;
        countdown.Stop();
        peekHide.Stop();
        countdownActive = false;
        Cursor = Cursors.Hand;
        var items = pending;
        var cb = confirmed ? onConfirm : onCancel;
        pending = [];
        onConfirm = null;
        onCancel = null;
        countdownTitle = null;
        Hide();
        CountdownChanged?.Invoke();
        cb?.Invoke(items);
    }

    static string CountdownHeader(int count, int sec) =>
        L.T($"{count} boşta oturum {sec} sn içinde kapatılacak", $"{count} idle session(s) closing in {sec} s");

    static Border ActionPill(string label, Brush fg, Action click)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 4, 10, 4),
            Background = Theme.Fg(0.08),
            Cursor = Cursors.Hand,
            Child = Theme.Text(label, 11, fg, FontWeights.SemiBold),
        };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    void Show(string title, string body, Rect strip, bool hint = true, Rect? workArea = null, TimeSpan? duration = null, string? hintText = null)
    {
        var sp = new StackPanel { Margin = new Thickness(12, 9, 12, 10) };
        sp.Children.Add(Theme.Text(title, 12.5, Theme.Warn, FontWeights.SemiBold));
        sp.Children.Add(Theme.Text(body, 11, Theme.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); }));
        if (hint)
            sp.Children.Add(Theme.Text(hintText ?? L.T("Görmek için tıkla", "Click to review"), 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(0, 3, 0, 0)));
        ShowContent(sp, strip, autoHide: true, workArea: workArea, duration: duration);
    }

    internal static (double X, double Y) PlaceToast(Rect strip, Rect wa, double cardWidth, double cardHeight)
    {
        double x, y;
        if (strip.Width >= strip.Height)
        {
            x = Math.Clamp(strip.Left + strip.Width / 2 - cardWidth / 2, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - cardWidth - 8));
            y = strip.Top > wa.Top + wa.Height / 2 ? strip.Top - cardHeight - 5 : strip.Bottom + 5;
        }
        else
        {
            x = strip.Left < wa.Left + wa.Width / 2 ? strip.Right + 5 : strip.Left - cardWidth - 5;
            x = Math.Clamp(x, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - cardWidth - 8));
            y = strip.Bottom - cardHeight;
        }
        y = Math.Clamp(y, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - cardHeight - 8));
        return (x, y);
    }

    void ShowContent(FrameworkElement content, Rect strip, bool autoHide, Rect? workArea = null, TimeSpan? duration = null)
    {
        Paint(content);
        var wa = workArea ?? SystemParameters.WorkArea;
        var h = MeasureHeight(220);
        var (x, y) = PlaceToast(strip, wa, CardWidth, h - 2 * Shadow);
        Left = x - Shadow;
        Top = y - Shadow;
        Height = h;
        base.Show();
        hide.Stop();
        peekHide.Stop();
        if (autoHide)
        {
            hide.Interval = duration ?? TimeSpan.FromSeconds(6);
            hide.Start();
        }
    }
}
