using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AgentBar;

/// A small card above the strip for new leftover candidates (PRD 6.6): our own window, not a system toast,
/// shown at most once per process and not more than every 10 minutes. A click opens the list.
public sealed class ToastWindow : CardWindow
{
    static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);
    readonly DispatcherTimer hide;
    readonly HashSet<ProcId> told = [];
    DateTime last = DateTime.MinValue;
    public Action? Clicked { get; set; }

    public ToastWindow() : base(260, "AgentBar notice")
    {
        hide = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background, (_, _) => { Hide(); }, Dispatcher);
        MouseLeftButtonUp += (_, _) => { Hide(); Clicked?.Invoke(); };
        Cursor = Cursors.Hand;
    }

    readonly HashSet<string> toldWaiting = [];

    /// A Claude Code session started waiting for the user (hook): once per prompt, no cooldown.
    public bool OfferWaiting(IReadOnlyList<(string Id, string Label)> waiting, Rect strip)
    {
        var fresh = waiting.Where(w => toldWaiting.Add(w.Id)).ToList();
        if (fresh.Count == 0) return false;
        Show(L.T("Onay bekliyor", "Waiting for you"), string.Join(", ", fresh.Select(f => f.Label)), strip);
        return true;
    }

    /// Shows the card for candidates not announced before; returns whether it showed.
    public bool Offer(IReadOnlyList<ResidueCandidate> candidates, Rect strip)
    {
        var fresh = candidates.Where(c => c.Score >= 40 && !told.Contains(c.Proc.Id)).ToList();
        if (fresh.Count == 0) return false;
        told.UnionWith(fresh.Select(c => c.Proc.Id));
        if (DateTime.UtcNow - last < Cooldown) return false;
        last = DateTime.UtcNow;
        Show(L.T($"{fresh.Count} yeni kalıntı adayı", $"{fresh.Count} new leftover candidates"),
            string.Join(", ", fresh.Take(3).Select(c => $"{c.Proc.Image} ({c.SessionName})")), strip);
        return true;
    }

    void Show(string title, string body, Rect strip)
    {
        var sp = new StackPanel { Margin = new Thickness(12, 9, 12, 10) };
        sp.Children.Add(Theme.Text(title, 12.5, Theme.Warn, FontWeights.SemiBold));
        sp.Children.Add(Theme.Text(body, 11, Theme.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); }));
        sp.Children.Add(Theme.Text(L.T("Görmek için tıkla", "Click to review"), 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(0, 3, 0, 0)));
        Paint(sp);
        var wa = SystemParameters.WorkArea;
        var h = MeasureHeight(200);
        Left = Math.Min(strip.Left + strip.Width / 2 - CardWidth / 2, wa.Right - CardWidth - 8) - Shadow;
        Top = (strip.Top > wa.Top + wa.Height / 2 ? strip.Top - (h - 2 * Shadow) - 5 : strip.Bottom + 5) - Shadow;
        Height = h;
        base.Show();
        hide.Stop();
        hide.Start();
    }
}
