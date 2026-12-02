using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Windows;
using Microsoft.Win32;

namespace InterviewAssistant.App.Views;

/// <summary>
/// Floating overlay. Code-behind only handles window mechanics: dragging, no-activate style,
/// position persistence and keeping the window on a connected monitor.
/// It intentionally does not exclude itself from screen capture.
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly ISettingsService _settings;
    private readonly DispatcherTimer _saveBoundsTimer;
    private nint _hwnd;

    public OverlayWindow(OverlayViewModel viewModel, ISettingsService settings)
    {
        InitializeComponent();
        DataContext = viewModel;
        _settings = settings;
        _saveBoundsTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => SaveBounds(), Dispatcher);
        _saveBoundsTimer.Stop();

        RestoreSavedBounds(settings.Current.Overlay);
        PreviewMouseLeftButtonDown += OnOverlayPreviewMouseDown;
        PreviewMouseMove += OnOverlayPreviewMouseMove;
        PreviewMouseLeftButtonUp += (_, _) => _dragStart = null;
        SourceInitialized += OnSourceInitialized;
        LocationChanged += (_, _) => ScheduleSave();
        SizeChanged += (_, _) => ScheduleSave();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        settings.Changed += OnSettingsChanged;
        Closed += (_, _) => settings.Changed -= OnSettingsChanged;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetNoActivate(_hwnd, _settings.Current.Overlay.AvoidFocusStealing);
        NativeMethods.EnsureWindowVisible(_hwnd);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Previous.Overlay.AvoidFocusStealing == e.Current.Overlay.AvoidFocusStealing) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_hwnd != 0) NativeMethods.SetNoActivate(_hwnd, e.Current.Overlay.AvoidFocusStealing);
        });
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (_hwnd != 0) NativeMethods.EnsureWindowVisible(_hwnd);
        });

    /// <summary>Where a possible drag started (window coordinates); null when the press was on a control or the overlay is locked.</summary>
    private Point? _dragStart;

    // The whole overlay is a drag surface. Preview events are used because the answer ScrollViewer marks
    // MouseLeftButtonDown handled. The move only starts past the system drag threshold, so clicks still click.
    private void OnOverlayPreviewMouseDown(object sender, MouseButtonEventArgs e) =>
        _dragStart = !_settings.Current.Overlay.LockPosition && !IsInteractive(e.OriginalSource as DependencyObject)
            ? e.GetPosition(this)
            : null;

    private void OnOverlayPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStart = null;
            return;
        }
        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    /// <summary>Controls that own their mouse input (buttons, expander headers, scrollbars, text input, resize grip).</summary>
    private bool IsInteractive(DependencyObject? element)
    {
        for (var current = element; current is not null && !ReferenceEquals(current, this); current = Parent(current))
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.Thumb
                or System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.Selector or System.Windows.Controls.Slider
                or System.Windows.Controls.Primitives.ResizeGrip or System.Windows.Documents.Hyperlink)
                return true;
        }
        return false;

        static DependencyObject? Parent(DependencyObject d) =>
            d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
    }

    private void RestoreSavedBounds(OverlaySettings o)
    {
        Width = o.Width;
        Height = o.Height;
        if (!double.IsNaN(o.Left) && !double.IsNaN(o.Top))
        {
            Left = o.Left;
            Top = o.Top;
        }
        else
        {
            PlaceDefault();
        }
    }

    private void PlaceDefault()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 24;
        Top = area.Top + 24;
    }

    public void ResetBounds()
    {
        var o = new OverlaySettings();
        Width = o.Width;
        Height = o.Height;
        ResetPosition();
    }

    public void ResetPosition()
    {
        PlaceDefault();
        SaveBounds();
    }

    private void ScheduleSave()
    {
        _saveBoundsTimer.Stop();
        _saveBoundsTimer.Start();
    }

    private void SaveBounds()
    {
        _saveBoundsTimer.Stop();
        if (!IsLoaded || WindowState != WindowState.Normal) return;
        double left = Left, top = Top, width = ActualWidth, height = ActualHeight;
        _ = _settings.UpdateAsync(s => s with { Overlay = s.Overlay with { Left = left, Top = top, Width = width, Height = height } });
    }
}
