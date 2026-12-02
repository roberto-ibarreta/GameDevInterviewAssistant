using System.Windows;
using System.Windows.Controls;

namespace InterviewAssistant.App.Views.Behaviors;

/// <summary>
/// Keeps a <see cref="ScrollViewer"/> at the newest content while it grows (streaming answers). Scrolling up by
/// the user pauses following (<see cref="IsPausedProperty"/>); scrolling back to the bottom, or the content being
/// replaced by a shorter one (a new answer), resumes it.
/// </summary>
public static class AutoScroll
{
    public static readonly DependencyProperty FollowProperty = DependencyProperty.RegisterAttached(
        "Follow", typeof(bool), typeof(AutoScroll), new PropertyMetadata(false, OnFollowChanged));

    public static readonly DependencyProperty IsPausedProperty = DependencyProperty.RegisterAttached(
        "IsPaused", typeof(bool), typeof(AutoScroll), new PropertyMetadata(false));

    public static bool GetFollow(DependencyObject d) => (bool)d.GetValue(FollowProperty);
    public static void SetFollow(DependencyObject d, bool value) => d.SetValue(FollowProperty, value);
    public static bool GetIsPaused(DependencyObject d) => (bool)d.GetValue(IsPausedProperty);
    public static void SetIsPaused(DependencyObject d, bool value) => d.SetValue(IsPausedProperty, value);

    private static void OnFollowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;
        sv.ScrollChanged -= OnScrollChanged;
        if ((bool)e.NewValue) sv.ScrollChanged += OnScrollChanged;
        else SetIsPaused(sv, false);
    }

    /// <summary>Applies one scroll-change notification. Internal for tests.</summary>
    internal static void OnScrollChanged(object sender, ScrollChangedEventArgs e) =>
        Handle((ScrollViewer)sender, e.ExtentHeightChange, e.ViewportHeightChange, e.VerticalChange);

    internal static void Handle(ScrollViewer sv, double extentChange, double viewportChange, double verticalChange)
    {
        const double tolerance = 2;
        var atBottom = sv.VerticalOffset >= sv.ScrollableHeight - tolerance;
        if (extentChange == 0 && viewportChange == 0)
        {
            // Only the offset moved: the user (wheel, keyboard, scrollbar) scrolled. Pause away from the bottom.
            if (verticalChange != 0) SetIsPaused(sv, !atBottom);
            return;
        }
        // The content grew / was replaced, or the window was resized: not a user scroll.
        if (sv.ScrollableHeight <= tolerance) SetIsPaused(sv, false); // everything fits (e.g. a new, short answer)
        if (!GetIsPaused(sv)) sv.ScrollToEnd();
    }
}
