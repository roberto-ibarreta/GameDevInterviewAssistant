using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Windows;
using Microsoft.Extensions.Logging;

namespace InterviewAssistant.App.Services;

/// <summary>
/// System-wide hotkeys (RegisterHotKey) for showing/hiding the overlay, toggling presentation privacy mode and the
/// Live Coding capture / send / clear keys (sent as <see cref="LiveCodingHotkeyMessage"/>). Registration failures
/// (e.g. conflicts with other apps) are reported, not thrown.
/// </summary>
public sealed partial class HotkeyService : ObservableObject, IDisposable
{
    private const int OverlayId = 0xB001;
    private const int PrivacyId = 0xB002;
    private const int CaptureCodeId = 0xB003;
    private const int SendCodeId = 0xB004;
    private const int ClearCodeId = 0xB005;
    private static readonly int[] AllIds = [OverlayId, PrivacyId, CaptureCodeId, SendCodeId, ClearCodeId];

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
            OverlaySettings a = e.Previous.Overlay, b = e.Current.Overlay;
            if (a.ToggleOverlayHotkey != b.ToggleOverlayHotkey || a.PrivacyModeHotkey != b.PrivacyModeHotkey
                || a.CaptureCodeHotkey != b.CaptureCodeHotkey || a.SendCodeHotkey != b.SendCodeHotkey || a.ClearCodeHotkey != b.ClearCodeHotkey)
            {
                Application.Current.Dispatcher.InvokeAsync(() => Register(e.Current.Overlay));
            }
        };
    }

    private void Register(OverlaySettings overlay)
    {
        if (_hwnd == 0) return;
        foreach (var id in AllIds) NativeMethods.UnregisterHotKey(_hwnd, id);
        var results = new[]
        {
            TryRegister(OverlayId, overlay.ToggleOverlayHotkey, "Show/hide overlay"),
            TryRegister(PrivacyId, overlay.PrivacyModeHotkey, "Privacy mode"),
            TryRegister(CaptureCodeId, overlay.CaptureCodeHotkey, "Capture code page"),
            TryRegister(SendCodeId, overlay.SendCodeHotkey, "Send code pages"),
            TryRegister(ClearCodeId, overlay.ClearCodeHotkey, "Clear code pages"),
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
            case CaptureCodeId:
                WeakReferenceMessenger.Default.Send(new LiveCodingHotkeyMessage(LiveCodingHotkey.Capture));
                handled = true;
                break;
            case SendCodeId:
                WeakReferenceMessenger.Default.Send(new LiveCodingHotkeyMessage(LiveCodingHotkey.Send));
                handled = true;
                break;
            case ClearCodeId:
                WeakReferenceMessenger.Default.Send(new LiveCodingHotkeyMessage(LiveCodingHotkey.Clear));
                handled = true;
                break;
        }
        return 0;
    }

    public void Dispose()
    {
        if (_hwnd != 0)
        {
            foreach (var id in AllIds) NativeMethods.UnregisterHotKey(_hwnd, id);
        }
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}

public enum LiveCodingHotkey { Capture, Send, Clear }

/// <summary>A Live Coding hotkey was pressed (handled by the Live Coding page).</summary>
public sealed record LiveCodingHotkeyMessage(LiveCodingHotkey Action);
