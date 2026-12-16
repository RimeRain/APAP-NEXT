using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia.Perception;
using System.Diagnostics;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia;

public sealed record MinimapFix(long FrameTime, double X, double Y, double Score, double Margin, double Scale, bool Native = false, double SigmaMeters = 0);

// Single consumer. A rejected frame never advances the search origin.
public sealed class MinimapTracker : IDisposable
{
    public double UnitsPerMeter { get; }
    private const int Radius = 83, Search = 64;
    private readonly Mat atlas = new();
    private readonly double density;

    // Use the winning template size, not a fixed zoom across resolutions and maps.
    public double UnitsPerPixel(MinimapFix fix, int height) =>
        fix.Scale * Radius / Math.Round(Radius * height / 1080d) / density;
    private double x, y;
    private readonly CorridorLocator locator = new();
    private readonly TerrainMotion motion;
    // The map metadata's 60 m is defined on the 3.2768 reference grid, even in Sprout Valley.
    public const double SpanUnits = 60 * 3.2768;
    public static double RadiusMeters(double units) => SpanUnits / units;
    private readonly double pixelsPerMeter;
    public TerrainMotion.Velocity? Velocity => motion.Latest;
    private double? trustedAt;
    private double Reach(double now) => trustedAt is double at ? Math.Min(40, 8 + 18 * (now - at)) : 32;

    private LocalFixCheck consistency = new();
    private readonly int worldSide;
    public string Diagnostic { get; private set; } = "等待小地图";
    private int misses, lockedHalf;
    private long? lastFrame;
    private long? firstMiss;
    public static bool Lost(int count, double gapMs) => count >= 3 && gapMs >= 650;
    public bool NeedsAnchor => firstMiss is long first && lastFrame is long now &&
        Lost(misses, System.Diagnostics.Stopwatch.GetElapsedTime(first, now).TotalMilliseconds);

    public MinimapTracker(WorldMap map, double anchorX, double anchorY)
    {
        UnitsPerMeter = map.UnitsPerMeter;
        pixelsPerMeter = 92.8 / RadiusMeters(UnitsPerMeter);
        motion = new(pixelsPerMeter);
        worldSide = map.Side;
        Reanchor(anchorX, anchorY);
        using var source = Cv2.ImDecode(map.Png, ImreadModes.Grayscale);
        if (source.Empty() || source.Width != source.Height) throw new InvalidDataException("底图无效");
        int side = (int)Math.Round(map.Side * 92.8 / SpanUnits);
        density = (double)side / map.Side;
        Cv2.Resize(source, atlas, new Size(side, side), 0, 0, InterpolationFlags.Area);
    }

    // Only reuse immutable map pixels and atlas descriptors. Never carry a previous fix or velocity.
    public void Reanchor(double anchorX, double anchorY)
    {
        if (!(Math.Abs(anchorX) < worldSide / 2 && Math.Abs(anchorY) < worldSide / 2))
            throw new ArgumentException("锚点超出底图");
        trustedAt = null;
        lastFrame = firstMiss = null;
        misses = lockedHalf = 0;
        consistency = new();
        motion.Reset();
        Diagnostic = "等待小地图";
        x = anchorX;
        y = anchorY;
    }

