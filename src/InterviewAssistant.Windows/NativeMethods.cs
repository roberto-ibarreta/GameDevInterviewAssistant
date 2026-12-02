using System.Runtime.InteropServices;
using InterviewAssistant.Core.Display;

namespace InterviewAssistant.Windows;

/// <summary>
/// Win32 interop used by the overlay and hotkeys. Deliberately does NOT include
/// SetWindowDisplayAffinity: the application does not hide itself from screen capture.
/// </summary>
public static partial class NativeMethods
{
    public const int WM_HOTKEY = 0x0312;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(nint hWnd, int id);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    private const int ASFW_ANY = -1;

    [LibraryImport("user32.dll", EntryPoint = "AllowSetForegroundWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindowNative(int processId);

    /// <summary>
    /// Called by a second launch (which owns the foreground) before it asks the running instance to show its window,
    /// so Windows lets that window come to the front instead of only flashing in the taskbar.
    /// </summary>
    public static void AllowAnyProcessToSetForeground() => AllowSetForegroundWindowNative(ASFW_ANY);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdc, ref RECT rect, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);

    /// <summary>Makes the window not take focus when clicked (WS_EX_NOACTIVATE) and hides it from Alt+Tab.</summary>
    public static void SetNoActivate(nint hwnd, bool noActivate)
    {
        var style = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        style = noActivate ? style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW : style & ~WS_EX_NOACTIVATE & ~WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)style);
    }

    /// <summary>Work areas (excluding taskbars) of all monitors, in physical pixels.</summary>
    public static IReadOnlyList<PixelRect> GetMonitorWorkAreas()
    {
        var list = new List<PixelRect>();
        EnumDisplayMonitors(0, 0, (nint h, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(h, ref info))
            {
                var w = info.rcWork;
                list.Add(new PixelRect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top));
            }
            return true;
        }, 0);
        return list;
    }

    public static PixelRect? GetWindowRect(nint hwnd) =>
        GetWindowRect(hwnd, out RECT r) ? new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;

    public static void MoveWindow(nint hwnd, PixelRect rect) =>
        SetWindowPos(hwnd, 0, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOZORDER | SWP_NOACTIVATE);

    /// <summary>Moves the window onto a visible monitor if the layout changed (monitor unplugged etc.).</summary>
    public static bool EnsureWindowVisible(nint hwnd)
    {
        if (GetWindowRect(hwnd) is not { } current) return false;
        var fixedRect = ScreenGeometry.EnsureVisible(current, GetMonitorWorkAreas());
        if (fixedRect == current) return false;
        MoveWindow(hwnd, fixedRect);
        return true;
    }
}
