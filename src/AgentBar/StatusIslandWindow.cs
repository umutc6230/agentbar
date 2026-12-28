using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentBar;

/// The status island (Settings > Display): a small capsule at the top of the primary screen. It shows the session
/// that has waited longest for the user, else the one that finished last, else how many agents run. It reports what
/// the agents' own hooks said and answers nothing on the user's behalf.
public sealed class StatusIslandWindow : EdgeWindow
{
    readonly Watcher watcher;
    readonly StripWindow strip;
    readonly HashSet<string> closed = [];   // found closed by a click, until the next scan drops them
    readonly TextBlock tip = Theme.Text("", 11.5, SystemColors.InfoTextBrush);
    IslandModel? model;
    FlatButton? main, more;

    public StatusIslandWindow(Watcher watcher, StripWindow strip, DesktopViews views) : base(views, "AgentBar status", top: true, EdgeLayout.IslandHeight)
    {
        this.watcher = watcher;
        this.strip = strip;
    }

    protected override string? Look()
    {
        closed.RemoveWhere(k => watcher.Last?.Sessions.Any(s => s.Key == k) != true);
        model = IslandModel.From(watcher.Last, watcher.AttentionItems, closed);
        return model == null ? null : $"{model.Text}|{model.Event?.Kind}|{model.Event?.Session.Agent}|{model.More}";
    }

    protected override void Touch() => tip.Text = model?.Event is { } e
        ? model.Text + "\n" + Details(e) + "\n" + L.T("Oturuma gitmek için tıkla", "Click to go to the session")
        : model?.Text + "\n" + L.T("Genel bakış için tıkla", "Click for the overview");

    internal static string Details(AttentionItem e) =>
        (e.Project is { } p ? p + " · " : "") + $"PID {e.Session.RootPid} · "
        + L.T($"{PanelRows.Age(DateTime.UtcNow - e.AtUtc)} önce", $"{PanelRows.Age(DateTime.UtcNow - e.AtUtc)} ago");

    protected override FrameworkElement Draw()
    {
        var m = model!;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var body = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(13, 0, m.More > 0 ? 8 : 14, 0), VerticalAlignment = VerticalAlignment.Center };
        if (m.Event is { } e)
        {
            body.Children.Add(Sign(e.Kind).With(s => s.Margin = new Thickness(0, 0, 8, 0)));
            body.Children.Add(Marks.Image(e.Session.Agent, e.Session.Name, 14, PanelWindow.AgentColour(e.Session.Agent)).With(i => i.Margin = new Thickness(0, 0, 7, 0)));
        }
        else body.Children.Add(Marks.Image("agentbar", "AgentBar", 13, Theme.Secondary).With(i => i.Margin = new Thickness(0, 0, 8, 0)));
        body.Children.Add(Theme.Text(m.Text, 12.5, Theme.Primary, m.Event != null ? FontWeights.SemiBold : FontWeights.Normal)
            .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.MaxWidth = 320; t.TextTrimming = TextTrimming.CharacterEllipsis; }));

        main = new FlatButton(m.Text, Clicked) { Content = body, Height = EdgeLayout.IslandHeight - 2 };
        if (tip.Parent is ToolTip old) old.Content = null;
        main.ToolTip = new ToolTip { Content = tip, Placement = PlacementMode.Bottom };
        row.Children.Add(main);
        more = null;
        if (m.More > 0)
        {
            var name = L.T($"{m.More} oturum daha", $"{m.More} more sessions");
            more = new FlatButton(name, () =>
            {
                if (views.Picker.ShowsAttention) views.Picker.Dismiss();
                else views.Picker.OpenAttention(() => Anchor(more));
            })
            {
                Height = EdgeLayout.IslandHeight - 2, MinWidth = 34, ToolTip = new ToolTip { Content = name, Placement = PlacementMode.Bottom },
                Content = Theme.Text($"+{m.More}", 12, Theme.Primary, FontWeights.SemiBold)
                    .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(6, 0, 9, 0); }),
            };
            row.Children.Add(new System.Windows.Shapes.Rectangle { Width = 1, Height = 16, Fill = Theme.Fg(0.18), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(more);
        }
        return row;
    }

    /// An hourglass or a tick, next to the words that say the same.
    internal static FrameworkElement Sign(AttentionKind kind) => kind == AttentionKind.Waiting
        ? Theme.Hourglass(12, Theme.Warn)
        : Theme.Text("✓", 13, Theme.Good, FontWeights.Bold).With(t => t.VerticalAlignment = VerticalAlignment.Center);

    void Clicked()
    {
        // the session on screen, not whichever comes first by now
        if (model?.Event is not { } e)
        {
            views.Picker.Dismiss();
            strip.TogglePanel(() => Anchor(main));
            return;
        }
        var r = strip.GoTo(e.Session, e);
        if (r == FocusResult.Closed) closed.Add(e.Session.Key);
        if (r != FocusResult.Shown) views.Picker.OpenAttention(() => Anchor(main), (e.Session.Key, r));
        views.Refresh();
    }
}