    public MinimapFix? Track(FrameSnapshot frame, bool awaitingHud = false)
    {
        if (NeedsAnchor || frame.ReceivedAt <= lastFrame) return null;
        lastFrame = frame.ReceivedAt;
        if (!awaitingHud) { firstMiss ??= frame.ReceivedAt; misses++; }
        var area = frame.Content;
        int r = (int)Math.Round(Radius * area.Height / 1080.0);
        int left = (int)Math.Round(144.5 * area.Width / 1920.0 - r);
        int top = (int)Math.Round(123.0 * area.Height / 1080.0 - r);
        int size = 2 * r + 1;
        if (r < 32 || left < 0 || left + size > area.Width || top < 0 || top + size > area.Height) return null;
        var pixels = new byte[size * size * 4];
        for (int row = 0; row < size; row++)
            frame.Bgra.Span.Slice((area.Top + top + row) * frame.Stride + (area.Left + left) * 4, size * 4)
                .CopyTo(pixels.AsSpan(row * size * 4));
        using var raw = Mat.FromPixelData(size, size, MatType.CV_8UC4, pixels);
        using var gray = new Mat();
        Cv2.CvtColor(raw, gray, ColorConversionCodes.BGRA2GRAY);
        var valid = new byte[size * size];
        for (int i = 0; i < valid.Length; i++)
        {
            int u = i % size - r, v = i / size - r;
            double d2 = (u * u + v * v) / (double)(r * r);
            int b = pixels[i * 4], g = pixels[i * 4 + 1], red = pixels[i * 4 + 2];
            if (d2 is > 0.135 and < 1 && Math.Max(Math.Max(b, g), red) < 205 &&
                Math.Min(Math.Min(b, g), red) > 20 && b - g < 30 && red - g < 35) valid[i] = 255;
        }
        using var mask = Mat.FromPixelData(size, size, MatType.CV_8UC1, valid);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
        Cv2.Erode(mask, mask, kernel);
        double coverage = Cv2.CountNonZero(mask) / (double)(size * size);
        Diagnostic = $"有效区域 {coverage:P0}";
        double now = frame.ReceivedAt / (double)Stopwatch.Frequency;
        motion.Observe(gray, now);
        if (coverage < .2) return null;

        int cx = (int)Math.Round(atlas.Width / 2.0 + x * density - 0.5);
        int cy = (int)Math.Round(atlas.Height / 2.0 - y * density - 0.5);
        var velocity = motion.Latest;
        double reach = Reach(now) * pixelsPerMeter;
        double px = cx, py = cy;
        if (velocity != null && now - velocity.Time <= .45 && trustedAt is double t && now - t < .65)
        {
            px += velocity.East * (now - t) * pixelsPerMeter;
            py -= velocity.North * (now - t) * pixelsPerMeter;
        }
        if (locator.Locate(atlas, gray, mask, cx, cy, (int)Math.Ceiling(reach)) is { } native &&
            double.Hypot(native.X - px, native.Y - py) <= reach)
        {
            x = (native.X + .5 - atlas.Width / 2d) / density;
            y = (atlas.Height / 2d - native.Y - .5) / density;
            trustedAt = now;
            firstMiss = null;
            misses = 0;
            Diagnostic = $"SIFT · 内点 {native.Count} · 误差 {native.Sigma / pixelsPerMeter:F1} m";
            return new(frame.ReceivedAt, x, y, Math.Min(.99, .65 + .02 * native.Count), 0, 1, true, native.Sigma / pixelsPerMeter);
        }
        // Shortlist with a half-resolution pyramid; weak or ambiguous peaks still require
        // the complete scale sweep. All accepted positions use full-resolution scores.
        int[] scales = lockedHalf > 0 && misses <= 1 ? [lockedHalf] : [79, 81, 83, 85, 87, 89, 91];
        var likelyScale = scales.Length > 1 ? CoarseScale(gray, mask, cx, cy, scales) : null;
        if (likelyScale is { Half: var likely })
            scales = [likely, .. scales.Where(v => v != likely)];
        using var combined = new Mat(2 * Search + 1, 2 * Search + 1, MatType.CV_32FC1, Scalar.All(-2));
        int winner = 0;
        double peak = -2;
        foreach (int half in scales)
        {
            int pad = half + Search;
            if (cx < pad || cy < pad || cx + pad >= atlas.Width || cy + pad >= atlas.Height) return null;
            using var region = new Mat(atlas, new Rect(cx - pad, cy - pad, pad * 2 + 1, pad * 2 + 1));
            using var template = new Mat();
            using var weights = new Mat();
            var dims = new Size(half * 2 + 1, half * 2 + 1);
            Cv2.Resize(gray, template, dims);
            Cv2.Resize(mask, weights, dims, 0, 0, InterpolationFlags.Nearest);
            using var scores = new Mat();
            Cv2.MatchTemplate(region, template, scores, TemplateMatchModes.CCoeffNormed, weights);
            Cv2.MinMaxLoc(scores, out _, out var score, out _, out _);
            if (!double.IsFinite(score) || score > 1.001) return null;
            Cv2.Max(combined, scores, combined);
            if (scales.Length > 1 && likelyScale is { } hint && half == hint.Half && score >= .80)
            {
                Cv2.MinMaxLoc(scores, out _, out _, out _, out var coarse);
                Cv2.Circle(scores, coarse, 10, Scalar.All(-2), -1);
                Cv2.MinMaxLoc(scores, out _, out var other, out _, out _);
                if (double.Hypot(coarse.X - 2 * hint.Peak.X, coarse.Y - 2 * hint.Peak.Y) <= 4 &&
                    score - other >= .12 && double.Hypot(cx + coarse.X - Search - px, cy + coarse.Y - Search - py) <= reach)
                {
                    winner = half;
                    break;
                }
            }
            if (score > peak)
            {
                peak = score;
                winner = half;
            }
        }
        Cv2.MinMaxLoc(combined, out _, out var best, out _, out var location);
        Cv2.Circle(combined, location, 10, Scalar.All(-2), -1);
        Cv2.MinMaxLoc(combined, out _, out var second, out _, out _);
        int dx = location.X - Search, dy = location.Y - Search;
        double margin = best - second;
        Diagnostic += $" 相关 {best:F3} 峰差 {margin:F3} 偏移 {dx},{dy} 半径 {winner}";
        if (double.Hypot(cx + dx - px, cy + dy - py) > reach) { Diagnostic += " 超出可达范围"; return null; }
        if (!consistency.Accept(frame.ReceivedAt, cx + dx, cy + dy, dx, dy, best, margin)) return null;
        if (margin < .08) Diagnostic += " 连帧复核";
        x = (cx + dx + 0.5 - atlas.Width / 2.0) / density;
        y = (atlas.Height / 2.0 - cy - dy - 0.5) / density;
        trustedAt = now;
        lockedHalf = best >= 0.65 ? winner : 0;
        firstMiss = null;
        misses = 0;
        return new(frame.ReceivedAt, x, y, best, margin, winner / (double)Radius);
    }

