using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InterviewAssistant.App.Services;
using InterviewAssistant.Core.Coding;
using InterviewAssistant.Windows;

namespace IntegrationTests;

public class ScreenCaptureTests
{
    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "STA test timed out");
        Assert.True(failure is null, failure?.ToString());
    }

    /// <summary>A light "editor" with dark text-like bars every <paramref name="lineHeight"/> rows, scrolled by <paramref name="scrollLines"/>.</summary>
    private static RawWindowImage Editor(int width, int height, int scrollLines = 0, int lineHeight = 18, string process = "Code")
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var line = (y / lineHeight) + scrollLines;
            var inText = y % lineHeight is > 4 and < 13;
            var length = 80 + (line * 37 % 9) * 60;   // each source line has its own length
            for (var x = 0; x < width; x++)
            {
                var dark = inText && x > 40 && x < 40 + length && (x / 7 + line) % 5 != 0;
                var v = dark ? (byte)40 : (byte)245;
                var i = (y * width + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = v;
            }
        }
        return new RawWindowImage(width, height, pixels, "Solution.cs - Visual Studio Code", process);
    }

    [Fact]
    public void Crop_and_blank_detection()
    {
        // 4×2 image, crop the middle 2×1 of the second row.
        var src = Enumerable.Range(0, 4 * 2 * 4).Select(i => (byte)i).ToArray();
        var cropped = WindowCapture.Crop(src, 4, 1, 1, 2, 1, 2, out var w, out var h);
        Assert.Equal((2, 1), (w, h));
        Assert.Equal(src[20..28], cropped);
        Assert.Same(src, WindowCapture.Crop(src, 4, 0, 0, 4, 2, 2, out _, out _));   // nothing to crop

        Assert.True(WindowCapture.IsBlank(new byte[400 * 4]));
        var notBlank = new byte[400 * 4];
        notBlank[800] = 255;
        Assert.False(WindowCapture.IsBlank(notBlank));
    }

    [Fact]
    public void Large_windows_are_scaled_to_the_documented_long_edge_and_encoded_as_png() => RunSta(() =>
    {
        var page = ScreenCaptureService.Encode(Editor(2560, 1440), DateTimeOffset.UnixEpoch);
        Assert.Equal("image/png", page.MediaType);
        Assert.Equal((ScreenCaptureService.MaxLongEdge, 882), (page.Width, page.Height));   // 1440 × 1568/2560
        var decoded = BitmapDecoder.Create(new MemoryStream(page.Image), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal((page.Width, page.Height), (decoded.PixelWidth, decoded.PixelHeight));
        Assert.Equal(PageFingerprint.Size * PageFingerprint.Size, page.Fingerprint.Length);
        Assert.Equal(("Solution.cs - Visual Studio Code", "Code"), (page.WindowTitle, page.ProcessName));

        var small = ScreenCaptureService.Encode(Editor(800, 600), DateTimeOffset.UnixEpoch);
        Assert.Equal((800, 600), (small.Width, small.Height));                                  // never upscaled
    });

    [Fact]
    public void A_repeated_capture_is_the_same_view_but_a_scrolled_page_is_not() => RunSta(() =>
    {
        var first = ScreenCaptureService.Encode(Editor(1600, 1000), DateTimeOffset.UnixEpoch);
        var again = ScreenCaptureService.Encode(Editor(1600, 1000), DateTimeOffset.UnixEpoch.AddSeconds(5));
        var scrolledBy3 = ScreenCaptureService.Encode(Editor(1600, 1000, scrollLines: 3), DateTimeOffset.UnixEpoch);
        var nextPage = ScreenCaptureService.Encode(Editor(1600, 1000, scrollLines: 50), DateTimeOffset.UnixEpoch);
        var otherApp = ScreenCaptureService.Encode(Editor(1600, 1000, process: "chrome"), DateTimeOffset.UnixEpoch);

        Assert.True(PageFingerprint.IsSameView(first, again));
        Assert.False(PageFingerprint.IsSameView(first, scrolledBy3), $"distance {PageFingerprint.Distance(first.Fingerprint, scrolledBy3.Fingerprint):F2}");
        Assert.False(PageFingerprint.IsSameView(first, nextPage));
        Assert.False(PageFingerprint.IsSameView(first, otherApp));
    });

    /// <summary>Opt-in: captures whatever window is in front (GDIA_HARDWARE_TESTS=1).</summary>
    [Fact]
    public async Task Captures_the_real_foreground_window()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GDIA_HARDWARE_TESTS") == "1", "Set GDIA_HARDWARE_TESTS=1 to capture the real foreground window.");
        var page = await new ScreenCaptureService(TimeProvider.System).CaptureActiveWindowAsync(CancellationToken.None);
        Assert.True(page.Image.Length > 1000);
        Assert.True(Math.Max(page.Width, page.Height) <= ScreenCaptureService.MaxLongEdge);
        if (Environment.GetEnvironmentVariable("GDIA_CAPTURE_OUT") is { Length: > 0 } path) await File.WriteAllBytesAsync(path, page.Image);
    }
}
