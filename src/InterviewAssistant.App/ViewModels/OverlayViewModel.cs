using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.App.ViewModels;

public sealed partial class OverlayViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly OverlayService _overlay;

    [ObservableProperty] private bool _isCompact;
    [ObservableProperty] private double _windowOpacity;
    [ObservableProperty] private bool _topmost;
    [ObservableProperty] private double _backgroundOpacity = 1;
    [ObservableProperty] private double _captionLineHeight = 19;
    [ObservableProperty] private bool _locked;
    [ObservableProperty] private bool _autoScroll;

    public OverlayViewModel(ISettingsService settings, LiveSessionState state, OverlayService overlay)
    {
        _settings = settings;
        _overlay = overlay;
        State = state;
        Apply(settings.Current.Overlay);
        settings.Changed += (_, e) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => Apply(e.Current.Overlay));
    }

    public LiveSessionState State { get; }
    public DisplayState Display => State.Display;

    private void Apply(OverlaySettings o)
    {
        IsCompact = o.Layout == OverlayLayout.Compact;
        WindowOpacity = o.Opacity;
        Topmost = o.AlwaysOnTop;
        BackgroundOpacity = o.BackgroundOpacity;
        CaptionLineHeight = Math.Round(o.CaptionFontSize * o.CaptionLineSpacing, 1);
        Locked = o.LockPosition;
        AutoScroll = o.AutoScroll;
    }

    /// <summary>Pin / unpin: locks the overlay's position and size.</summary>
    [RelayCommand]
    private Task ToggleLockAsync() => _settings.UpdateAsync(s => s with { Overlay = s.Overlay with { LockPosition = !s.Overlay.LockPosition } });

    [RelayCommand]
    private Task ToggleCompactAsync() => _settings.UpdateAsync(s => s with
    {
        Overlay = s.Overlay with { Layout = s.Overlay.Layout == OverlayLayout.Compact ? OverlayLayout.Expanded : OverlayLayout.Compact },
    });

    [RelayCommand]
    private void TogglePrivacy() => State.PrivacyMode = !State.PrivacyMode;

    [RelayCommand]
    private void Hide() => _overlay.Hide();
}
