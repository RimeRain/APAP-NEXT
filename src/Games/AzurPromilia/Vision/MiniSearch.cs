using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Search a filtered north-up terrain pyramid. Terrain carries position, HUD pixels do not.</summary>
internal sealed class MiniSearch : IDisposable
{
    public const double DefaultScale = .5845;
    private const int Diameter = 184;
    private const int Half = 76;
    private const int Tile = 2 * Half;
    private const int Coarse = 3;
    private readonly Mat terrain;
    private readonly Mat overview = new();
    private readonly Mat ignore;
    private readonly double metersX, metersY;

    public MiniSearch(Mat atlas, double metersPerPixel, double miniScale)
    {
        int width = (int)Math.Round(atlas.Width * metersPerPixel / miniScale);
        int height = (int)Math.Round(atlas.Height * metersPerPixel / miniScale);
        if (width < Tile || height < Tile || (long)width * height > 100_000_000)
            throw new InvalidDataException("vision.mapScale");
        metersX = atlas.Width * metersPerPixel / width;
        metersY = atlas.Height * metersPerPixel / height;
        using var scaled = new Mat();
        Cv2.Resize(atlas, scaled, new Size(width, height), interpolation: InterpolationFlags.Area);
        terrain = Texture(scaled);
        Reduce(terrain, overview);
        ignore = new Mat(Tile, Tile, MatType.CV_8UC1, Scalar.White);
        Cv2.Circle(ignore, new Point(Half, Half), Half - 1, Scalar.Black, -1);
        Cv2.Circle(ignore, new Point(Half, Half), 12, Scalar.White, -1);
    }

    private static Mat Texture(Mat gray)
    {
        // Local contrast removes the brightness change caused by the translucent camera cone.
        using var smooth = new Mat();
        using var mean = new Mat();
        var result = new Mat();
        Cv2.GaussianBlur(gray, smooth, new Size(3, 3), .8);
        Cv2.Blur(smooth, mean, new Size(13, 13));
        Cv2.AddWeighted(smooth, 6, mean, -6, 128, result);
        return result;
    }

    private static void Reduce(Mat input, Mat target) =>
        Cv2.Resize(input, target, default, 1d / Coarse, 1d / Coarse, InterpolationFlags.Area);

    private static Mat? TerrainPatch(Frame frame, PixelRect region, Mat ignore)
    {
        using var source = frame.View();
        using var crop = source.Crop(region);
        using var normalized = new Mat();
        Cv2.Resize(crop, normalized, new Size(Diameter, Diameter), interpolation:
            region.Width > Diameter ? InterpolationFlags.Area : InterpolationFlags.Linear);
        using var scaled = normalized.Gray();
        using var light = new Mat();
        Cv2.Threshold(scaled, light, 207, 255, ThresholdTypes.Binary);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(11, 11));
        Cv2.Dilate(light, light, kernel);
        Rect box = new(Diameter / 2 - Half, Diameter / 2 - Half, Tile, Tile);
        using var mask = new Mat(light, box);
        Cv2.BitwiseOr(ignore, mask, mask);

        // Measure fog before adding icon masks. Remember `ignore` already covers ~24% (corners + center);
        // allow clusters of bright icons (e.g. 3+ Kibo eggs) while still rejecting real fog banks.
        if (Cv2.CountNonZero(mask) > Tile * Tile * 62 / 100) return null;

        // Round gold badges can dominate weak terrain, particularly over water.
        // Keep warm-coloured terrain by masking only compact icon-sized components.
        using var hue = new Mat();
        using var gold = new Mat();
        Cv2.CvtColor(normalized, hue, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hue, new Scalar(2, 55, 145), new Scalar(27, 255, 255), gold);
        Cv2.FindContours(gold, out Point[][] curves, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        foreach (var outline in curves)
        {
            Rect r = Cv2.BoundingRect(outline);
            int major = Math.Max(r.Width, r.Height), minor = Math.Min(r.Width, r.Height);
            if (major > 48 || minor < 13 || minor < .58 * major) continue;
            Cv2.Circle(light, new Point(r.X + r.Width / 2, r.Y + r.Height / 2),
                (int)(.62 * major), Scalar.White, -1);
        }
        using var texture = Texture(scaled);
        var patch = new Mat(texture, box);
        patch.SetTo(128, mask);
        return patch;
    }

