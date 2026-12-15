using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Xunit;
using ScrollTrack = System.Windows.Controls.Primitives.Track;

namespace AgentBar.Tests;

public sealed class ScrollbarTests
{
    static void RunSta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new AggregateException(error);
    }

    [Fact]
    public void OverlayScrollViewer_DoesNotStealContentWidthAndUsesSlimPill() => RunSta(() =>
    {
        Theme.Reload("dark");
        var content = new StackPanel();
        for (var i = 0; i < 20; i++)
            content.Children.Add(new Border { Height = 24 });

        var viewer = new ScrollViewer
        {
            Width = 288,
            Height = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content,
        };
        Theme.StyleScrolling(viewer);

        viewer.Measure(new Size(288, 160));
        viewer.Arrange(new Rect(0, 0, 288, 160));
        viewer.UpdateLayout();

        var presenter = Assert.IsType<ScrollContentPresenter>(viewer.Template.FindName("PART_ScrollContentPresenter", viewer));
        var bar = Assert.IsType<ScrollBar>(viewer.Template.FindName("PART_VerticalScrollBar", viewer));

        // Overlay scroll bar must float over the right edge without shrinking content width.
        Assert.Equal(288, presenter.ActualWidth, precision: 1);
        Assert.Equal(HorizontalAlignment.Right, bar.HorizontalAlignment);
        Assert.True(Panel.GetZIndex(bar) >= 1);
        Assert.Equal(Theme.ScrollBarHitWidth, bar.Width);
        Assert.Equal(Visibility.Visible, bar.Visibility);

        bar.ApplyTemplate();
        var rail = Assert.IsType<Border>(bar.Template.FindName("PART_Rail", bar));
        var track = Assert.IsType<ScrollTrack>(bar.Template.FindName("PART_Track", bar));
        Assert.Equal(0.0, rail.Opacity);

        // Trigger initialization just like Loaded does.
        track.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.NotNull(track.Thumb);
        track.Thumb!.ApplyTemplate();
        var pill = Assert.IsType<Border>(track.Thumb.Template.FindName("PART_Pill", track.Thumb));
        Assert.Equal(Theme.ScrollPillRestWidth, pill.Width);
        Assert.True(pill.Width <= 3.0);
    });

    [Fact]
    public void OverlayScrollViewer_WorksInLightThemeAndWhenContentFits() => RunSta(() =>
    {
        Theme.Reload("light");
        var viewer = new ScrollViewer
        {
            Width = 288,
            Height = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border { Height = 80 },
        };
        Theme.StyleScrolling(viewer);

        viewer.Measure(new Size(288, 200));
        viewer.Arrange(new Rect(0, 0, 288, 200));
        viewer.UpdateLayout();

        var bar = Assert.IsType<ScrollBar>(viewer.Template.FindName("PART_VerticalScrollBar", viewer));
        Assert.Equal(Visibility.Collapsed, bar.Visibility);
    });
}
