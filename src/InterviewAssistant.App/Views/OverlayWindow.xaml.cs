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
        DragHandle.MouseLeftButtonDown += OnDragHandleMouseDown;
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

    private void OnDragHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.Current.Overlay.LockPosition) return;
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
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
