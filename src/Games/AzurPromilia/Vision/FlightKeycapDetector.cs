using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>
/// Zero-allocation dual-keycap (Space / Ctrl) flight posture detector.
/// Checks white pill fill and dark glyph contrast ratios scaled from 1920x1080.
/// </summary>
public static class FlightKeycapDetector
{
    public static bool IsAirborne(Frame frame)
    {
        var c = frame.Content;
        if (c.Width < 320 || c.Height < 180) return false;
        long offset = (long)c.Y * frame.Stride + (long)c.X * 4;
        if (offset < 0 || offset >= frame.Pixels.Length) return false;
        return IsAirborne(frame.Pixels.AsSpan((int)offset), c.Width, c.Height, frame.Stride, 4);
    }

    public static bool IsAirborne(ReadOnlySpan<byte> pixels, int width, int height, int stride, int channels)
    {
        if (channels is not (3 or 4) || width < 320 || height < 180 || stride < (long)width * channels ||
            (height - 1L) * stride + (long)width * channels > pixels.Length)
            return false;

        double scale = height / 1080.0;
        bool Pill(ReadOnlySpan<byte> data, int left, int top, int right, int bottom)
        {
            // Anchor to right HUD edge at 1920x1080 reference; scales proportionally across 720p-4K and ultrawide.
            int x0 = width - (int)Math.Round((1920 - left) * scale);
            int x1 = width - (int)Math.Round((1920 - right) * scale);
            int y0 = (int)Math.Round(top * scale);
            int y1 = (int)Math.Round(bottom * scale);
            int size = (x1 - x0) * (y1 - y0);
            if (size <= 0 || x0 < 0 || y0 < 0 || x1 > width || y1 > height) return false;
            int white = 0, dark = 0;
            for (int y = y0; y < y1; y++)
            {
                var row = data[(y * stride)..];
                for (int i = x0 * channels; i < x1 * channels; i += channels)
                {
                    int b = row[i], g = row[i + 1], r = row[i + 2];
                    int min = Math.Min(b, Math.Min(g, r));
                    int max = Math.Max(b, Math.Max(g, r));
                    if (min >= 200 && max - min <= 30) white++;
                    if (max <= 155) dark++;
                }
            }
            return (double)white / size is >= 0.45 and <= 0.88 && (double)dark / size is >= 0.08 and <= 0.40;
        }

        // Right-edge ascend (Space) and descend (Ctrl) keycap pills at 1920x1080 reference.
        return Pill(pixels, 1792, 603, 1859, 624) && Pill(pixels, 1836, 639, 1861, 662);
    }

    public static PixelRect KeycapZone(PixelRect content)
    {
        double scale = content.Height / 1080.0;
        int x = content.X + content.Width - (int)Math.Round((1920 - 1788) * scale);
        int y = content.Y + (int)Math.Round(598 * scale);
        int w = Math.Max(1, (int)Math.Round(80 * scale));
        int h = Math.Max(1, (int)Math.Round(70 * scale));
        return new PixelRect(x, y, w, h).Intersect(content);
    }
}
