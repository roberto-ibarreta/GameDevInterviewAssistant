using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InterviewAssistant.Core.Coding;
using InterviewAssistant.Windows;

namespace InterviewAssistant.App.Services;

/// <summary>
/// Captures the foreground window (Win32, off the UI thread), scales it so the long edge is at most
/// <see cref="MaxLongEdge"/> pixels (Anthropic's documented size that is used without further resizing) and encodes it
/// as PNG, which keeps code text sharp. Screenshots stay in memory; nothing is written to disk here.
/// </summary>
public sealed class ScreenCaptureService(TimeProvider time) : IScreenCapture
{
    public const int MaxLongEdge = 1568;

    public Task<CapturedPage> CaptureActiveWindowAsync(CancellationToken ct) => Task.Run(() =>
    {
        RawWindowImage raw;
        try
        {
            raw = WindowCapture.CaptureForeground(Environment.ProcessId);
        }
        catch (InvalidOperationException ex)
        {
            throw new ScreenCaptureException(ex.Message, ex);
        }
        ct.ThrowIfCancellationRequested();
        return Encode(raw, time.GetUtcNow());
    }, ct);

    internal static CapturedPage Encode(RawWindowImage raw, DateTimeOffset capturedUtc)
    {
        BitmapSource bitmap = BitmapSource.Create(raw.Width, raw.Height, 96, 96, PixelFormats.Bgr32, null, raw.Bgrx, raw.Width * 4);
        var scale = Math.Min(1.0, (double)MaxLongEdge / Math.Max(raw.Width, raw.Height));
        if (scale < 1.0)
        {
            var scaled = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
            // High-quality downscale so small code text stays legible.
            RenderOptions.SetBitmapScalingMode(scaled, BitmapScalingMode.HighQuality);
            bitmap = new WriteableBitmap(scaled);
        }
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);

        return new CapturedPage(stream.ToArray(), Core.Abstractions.LlmImage.Png, bitmap.PixelWidth, bitmap.PixelHeight,
            raw.Title, raw.ProcessName, capturedUtc)
        {
            Fingerprint = Fingerprint(bitmap),
        };
    }

    /// <summary>16×16 grayscale averages of the image (see <see cref="PageFingerprint"/>).</summary>
    internal static byte[] Fingerprint(BitmapSource bitmap)
    {
        const int n = PageFingerprint.Size;
        var small = new TransformedBitmap(bitmap, new ScaleTransform((double)n / bitmap.PixelWidth, (double)n / bitmap.PixelHeight));
        var gray = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);
        if (gray.PixelWidth != n || gray.PixelHeight != n) return [];
        var pixels = new byte[n * n];
        gray.CopyPixels(pixels, n, 0);
        return pixels;
    }
}
