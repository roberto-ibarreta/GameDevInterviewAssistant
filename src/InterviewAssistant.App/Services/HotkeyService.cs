using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.ComponentModel;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Windows;
using Microsoft.Extensions.Logging;

namespace InterviewAssistant.App.Services;

/// <summary>
/// System-wide hotkeys (RegisterHotKey) for showing/hiding the overlay and toggling presentation
/// privacy mode. Registration failures (e.g. conflicts with other apps) are reported, not thrown.
/// </summary>
public sealed partial class HotkeyService : ObservableObject, IDisposable
{
    private const int OverlayId = 0xB001;
    private const int PrivacyId = 0xB002;

    private readonly ISettingsService _settings;
    private readonly OverlayService _overlay;
    private readonly LiveSessionState _state;
    private readonly ILogger<HotkeyService> _log;
    private HwndSource? _source;
    private nint _hwnd;

    [ObservableProperty] private string _status = "Not registered";

    public HotkeyService(ISettingsService settings, OverlayService overlay, LiveSessionState state, ILogger<HotkeyService> log)
    {
        _settings = settings;
        _overlay = overlay;
        _state = state;
        _log = log;
    }

    public void Attach(Window window)
    {
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        Register(_settings.Current.Overlay);
        _settings.Changed += (_, e) =>
        {
            if (e.Previous.Overlay.ToggleOverlayHotkey != e.Current.Overlay.ToggleOverlayHotkey
                || e.Previous.Overlay.PrivacyModeHotkey != e.Current.Overlay.PrivacyModeHotkey)
            {
                Application.Current.Dispatcher.InvokeAsync(() => Register(e.Current.Overlay));
            }
        };
    }

    private void Register(OverlaySettings overlay)
    {
        if (_hwnd == 0) return;
        NativeMethods.UnregisterHotKey(_hwnd, OverlayId);
        NativeMethods.UnregisterHotKey(_hwnd, PrivacyId);
        var results = new[]
        {
            TryRegister(OverlayId, overlay.ToggleOverlayHotkey, "Show/hide overlay"),
            TryRegister(PrivacyId, overlay.PrivacyModeHotkey, "Privacy mode"),
        };
        Status = string.Join(" · ", results);
    }

    private string TryRegister(int id, string text, string label)
    {
        if (!HotkeyGesture.TryParse(text, out var gesture)) return $"{label}: invalid gesture '{text}'";
        if (NativeMethods.RegisterHotKey(_hwnd, id, (uint)(gesture.Modifiers | HotkeyModifiers.NoRepeat), gesture.VirtualKey))
            return $"{label}: {gesture}";
        var error = Marshal.GetLastPInvokeError();
        _log.LogWarning("Could not register hotkey {Gesture} for {Label} (Win32 error {Error})", gesture, label, error);
        return $"{label}: {gesture} unavailable (in use by another app?)";
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_HOTKEY) return 0;
        switch ((int)wParam)
        {
            case OverlayId:
                _overlay.Toggle();
                handled = true;
                break;
            case PrivacyId:
                _state.PrivacyMode = !_state.PrivacyMode;
                handled = true;
                break;
        }
        return 0;
    }

    public void Dispose()
    {
        if (_hwnd != 0)
        {
            NativeMethods.UnregisterHotKey(_hwnd, OverlayId);
            NativeMethods.UnregisterHotKey(_hwnd, PrivacyId);
        }
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
