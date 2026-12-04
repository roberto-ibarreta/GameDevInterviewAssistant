using System.Diagnostics;
using System.Runtime.InteropServices;

namespace InterviewAssistant.Windows;

/// <summary>Raw pixels of a captured window: 32-bit BGRX, top-down, <see cref="Width"/> × 4 bytes per row.</summary>
public sealed record RawWindowImage(int Width, int Height, byte[] Bgrx, string Title, string ProcessName);

/// <summary>
/// Captures the foreground window for Live Coding (the window the candidate is working in: editor, browser, shared
/// screen). <c>PrintWindow(PW_RENDERFULLCONTENT)</c> renders the window itself, so a topmost overlay above it does not
/// end up in the screenshot; if that yields a blank image (some GPU-composed apps), the visible screen area is copied
/// instead. This reads other windows' pixels only when the user presses the capture hotkey; it does nothing to hide
/// this application from anyone else's capture.
/// </summary>
public static partial class WindowCapture
{
    /// <summary>Larger captures are refused (a 8K monitor is 7680×4320).</summary>
    public const int MaxDimension = 8192;

    /// <exception cref="InvalidOperationException">With a user-facing reason when nothing can be captured.</exception>
    public static RawWindowImage CaptureForeground(int ownProcessId)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) throw new InvalidOperationException("No window is active. Click the window with the code, then press the capture key again.");
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == (uint)ownProcessId)
            throw new InvalidOperationException("This app's own window is active. Click the editor or browser with the code, then press the capture key again.");
        if (IsIconic(hwnd)) throw new InvalidOperationException("The active window is minimized.");

        if (!GetWindowRect(hwnd, out var window)) throw new InvalidOperationException("Could not read the active window's position.");
        // The visible frame excludes Windows 10/11's invisible resize borders, which GetWindowRect includes.
        var frame = DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT f, Marshal.SizeOf<RECT>()) == 0 ? f : window;
        int width = window.Right - window.Left, height = window.Bottom - window.Top;
        if (width <= 0 || height <= 0) throw new InvalidOperationException("The active window has no visible area.");
        if (width > MaxDimension || height > MaxDimension) throw new InvalidOperationException("The active window is too large to capture.");

        var pixels = Render(width, height, hdc => PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT));
        if (pixels is null || IsBlank(pixels))
        {
            // Fallback: copy what is on screen (anything above the window, including the overlay, is copied too).
            pixels = Render(width, height, hdc =>
            {
                var screen = GetDC(0);
                try { return BitBlt(hdc, 0, 0, width, height, screen, window.Left, window.Top, SRCCOPY | CAPTUREBLT); }
                finally { ReleaseDC(0, screen); }
            }) ?? throw new InvalidOperationException("Windows did not return an image of the active window.");
        }

        var cropped = Crop(pixels, width, frame.Left - window.Left, frame.Top - window.Top,
            Math.Min(frame.Right, window.Right) - Math.Max(frame.Left, window.Left),
            Math.Min(frame.Bottom, window.Bottom) - Math.Max(frame.Top, window.Top), height, out var cw, out var ch);
        return new RawWindowImage(cw, ch, cropped, Title(hwnd), ProcessName(pid));
    }

    private static byte[]? Render(int width, int height, Func<nint, bool> draw)
    {
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        ReleaseDC(0, screen);
        var info = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFO>(),
            biWidth = width,
            biHeight = -height, // top-down rows
            biPlanes = 1,
            biBitCount = 32,
        };
        var bitmap = CreateDIBSection(dc, ref info, 0, out var bits, 0, 0);
        if (bitmap == 0)
        {
            DeleteDC(dc);
            return null;
        }
        var old = SelectObject(dc, bitmap);
        try
        {
            if (!draw(dc)) return null;
            GdiFlush();
            var result = new byte[width * height * 4];
            Marshal.Copy(bits, result, 0, result.Length);
            return result;
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    /// <summary>All-black (or all one colour) renders mean PrintWindow could not draw this window.</summary>
    internal static bool IsBlank(byte[] bgrx)
    {
        if (bgrx.Length < 4) return true;
        byte b = bgrx[0], g = bgrx[1], r = bgrx[2];
        var step = Math.Max(4, bgrx.Length / 4096 / 4 * 4);   // ~4096 samples
        for (var i = 0; i + 2 < bgrx.Length; i += step)
            if (bgrx[i] != b || bgrx[i + 1] != g || bgrx[i + 2] != r) return false;
        return true;
    }

    internal static byte[] Crop(byte[] src, int srcWidth, int x, int y, int w, int h, int srcHeight, out int outWidth, out int outHeight)
    {
        x = Math.Clamp(x, 0, srcWidth - 1);
        y = Math.Clamp(y, 0, srcHeight - 1);
        w = Math.Clamp(w, 1, srcWidth - x);
        h = Math.Clamp(h, 1, srcHeight - y);
        (outWidth, outHeight) = (w, h);
        if (x == 0 && y == 0 && w == srcWidth && h == srcHeight) return src;
        var dst = new byte[w * h * 4];
        for (var row = 0; row < h; row++)
            Buffer.BlockCopy(src, ((y + row) * srcWidth + x) * 4, dst, row * w * 4, w * 4);
        return dst;
    }

    private static string Title(nint hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return "";
        var buffer = new char[length + 1];
        int copied;
        unsafe
        {
            fixed (char* p = buffer) copied = GetWindowTextW(hwnd, p, buffer.Length);
        }
        return new string(buffer, 0, Math.Clamp(copied, 0, length));
    }

    private static string ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ""; }
    }

    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public int bmiColors;
    }

    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hWnd, out uint processId);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hWnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hWnd, out RECT rect);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint hWnd, nint hdc, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hWnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hWnd, nint hdc);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetWindowTextLengthW(nint hWnd);
    [LibraryImport("user32.dll")] private static unsafe partial int GetWindowTextW(nint hWnd, char* text, int maxCount);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out RECT value, int size);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint hdc);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint hdc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint hdc, ref BITMAPINFO info, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint hdc, nint obj);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint hdcDest, int x, int y, int w, int h, nint hdcSrc, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GdiFlush();
}
