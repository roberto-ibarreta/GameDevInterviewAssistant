using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace InterviewAssistant.App.Views.Behaviors;

/// <summary>
/// Exposes a TextBox caret position as a bindable property (the split point of a transcript line).
/// Set <c>Track="True"</c> to start updating <c>CaretIndex</c> from the TextBox.
/// </summary>
public static class CaretTracking
{
    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached(
        "Track", typeof(bool), typeof(CaretTracking), new PropertyMetadata(false, OnTrackChanged));

    public static readonly DependencyProperty CaretIndexProperty = DependencyProperty.RegisterAttached(
        "CaretIndex", typeof(int), typeof(CaretTracking),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault) { DefaultUpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });

    public static bool GetTrack(DependencyObject o) => (bool)o.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject o, bool value) => o.SetValue(TrackProperty, value);
    public static int GetCaretIndex(DependencyObject o) => (int)o.GetValue(CaretIndexProperty);
    public static void SetCaretIndex(DependencyObject o, int value) => o.SetValue(CaretIndexProperty, value);

    private static void OnTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        if (e.NewValue is true) box.SelectionChanged += OnSelectionChanged;
        else box.SelectionChanged -= OnSelectionChanged;
    }

    private static void OnSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) SetCaretIndex(box, box.CaretIndex);
    }
}
