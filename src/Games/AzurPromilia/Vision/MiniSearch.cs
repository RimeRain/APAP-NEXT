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
    private const double PhaseResponseFloor = 0.14;
    private const double PhaseMaxShiftPx = 42.0;
    private readonly Mat terrain;
    private readonly Mat overview = new();
    private readonly Mat ignore;
    private readonly Mat phaseWindow;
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
        phaseWindow = BuildAnnularWindow(Tile, Half, 13.0, Half - 2.0);
    }

    private static Mat BuildAnnularWindow(int size, double center, double innerR, double outerR)
    {
        var win = new Mat(size, size, MatType.CV_32FC1, Scalar.All(0));
        const double innerFeather = 6.0;
        const double outerFeather = 10.0;
        for (int y = 0; y < size; y++)
        {
            double dy = y - center;
            for (int x = 0; x < size; x++)
            {
                double dx = x - center;
                double r = Math.Sqrt(dx * dx + dy * dy);
                if (r <= innerR || r >= outerR) continue;
                double wIn = r < innerR + innerFeather
                    ? 0.5 * (1.0 - Math.Cos(Math.PI * (r - innerR) / innerFeather))
                    : 1.0;
                double wOut = r > outerR - outerFeather
                    ? 0.5 * (1.0 - Math.Cos(Math.PI * (outerR - r) / outerFeather))
                    : 1.0;
                win.Set(y, x, (float)(wIn * wOut));
            }
        }
        return win;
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

        // Measure fog before adding icon masks. A group of badges is not a fog bank.
        if (Cv2.CountNonZero(mask) > Tile * Tile / 2) return null;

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

        if (nearby is { } priorFast && !wide && TryPhaseCorrelate(patch, priorFast) is { } phaseFix)
            return phaseFix;

        (Point best, double peak, double runner) = nearby is { } prior
            ? Around(patch, prior, wide ? 250 : 70)
            : Global(patch, token);
        WorldPoint position = new((best.X + Half) * metersX, (best.Y + Half) * metersY);
        // Masked correlation is costly. Only recheck a unique weak peak near a known position,
        // never use it to guess a global location or choose between two plausible peaks.
        if (peak is >= .24 and < .40 && peak - runner >= .14 && nearby is { } origin &&
            position.DistanceTo(origin) <= 12)
        {
            var (local, strength, alternative) = Around(patch, origin, 18, masked: true);
            var delta = local - best;
            if (double.IsFinite(strength) && strength is >= .50 and <= 1.001 &&
                strength - alternative >= .16 && delta.DotProduct(delta) <= 4)
                return new MiniFix(position, strength, alternative, false);
        }
        if (peak < .40) return null;
        if (peak - runner < .12) return new MiniFix(null, peak, runner, true);
        return new MiniFix(position, peak, runner, false);
    }

    internal MiniFix? TryPhaseCorrelate(Mat patch, WorldPoint prior)
    {
        int cx = (int)Math.Round(prior.X / metersX);
        int cy = (int)Math.Round(prior.Y / metersY);
        int x0 = cx - Half, y0 = cy - Half;
        if (x0 < 0 || y0 < 0 || x0 + Tile > terrain.Width || y0 + Tile > terrain.Height)
            return null;

        using var refCrop = new Mat(terrain, new Rect(x0, y0, Tile, Tile));
        using var refF = new Mat();
        using var patchF = new Mat();
        refCrop.ConvertTo(refF, MatType.CV_32FC1, 1.0, -128.0);
        patch.ConvertTo(patchF, MatType.CV_32FC1, 1.0, -128.0);

        var shift = Cv2.PhaseCorrelate(patchF, refF, phaseWindow, out double response);
        if (!double.IsFinite(response) || !double.IsFinite(shift.X) || !double.IsFinite(shift.Y))
            return null;
        if (response < PhaseResponseFloor || Math.Abs(shift.X) > PhaseMaxShiftPx || Math.Abs(shift.Y) > PhaseMaxShiftPx)
            return null;

        double dx = shift.X;
        double dy = shift.Y;
        const double huberDelta = 25.0;
        for (int iter = 0; iter < 4; iter++)
        {
            double h00 = 0, h01 = 0, h11 = 0, b0 = 0, b1 = 0;
            int samples = 0;
            for (int v = 2; v < Tile - 2; v += 2)
            {
                for (int u = 2; u < Tile - 2; u += 2)
                {
                    if (phaseWindow.Get<float>(v, u) < 0.2f) continue;
                    byte pv = patch.Get<byte>(v, u);
                    if (pv == 128) continue;

                    double sx = x0 + u + dx;
                    double sy = y0 + v + dy;
                    int ix = (int)Math.Floor(sx);
                    int iy = (int)Math.Floor(sy);
                    if (ix < 1 || iy < 1 || ix >= terrain.Width - 2 || iy >= terrain.Height - 2) continue;

                    double fx = sx - ix;
                    double fy = sy - iy;
                    double t00 = terrain.Get<byte>(iy, ix);
                    double t10 = terrain.Get<byte>(iy, ix + 1);
                    double t01 = terrain.Get<byte>(iy + 1, ix);
                    double t11 = terrain.Get<byte>(iy + 1, ix + 1);
                    double tv = (t00 * (1 - fx) + t10 * fx) * (1 - fy) + (t01 * (1 - fx) + t11 * fx) * fy;
                    double gx = (t10 - t00) * (1 - fy) + (t11 - t01) * fy;
                    double gy = (t01 - t00) * (1 - fx) + (t11 - t10) * fx;

                    double r = tv - pv;
                    double ar = Math.Abs(r);
                    double w = ar <= huberDelta ? 1.0 : huberDelta / ar;
                    h00 += w * gx * gx;
                    h01 += w * gx * gy;
                    h11 += w * gy * gy;
                    b0 += w * gx * r;
                    b1 += w * gy * r;
                    samples++;
                }
            }
            if (samples < 200) break;
            double det = h00 * h11 - h01 * h01;
            if (Math.Abs(det) < 1e-6) break;
            double stepX = Math.Clamp(-(h11 * b0 - h01 * b1) / det, -1.5, 1.5);
            double stepY = Math.Clamp(-(h00 * b1 - h01 * b0) / det, -1.5, 1.5);
            dx += stepX;
            dy += stepY;
            if (stepX * stepX + stepY * stepY < 1e-4) break;
        }

        if (Math.Abs(dx) > PhaseMaxShiftPx + 2 || Math.Abs(dy) > PhaseMaxShiftPx + 2)
            return null;

        // Verify normalized correlation on valid annular pixels to guard against false phase peaks.
        double sumP = 0, sumT = 0, sumPP = 0, sumTT = 0, sumPT = 0;
        int n = 0;
        for (int v = 2; v < Tile - 2; v += 2)
        {
            for (int u = 2; u < Tile - 2; u += 2)
            {
                if (phaseWindow.Get<float>(v, u) < 0.2f) continue;
                byte pv = patch.Get<byte>(v, u);
                if (pv == 128) continue;

                double sx = x0 + u + dx;
                double sy = y0 + v + dy;
                int ix = (int)Math.Floor(sx);
                int iy = (int)Math.Floor(sy);
                if (ix < 0 || iy < 0 || ix >= terrain.Width - 1 || iy >= terrain.Height - 1) continue;

                double fx = sx - ix;
                double fy = sy - iy;
                double tv = (terrain.Get<byte>(iy, ix) * (1 - fx) + terrain.Get<byte>(iy, ix + 1) * fx) * (1 - fy)
                          + (terrain.Get<byte>(iy + 1, ix) * (1 - fx) + terrain.Get<byte>(iy + 1, ix + 1) * fx) * fy;
                sumP += pv;
                sumT += tv;
                sumPP += pv * pv;
                sumTT += tv * tv;
                sumPT += pv * tv;
                n++;
            }
        }
        if (n < 200) return null;
        double varP = sumPP - sumP * sumP / n;
        double varT = sumTT - sumT * sumT / n;
        if (varP < 1e-3 || varT < 1e-3) return null;
        double ncc = (sumPT - sumP * sumT / n) / Math.Sqrt(varP * varT);
        if (!double.IsFinite(ncc) || ncc < 0.36) return null;

        WorldPoint refined = new((cx + dx) * metersX, (cy + dy) * metersY);
        double score = Math.Clamp(Math.Max(ncc, response), 0, 1);
        return new MiniFix(refined, score, 0, false);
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
        phaseWindow.Dispose();
        overview.Dispose();
        terrain.Dispose();
        ignore.Dispose();
    }
}