    private (int Half, Point Peak)? CoarseScale(Mat gray, Mat mask, int cx, int cy, int[] scales)
    {
        const int radius = Search / 2;
        int pad = scales.Max() + Search;
        if (cx < pad || cy < pad || cx + pad >= atlas.Width || cy + pad >= atlas.Height) return null;
        using var reference = atlas.SubMat(new Rect(cx - pad, cy - pad, pad * 2 + 1, pad * 2 + 1));
        using var small = new Mat();
        Cv2.Resize(reference, small, new Size(pad, pad), 0, 0, InterpolationFlags.Area);
        using var combined = new Mat(Search + 1, Search + 1, MatType.CV_32FC1, Scalar.All(-2));
        using var template = new Mat();
        using var weights = new Mat();
        using var scores = new Mat();
        double best = -2;
        int winner = 0;
        foreach (int half in scales)
        {
            int side = half + 2 * radius, offset = (pad - side) / 2;
            using var region = small.SubMat(new Rect(offset, offset, side, side));
            Cv2.Resize(gray, template, new Size(half, half), 0, 0, InterpolationFlags.Area);
            Cv2.Resize(mask, weights, template.Size(), 0, 0, InterpolationFlags.Nearest);
            Cv2.MatchTemplate(region, template, scores, TemplateMatchModes.CCoeffNormed, weights);
            Cv2.MinMaxLoc(scores, out _, out var score, out _, out _);
            if (!double.IsFinite(score) || score > 1.001) return null;
            if (score > best) { best = score; winner = half; }
            Cv2.Max(combined, scores, combined);
        }
        Cv2.MinMaxLoc(combined, out _, out _, out _, out var location);
        Cv2.Circle(combined, location, 5, Scalar.All(-2), -1);
        Cv2.MinMaxLoc(combined, out _, out var second, out _, out _);
        return best >= .8 && best - second >= .12 ? (winner, location) : null;
    }

    public void Dispose() { motion.Dispose(); locator.Dispose(); atlas.Dispose(); }
}
