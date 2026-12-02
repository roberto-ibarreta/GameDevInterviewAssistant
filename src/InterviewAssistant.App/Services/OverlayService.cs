using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using InterviewAssistant.App.State;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.App.Views;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.App.Services;

/// <summary>Owns the single floating overlay window and its visibility.</summary>
public sealed partial class OverlayService : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly LiveSessionState _state;
    private OverlayWindow? _window;

    [ObservableProperty] private bool _isVisible;

    public OverlayService(ISettingsService settings, LiveSessionState state)
    {
        _settings = settings;
        _state = state;
    }

    public void Show()
    {
        if (_window is null)
        {
            var vm = new OverlayViewModel(_settings, _state, this);
            _window = new OverlayWindow(vm, _settings);
            _window.Closed += (_, _) =>
            {
                _window = null;
                IsVisible = false;
            };
        }
        _window.Show();
        IsVisible = true;
    }

    public void Hide()
    {
        _window?.Hide();
        IsVisible = false;
    }

    public void Toggle()
    {
        if (IsVisible) Hide(); else Show();
    }

    /// <summary>Moves the overlay back to the primary work area (e.g. after a monitor was removed).</summary>
    public void ResetPosition()
    {
        _window?.ResetPosition();
    }

    /// <summary>Applies the default size and position (after "Restore defaults").</summary>
    public void ResetBounds() => _window?.ResetBounds();

    public void Close() => _window?.Close();
}
