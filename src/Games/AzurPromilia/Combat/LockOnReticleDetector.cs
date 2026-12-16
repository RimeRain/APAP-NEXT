using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia.Combat;

public enum LockDecision { Fighting, AdjustViewAndMiddleClick, AwaitReview, Ended }

public sealed class LockOnReticleDetector : IDisposable
{
    private readonly List<(Mat Star, Mat Mask)> templates = [];
    public ExitCheck Review { get; } = new();

    // Pass the search ROI, not the whole desktop. Scale relative to the template capture.
    public LockOnReticleDetector(string path, double scale = 1)
    {
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        using var source = Cv2.ImRead(path, ImreadModes.Unchanged);
        if (source.Empty()) throw new InvalidDataException(path);
        using var white = Whiteness(source);
        using var alpha = source.Channels() == 4 ? source.ExtractChannel(3) : new Mat(source.Size(), MatType.CV_8UC1, Scalar.White);
        Cv2.Threshold(alpha, alpha, 128, 255, ThresholdTypes.Binary);
        try
        {
            foreach (double factor in new[] { 0.75, 1, 1.25 })
            {
                var star = new Mat();
                var mask = new Mat();
                templates.Add((star, mask));
                Cv2.Resize(white, star, default, scale * factor, scale * factor);
                Cv2.Resize(alpha, mask, star.Size(), interpolation: InterpolationFlags.Nearest);
                Cv2.MeanStdDev(star, out _, out Scalar deviation, mask);
                if (deviation.Val0 < 1) throw new InvalidDataException("Insufficient reticle contrast");
            }
        }
        catch { Dispose(); throw; }
    }

    private static Mat Whiteness(Mat image)
    {
        if (image.Type() == MatType.CV_8UC1) return image.Clone();
        if (image.Type() != MatType.CV_8UC3 && image.Type() != MatType.CV_8UC4)
            throw new ArgumentException("Expected 8-bit BGR or BGRA");
        using var blue = image.ExtractChannel(0);
        using var green = image.ExtractChannel(1);
        using var red = image.ExtractChannel(2);
        Cv2.Min(blue, green, blue);
        var result = new Mat();
        Cv2.Min(blue, red, result);
        return result;
    }

    public bool Matches(Mat roi, double threshold = 0.8)
    {
        if (!(threshold is > 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(threshold));
        using var white = Whiteness(roi);
        // APAP combat_target.detect_lockon_star: a white star with red glow in each quadrant.
        // Matching the full terrain with a normalized mask can score flat patches as locks.
        using var bright = new Mat();
        Cv2.Threshold(white, bright, 239, 255, ThresholdTypes.Binary);
        Cv2.FindContours(bright, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        using var scores = new Mat();
        foreach (var contour in contours)
        {
            var b = Cv2.BoundingRect(contour);
            if (b.Width is < 7 or > 180 || b.Height is < 7 or > 180 ||
                (double)b.Width / b.Height is < .65 or > 1.55) continue;
            int cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
            if (roi.Channels() > 1 && !HasGlow(roi, cx, cy)) continue;
            foreach (var (star, mask) in templates)
            {
                int x = Math.Max(0, cx - star.Width / 2 - 3), y = Math.Max(0, cy - star.Height / 2 - 3);
                int w = Math.Min(star.Width + 6, white.Width - x), h = Math.Min(star.Height + 6, white.Height - y);
                if (w < star.Width || h < star.Height) continue;
                using var patch = white.SubMat(new Rect(x, y, w, h));
                Cv2.MatchTemplate(patch, star, scores, TemplateMatchModes.CCoeffNormed, mask);
                using var valid = new Mat();
                Cv2.InRange(scores, new Scalar(threshold), new Scalar(1.0001), valid);
                if (Cv2.CountNonZero(valid) > 0) return true;
            }
        }
        return false;
    }

    private static bool HasGlow(Mat roi, int cx, int cy)
    {
        int[] quadrants = new int[4];
        int bottom = Math.Min(roi.Height, cy + 30), right = Math.Min(roi.Width, cx + 30);
        bool bgra = roi.Channels() == 4;
        for (int y = Math.Max(0, cy - 30); y < bottom; y++)
        for (int x = Math.Max(0, cx - 30); x < right; x++)
        {
            Vec3b pixel;
            if (bgra)
            {
                var p = roi.At<Vec4b>(y, x);
                pixel = new(p.Item0, p.Item1, p.Item2);
            }
            else pixel = roi.At<Vec3b>(y, x);
            if (pixel.Item2 >= 135 && pixel.Item2 - pixel.Item0 >= 32 && pixel.Item2 - pixel.Item1 >= 24)
                quadrants[(x < cx ? 0 : 1) + (y < cy ? 0 : 2)]++;
        }
        return quadrants.All(n => n >= 6) && quadrants.Sum() >= 45;
    }

    public void Dispose()
    {
        foreach (var (star, mask) in templates) { star.Dispose(); mask.Dispose(); }
    }

    public sealed class ExitCheck
    {
        private long? missingSince, lastSample, reviewedAt;

        // Timestamp of a fresh capture in monotonic milliseconds. Stale samples cannot confirm exit.
        public LockDecision Observe(long atMs, bool visible, bool combatUi = false)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(atMs);
            if (atMs <= lastSample) return LockDecision.AwaitReview;
            bool gap = atMs - lastSample > 500;
            lastSample = atMs;
            if (visible || combatUi || gap) missingSince = reviewedAt = null;
            if (visible || combatUi) return LockDecision.Fighting;
            if (missingSince is null)
            {
                missingSince = atMs;
                return LockDecision.AdjustViewAndMiddleClick;
            }
            return atMs - missingSince >= 1800 && atMs - reviewedAt >= 300
                ? LockDecision.Ended : LockDecision.AwaitReview;
        }

        public void ConfirmReviewInput(long atMs)
        {
            if (missingSince is null || atMs < lastSample) throw new InvalidOperationException("No pending review");
            reviewedAt = atMs;
        }
    }
}
