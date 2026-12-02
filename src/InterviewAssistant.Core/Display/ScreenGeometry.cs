namespace InterviewAssistant.Core.Display;

/// <summary>Integer rectangle in physical (device) pixels.</summary>
public readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);

    public PixelRect Intersect(PixelRect o)
    {
        var l = Math.Max(Left, o.Left);
        var t = Math.Max(Top, o.Top);
        var r = Math.Min(Right, o.Right);
        var b = Math.Min(Bottom, o.Bottom);
        return r > l && b > t ? new PixelRect(l, t, r - l, b - t) : default;
    }
}

public static class ScreenGeometry
{
    /// <summary>
    /// Ensures a window rectangle is usable on the current monitor layout (multi-monitor aware).
    /// If less than <paramref name="minVisibleFraction"/> of the window, or its top drag strip, is
    /// visible on any work area, the window is moved (and shrunk if needed) into the work area of
    /// the monitor it overlaps most, or the nearest one.
    /// </summary>
    public static PixelRect EnsureVisible(PixelRect window, IReadOnlyList<PixelRect> workAreas, double minVisibleFraction = 0.5, int dragStripHeight = 32)
    {
        if (workAreas.Count == 0) return window;

        long visible = 0;
        var stripVisible = false;
        var strip = new PixelRect(window.Left, window.Top, window.Width, Math.Min(dragStripHeight, window.Height));
        foreach (var wa in workAreas)
        {
            visible += window.Intersect(wa).Area;
            if (strip.Intersect(wa).Area >= strip.Area / 2) stripVisible = true;
        }
        if (window.Area > 0 && visible >= window.Area * minVisibleFraction && stripVisible) return window;

        var target = workAreas.MaxBy(wa => window.Intersect(wa).Area);
        if (target.Area == 0 || window.Intersect(target).Area == 0) target = workAreas.MinBy(wa => DistanceSquared(window, wa));

        var w = Math.Min(window.Width, target.Width);
        var h = Math.Min(window.Height, target.Height);
        var x = Math.Clamp(window.Left, target.Left, target.Right - w);
        var y = Math.Clamp(window.Top, target.Top, target.Bottom - h);
        return new PixelRect(x, y, w, h);
    }

    private static long DistanceSquared(PixelRect a, PixelRect b)
    {
        long acx = a.Left + a.Width / 2, acy = a.Top + a.Height / 2;
        long bcx = b.Left + b.Width / 2, bcy = b.Top + b.Height / 2;
        return (acx - bcx) * (acx - bcx) + (acy - bcy) * (acy - bcy);
    }
}
