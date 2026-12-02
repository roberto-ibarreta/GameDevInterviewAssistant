using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using InterviewAssistant.App.Views.Behaviors;
using InterviewAssistant.Core.Settings;

namespace IntegrationTests;

public class OverlayBehaviorTests
{
    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "STA test timed out");
        Assert.True(failure is null, failure?.ToString());
    }

    /// <summary>Lays out the viewer and lets ScrollChanged handlers run (they are raised on the dispatcher).</summary>
    private static void Layout(ScrollViewer sv, double height = 100)
    {
        sv.Measure(new Size(200, height));
        sv.Arrange(new Rect(0, 0, 200, height));
        sv.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    [Fact]
    public void Auto_scroll_follows_growing_content_pauses_when_scrolled_up_and_resumes_at_the_bottom()
    {
        RunSta(() =>
        {
            var content = new Border { Height = 50 };
            var sv = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutoScroll.SetFollow(sv, true);
            Layout(sv);

            content.Height = 400; // the answer streams
            Layout(sv);
            Assert.Equal(sv.ScrollableHeight, sv.VerticalOffset, 1);
            Assert.False(AutoScroll.GetIsPaused(sv));

            sv.ScrollToVerticalOffset(20); // the user scrolls up to re-read
            Layout(sv);
            Assert.True(AutoScroll.GetIsPaused(sv));

            content.Height = 600; // more text arrives: the position is kept
            Layout(sv);
            Assert.Equal(20, sv.VerticalOffset, 1);

            sv.ScrollToEnd(); // back at the bottom: following resumes
            Layout(sv);
            Assert.False(AutoScroll.GetIsPaused(sv));
            content.Height = 800;
            Layout(sv);
            Assert.Equal(sv.ScrollableHeight, sv.VerticalOffset, 1);

            sv.ScrollToVerticalOffset(0);
            Layout(sv);
            Assert.True(AutoScroll.GetIsPaused(sv));
            content.Height = 60; // a new, short answer replaces the old one
            Layout(sv);
            Assert.False(AutoScroll.GetIsPaused(sv));

            content.Height = 500; // following again; then the window is resized
            Layout(sv);
            Layout(sv, 40);
            Assert.False(AutoScroll.GetIsPaused(sv)); // a resize is not a user scroll
            Assert.Equal(sv.ScrollableHeight, sv.VerticalOffset, 1);
        });
    }

    [Fact]
    public void Overlay_settings_clamp_new_values_and_default_safely()
    {
        var o = new OverlaySettings { BackgroundOpacity = 0, CaptionLineSpacing = 9 }.Normalize();
        Assert.Equal(0.3, o.BackgroundOpacity);
        Assert.Equal(2.0, o.CaptionLineSpacing);
        var d = new OverlaySettings { BackgroundOpacity = double.NaN, CaptionLineSpacing = double.NaN }.Normalize();
        Assert.Equal(1.0, d.BackgroundOpacity);
        Assert.Equal(1.35, d.CaptionLineSpacing);
        Assert.False(new OverlaySettings().AutoScroll); // opt-in: the overlay stays at the question by default
        Assert.False(new OverlaySettings().LockPosition);
    }
}
