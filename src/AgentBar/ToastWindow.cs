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
    readonly DispatcherTimer hide;
    readonly DispatcherTimer countdown;
    readonly HashSet<ProcId> told = [];
    DateTime last = DateTime.MinValue;
    public Action? Clicked { get; set; }

    bool countdownActive;
    int secondsLeft;
    TextBlock? countdownTitle;
    IReadOnlyList<AutoIdleCandidate> pending = [];
    Action<IReadOnlyList<AutoIdleCandidate>>? onConfirm;
    Action<IReadOnlyList<AutoIdleCandidate>>? onCancel;

    public bool IsCountdownActive => countdownActive;

    public ToastWindow() : base(280, "AgentBar notice")
    {
        hide = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background, (_, _) => { Hide(); }, Dispatcher);
        countdown = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickCountdown(), Dispatcher);
        MouseLeftButtonUp += (_, _) =>
        {
            if (countdownActive) return;
            Hide();
            Clicked?.Invoke();
        };
        Cursor = Cursors.Hand;
    }

    readonly HashSet<string> toldWaiting = [];

    /// A Claude Code session started waiting for the user (hook): once per prompt, no cooldown.
    public bool OfferWaiting(IReadOnlyList<(string Id, string Label)> waiting, Rect strip)
    {
        if (countdownActive) return false;
        var fresh = waiting.Where(w => toldWaiting.Add(w.Id)).ToList();
        if (fresh.Count == 0) return false;
        Show(L.T("Onay bekliyor", "Waiting for you"), string.Join(", ", fresh.Select(f => f.Label)), strip);
        return true;
    }

    /// Shows the card for candidates not announced before; returns whether it showed.
    public bool Offer(IReadOnlyList<ResidueCandidate> candidates, Rect strip)
    {
        if (countdownActive) return false;
        var fresh = candidates.Where(c => c.Score >= 40 && !told.Contains(c.Proc.Id)).ToList();
        if (fresh.Count == 0) return false;
        told.UnionWith(fresh.Select(c => c.Proc.Id));
        if (DateTime.UtcNow - last < Cooldown) return false;
        last = DateTime.UtcNow;
        Show(L.T($"{fresh.Count} yeni kalıntı adayı", $"{fresh.Count} new leftover candidates"),
            string.Join(", ", fresh.Take(3).Select(c => $"{c.Proc.Image} ({c.SessionName})")), strip);
        return true;
    }

    /// Shows an interactive countdown card for idle agents/services. Cancel snoozes them; expiry or Close Now runs gentle close.
    public bool OfferAutoClose(
        IReadOnlyList<AutoIdleCandidate> candidates,
        int countdownSeconds,
        Rect strip,
        Action<IReadOnlyList<AutoIdleCandidate>> confirm,
        Action<IReadOnlyList<AutoIdleCandidate>> cancel)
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

        var summary = string.Join(", ", candidates.Take(3).Select(c => $"{c.Session.Name} ({(int)c.IdleFor.TotalMinutes} {L.T("dk", "m")})"));
        if (candidates.Count > 3) summary += $" +{candidates.Count - 3}";
        sp.Children.Add(Theme.Text(summary, 11, Theme.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 3, 0, 8); }));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ActionPill(L.T("İptal", "Cancel"), Theme.Secondary, () => FinishCountdown(confirmed: false)));
        buttons.Children.Add(ActionPill(L.T("Şimdi Kapat", "Close Now"), Theme.Warn, () => FinishCountdown(confirmed: true))
            .With(b => b.Margin = new Thickness(6, 0, 0, 0)));
        sp.Children.Add(buttons);

        ShowContent(sp, strip, autoHide: false);
        countdown.Start();
        return true;
    }

    /// Brief info toast (e.g. after auto-close completes).
    public void ShowInfo(string title, string body, Rect strip)
    {
        if (countdownActive) return;
        Show(title, body, strip, hint: false);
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
        if (countdownTitle != null) countdownTitle.Text = CountdownHeader(pending.Count, secondsLeft);
    }

    void FinishCountdown(bool confirmed)
    {
        if (!countdownActive) return;
        countdown.Stop();
        countdownActive = false;
        Cursor = Cursors.Hand;
        var items = pending;
        var cb = confirmed ? onConfirm : onCancel;
        pending = [];
        onConfirm = null;
        onCancel = null;
        countdownTitle = null;
        Hide();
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

    void Show(string title, string body, Rect strip, bool hint = true)
    {
        var sp = new StackPanel { Margin = new Thickness(12, 9, 12, 10) };
        sp.Children.Add(Theme.Text(title, 12.5, Theme.Warn, FontWeights.SemiBold));
        sp.Children.Add(Theme.Text(body, 11, Theme.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); }));
        if (hint)
            sp.Children.Add(Theme.Text(L.T("Görmek için tıkla", "Click to review"), 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(0, 3, 0, 0)));
        ShowContent(sp, strip, autoHide: true);
    }

    void ShowContent(FrameworkElement content, Rect strip, bool autoHide)
    {
        Paint(content);
        var wa = SystemParameters.WorkArea;
        var h = MeasureHeight(220);
        Left = Math.Min(strip.Left + strip.Width / 2 - CardWidth / 2, wa.Right - CardWidth - 8) - Shadow;
        Top = (strip.Top > wa.Top + wa.Height / 2 ? strip.Top - (h - 2 * Shadow) - 5 : strip.Bottom + 5) - Shadow;
        Height = h;
        base.Show();
        hide.Stop();
        if (autoHide) hide.Start();
    }
}
