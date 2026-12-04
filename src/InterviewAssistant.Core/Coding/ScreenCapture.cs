namespace InterviewAssistant.Core.Coding;

/// <summary>One screenshot of a window, encoded and ready to send (Live Coding "page").</summary>
public sealed record CapturedPage(
    byte[] Image,
    string MediaType,
    int Width,
    int Height,
    string WindowTitle,
    string ProcessName,
    DateTimeOffset CapturedUtc)
{
    /// <summary>16×16 grayscale thumbnail (256 bytes) used only to recognise a repeated capture of the same view.</summary>
    public byte[] Fingerprint { get; init; } = [];
}

/// <summary>Captures the window the user is working in. Implemented in the app (Win32 + WPF imaging).</summary>
public interface IScreenCapture
{
    /// <summary>Captures the foreground window. Throws <see cref="ScreenCaptureException"/> with a user-facing reason.</summary>
    Task<CapturedPage> CaptureActiveWindowAsync(CancellationToken ct);
}

public sealed class ScreenCaptureException(string message, Exception? inner = null) : Exception(message, inner);

public static class PageFingerprint
{
    public const int Size = 16;

    /// <summary>
    /// Mean absolute difference (0–255) between two fingerprints; 255 when they cannot be compared. Scrolling a code
    /// editor by even a few lines shifts every row of text, which moves this far above <see cref="SameViewThreshold"/>.
    /// </summary>
    public static double Distance(byte[] a, byte[] b)
    {
        if (a.Length != Size * Size || b.Length != a.Length) return 255;
        long sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }

    /// <summary>Below this the two captures show the same view (cursor blink, hover highlight, clock).</summary>
    public const double SameViewThreshold = 1.5;

    public static bool IsSameView(CapturedPage a, CapturedPage b) =>
        string.Equals(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase)
        && a.Width == b.Width && a.Height == b.Height
        && Distance(a.Fingerprint, b.Fingerprint) < SameViewThreshold;
}
