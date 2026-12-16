namespace Apap.Games.AzurPromilia.Vision;

/// <summary>
/// Minimap localization mode:
/// Precision = Scheme D (3-level pyramid 4-channel Lab+Grad Huber Gauss-Newton direct alignment),
/// Fast = Scheme F (FFT phase correlation + Huber polish, with SIFT -> Scheme E multi-channel FFT 3-tier fallback).
/// </summary>
public enum MiniLocateMode { Precision, Fast }

/// <summary>Pure-algorithm routing policy for Scheme D (high-precision) vs Scheme F (high-speed).</summary>
public static class MiniLocatePolicy
{
    public static MiniLocateMode SelectMode(
        bool flying, Travel travel, WaypointKind kind, double remainingM, double speedMps, bool cruising)
    {
        if (flying || travel == Travel.Air) return MiniLocateMode.Fast;
        if (kind is WaypointKind.Interact or WaypointKind.Takeoff || remainingM <= 16.0)
            return MiniLocateMode.Precision;
        if (cruising && speedMps > 8.0) return MiniLocateMode.Fast;
        return MiniLocateMode.Precision;
    }
}

/// <summary>
/// Pure-algorithm geometry, Stage-1 soft ranking, and Stage-2 margin/mutual-exclusion gates
/// for 3D world buoy and minimap special Kibo / Kibo egg verification (1920x1080 baseline, 720p-4K scaled).
/// </summary>
public static class WorldBuoyMath
{
    public const float MinConfidence = 0.80f;
    public const float MinMargin = 0.40f;
    public const float BorderlineConfidence = 0.70f;

    /// <summary>
    /// 3D world buoy valid inscribed ellipse (1080p baseline: top 160, bottom 130, left/right 300;
    /// 1320x790 inscribed ellipse centered at (960, 555)), proportionally scaled for 720p-4K.
    /// </summary>
    public static bool InWorldBuoyEllipse(double cx, double cy, int width, int height)
    {
        if (width < 400 || height < 400) return false;
        double a = Math.Max(1.0, width * (660.0 / 1920.0));
        double b = Math.Max(1.0, height * (395.0 / 1080.0));
        double dx = (cx - width * 0.5) / a;
        double dy = (cy - height * (555.0 / 1080.0)) / b;
        return dx * dx + dy * dy <= 1.0;
    }

    /// <summary>Soft ranking score for Stage-1 half-resolution purple buoy candidates (lower is better).</summary>
    public static double RankPurpleCandidate(int area, int bw, int bh, double edgeMean, double edgeP90)
    {
        double fill = area / Math.Max(1.0, (double)bw * bh);
        double aspect = Math.Max(bw, bh) / Math.Max(1.0, (double)Math.Min(bw, bh));
        double areaPen = Math.Abs(area - 65.0) / 65.0;
        double shapePen = Math.Max(0.0, aspect - 1.65) * 0.40 + Math.Max(0.0, 0.32 - fill) * 1.10;
        double edgeBonus = Math.Min(edgeMean / 55.0, 1.0) * 0.40 + Math.Min(edgeP90 / 120.0, 1.0) * 0.30;
        return areaPen + shapePen - edgeBonus;
    }

    /// <summary>Computes top-1 minus top-2 class probability margin for mutual-exclusion verification.</summary>
    public static float ComputeMargin(float egg, float specialKibo, float otherIcon, float background, out int bestClass)
    {
        ReadOnlySpan<float> p = [egg, specialKibo, otherIcon, background];
        bestClass = 0;
        float top1 = p[0], top2 = float.NegativeInfinity;
        for (int i = 1; i < 4; i++)
        {
            if (p[i] > top1)
            {
                top2 = top1;
                top1 = p[i];
                bestClass = i;
            }
            else if (p[i] > top2)
            {
                top2 = p[i];
            }
        }
        return top1 - top2;
    }

    /// <summary>Stage-2 strict gate: target class must win argmax and clear both confidence and margin floors.</summary>
    public static bool PassesStage2Gate(
        float egg, float specialKibo, float otherIcon, float background,
        bool expectEgg, out float confidence, out float margin,
        float minConfidence = MinConfidence, float minMargin = MinMargin)
    {
        margin = ComputeMargin(egg, specialKibo, otherIcon, background, out int best);
        confidence = expectEgg ? egg : specialKibo;
        int expectedClass = expectEgg ? 0 : 1;
        return best == expectedClass && confidence >= minConfidence && margin >= minMargin;
    }
}
