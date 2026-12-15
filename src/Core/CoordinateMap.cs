using System;

namespace ApapNext.Core;

public readonly record struct PixelPoint(int X, int Y);
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

public static class CoordinateMap
{
    public static PixelPoint NormalizedToClient(double nx, double ny, int clientWidth, int clientHeight)
    {
        if (clientWidth <= 0 || clientHeight <= 0)
            return new PixelPoint(0, 0);

        var cx = Math.Clamp(nx, 0.0, 1.0);
        var cy = Math.Clamp(ny, 0.0, 1.0);
        var x = Math.Clamp((int)Math.Round(cx * (clientWidth - 1)), 0, clientWidth - 1);
        var y = Math.Clamp((int)Math.Round(cy * (clientHeight - 1)), 0, clientHeight - 1);
        return new PixelPoint(x, y);
    }

    public static PixelPoint NormalizedToScreen(double nx, double ny, PixelRect clientOnScreen)
    {
        var local = NormalizedToClient(nx, ny, clientOnScreen.Width, clientOnScreen.Height);
        return new PixelPoint(clientOnScreen.X + local.X, clientOnScreen.Y + local.Y);
    }

    public static PixelRect NormalizedRoiToClient(double nx, double ny, double nw, double nh, int clientWidth, int clientHeight)
    {
        if (clientWidth <= 0 || clientHeight <= 0)
            return new PixelRect(0, 0, 0, 0);

        var x0 = Math.Clamp((int)Math.Floor(Math.Clamp(nx, 0.0, 1.0) * clientWidth), 0, clientWidth);
        var y0 = Math.Clamp((int)Math.Floor(Math.Clamp(ny, 0.0, 1.0) * clientHeight), 0, clientHeight);
        var x1 = Math.Clamp((int)Math.Ceiling(Math.Clamp(nx + nw, 0.0, 1.0) * clientWidth), x0, clientWidth);
        var y1 = Math.Clamp((int)Math.Ceiling(Math.Clamp(ny + nh, 0.0, 1.0) * clientHeight), y0, clientHeight);
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    public static bool TryIntersectRect(PixelRect a, PixelRect b, out PixelRect intersection)
    {
        var x0 = Math.Max(a.X, b.X);
        var y0 = Math.Max(a.Y, b.Y);
        var x1 = Math.Min(a.X + a.Width, b.X + b.Width);
        var y1 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        if (x1 <= x0 || y1 <= y0)
        {
            intersection = default;
            return false;
        }
        intersection = new PixelRect(x0, y0, x1 - x0, y1 - y0);
        return true;
    }
}