    public MiniFix? Match(Frame frame, PixelRect region, WorldPoint? nearby, bool wide, CancellationToken token)
    {
        if (region.Width <= 0 || region.Height <= 0) return null;
        using var patch = TerrainPatch(frame, region, ignore);
        if (patch == null) return null;
        token.ThrowIfCancellationRequested();

        (Point best, double peak, double runner) = nearby is { } prior
            ? Around(patch, prior, wide ? 250 : 70)
            : Global(patch, token);
        WorldPoint position = new((best.X + Half) * metersX, (best.Y + Half) * metersY);
        // Masked correlation is costly. Only run it near a known position when unmasked matching
        // is degraded (for example when multiple Kibo eggs or bright icons occlude part of the minimap).
        if (nearby is { } origin && (peak < .40 || peak - runner < .12))
        {
            double searchRadius = wide ? 36 : 22;
            var (local, strength, alternative) = Around(patch, origin, searchRadius, masked: true);
            WorldPoint maskedPosition = new((local.X + Half) * metersX, (local.Y + Half) * metersY);
            if (double.IsFinite(strength) && strength is >= .46 and <= 1.001 &&
                strength - alternative >= .14 && maskedPosition.DistanceTo(origin) <= searchRadius)
                return new MiniFix(maskedPosition, strength, alternative, false);
        }
        if (peak < .40) return null;
        if (peak - runner < .12) return new MiniFix(null, peak, runner, true);
        return new MiniFix(position, peak, runner, false);
    }

    private (Point Best, double Peak, double Runner) Around(Mat patch, WorldPoint center, double radiusM, bool masked = false)
    {
        int x = (int)Math.Round(center.X / metersX), y = (int)Math.Round(center.Y / metersY);
        int rx = (int)Math.Ceiling(radiusM / metersX) + Half;
        int ry = (int)Math.Ceiling(radiusM / metersY) + Half;
        Rect bounds = new Rect(x - rx, y - ry, 2 * rx, 2 * ry).Intersect(new Rect(0, 0, terrain.Width, terrain.Height));
        if (bounds.Width < Tile || bounds.Height < Tile) return default;
        using var field = new Mat(terrain, bounds);
        using var scores = new Mat();
        if (masked)
        {
            // TerrainPatch fills the compass, icons and outer ring with neutral grey. Exclude these
            // and other textureless pixels from both the numerator and the normalisation.
            using var visible = new Mat();
            Cv2.InRange(patch, Scalar.All(128), Scalar.All(128), visible);
            Cv2.BitwiseNot(visible, visible);
            if (Cv2.CountNonZero(visible) < 1800) return default;
            Cv2.MatchTemplate(field, patch, scores, TemplateMatchModes.CCoeffNormed, visible);
        }
        else Cv2.MatchTemplate(field, patch, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point best);
        Cv2.Circle(scores, best, 15, Scalar.All(-1), -1);
        Cv2.MinMaxLoc(scores, out _, out double runner);
        return (best + bounds.TopLeft, peak, runner);
    }

    private (Point Best, double Peak, double Runner) Global(Mat patch, CancellationToken token)
    {
        using var reduced = new Mat();
        using var scores = new Mat();
        Reduce(patch, reduced);
        Cv2.MatchTemplate(overview, reduced, scores, TemplateMatchModes.CCoeffNormed);
        Point best = default;
        double peak = 0, runner = 0;
        using var precise = new Mat();
        for (int i = 0; i < 5; i++)
        {
            token.ThrowIfCancellationRequested();
            Cv2.MinMaxLoc(scores, out _, out double coarse, out _, out Point p);
            if (coarse <= 0) break;
            Cv2.Circle(scores, p, 6, Scalar.All(-1), -1);
            int left = Math.Clamp(p.X * Coarse - 6, 0, terrain.Width - Tile);
            int top = Math.Clamp(p.Y * Coarse - 6, 0, terrain.Height - Tile);
            using var field = new Mat(terrain, new Rect(left, top,
                Math.Min(Tile + 12, terrain.Width - left), Math.Min(Tile + 12, terrain.Height - top)));
            Cv2.MatchTemplate(field, patch, precise, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(precise, out _, out double value, out _, out Point seed);
            Point candidate = new(seed.X + left, seed.Y + top);
            var offset = candidate - best;
            bool distinct = offset.DotProduct(offset) > 225;
            if (value > peak)
            {
                if (distinct) runner = peak;
                peak = value;
                best = candidate;
            }
            else if (distinct)
                runner = Math.Max(runner, value);
        }
        return (best, peak, runner);
    }

    public void Dispose()
    {
        overview.Dispose();
        terrain.Dispose();
        ignore.Dispose();
    }
}
