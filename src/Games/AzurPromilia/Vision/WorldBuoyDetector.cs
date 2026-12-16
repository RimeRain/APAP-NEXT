using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

internal readonly record struct BuoyHit(Point Center, string Kind, float Confidence, float Margin);

/// <summary>
/// Two-stage 3D world buoy detector (special Kibo purple buoy + world Kibo egg) with
/// 1920x1080-anchored inscribed ellipse viewport (720p-4K proportional scaling),
/// half-resolution Sobel+compactness soft ranking, and dual-scale margin/mutual-exclusion Stage-2 verification.
/// </summary>
internal static class WorldBuoyDetector
{
    public static List<BuoyHit> Detect(Mat bgr, double scale, IconCnnDetector.Classifier worldModel)
    {
        int width = bgr.Cols, height = bgr.Rows;
        if (width < 400 || height < 400) return [];
        double sx = width / 1920.0, sy = height / 1080.0;

        int rx0 = Math.Max(0, (int)Math.Round(300 * sx));
        int ry0 = Math.Max(0, (int)Math.Round(160 * sy));
        int rx1 = Math.Min(width, (int)Math.Round(1620 * sx));
        int ry1 = Math.Min(height, (int)Math.Round(950 * sy));
        if (rx1 - rx0 < 40 || ry1 - ry0 < 40) return [];

        using var roiFull = bgr.SubMat(new Rect(rx0, ry0, rx1 - rx0, ry1 - ry0));
        int halfW = Math.Max(20, roiFull.Cols / 2);
        int halfH = Math.Max(20, roiFull.Rows / 2);
        using var half = new Mat();
        Cv2.Resize(roiFull, half, new Size(halfW, halfH), interpolation: InterpolationFlags.Area);

        using var hsv = new Mat();
        Cv2.CvtColor(half, hsv, ColorConversionCodes.BGR2HSV);
        using var gray = new Mat();
        Cv2.CvtColor(half, gray, ColorConversionCodes.BGR2GRAY);
        using var gx = new Mat();
        using var gy = new Mat();
        using var absX = new Mat();
        using var absY = new Mat();
        using var edgeMag = new Mat();
        Cv2.Sobel(gray, gx, MatType.CV_16S, 1, 0, ksize: 3);
        Cv2.Sobel(gray, gy, MatType.CV_16S, 0, 1, ksize: 3);
        Cv2.ConvertScaleAbs(gx, absX);
        Cv2.ConvertScaleAbs(gy, absY);
        Cv2.AddWeighted(absX, 0.5, absY, 0.5, 0, edgeMag);

        var hits = new List<BuoyHit>();

        // Stage 1A: Purple special Kibo buoy proposals (half-res connected components + soft rank).
        var purpleCands = ProposePurpleBuoys(hsv, edgeMag, rx0, ry0, width, height);
        VerifyProposals(bgr, purpleCands, expectEgg: false, scale, worldModel, hits);

        // Stage 1B: World Kibo egg proposals (white shell + dilated gold core).
        var eggCands = ProposeWorldEggs(hsv, rx0, ry0, width, height);
        VerifyProposals(bgr, eggCands, expectEgg: true, scale, worldModel, hits);

        if (hits.Count <= 1) return hits;

        // Per-class NMS dedup (28px at 1080p, max 4 per class).
        double dedupR = Math.Max(20.0, 28.0 * sy);
        var deduped = new List<BuoyHit>();
        foreach (var h in hits.OrderByDescending(v => v.Confidence))
        {
            if (deduped.Any(o => o.Kind == h.Kind && double.Hypot(o.Center.X - h.Center.X, o.Center.Y - h.Center.Y) <= dedupR))
                continue;
            if (deduped.Count(o => o.Kind == h.Kind) >= 4) continue;
            deduped.Add(h);
        }
        return deduped;
    }

    private static List<Point> ProposePurpleBuoys(Mat hsv, Mat edgeMag, int rx0, int ry0, int width, int height)
    {
        using var purple = new Mat();
        Cv2.InRange(hsv, new Scalar(110, 30, 75), new Scalar(165, 255, 255), purple);
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(purple, labels, stats, cents, PixelConnectivity.Connectivity8);

        var ranked = new List<(double Score, double Gx, double Gy)>();
        for (int i = 1; i < n; i++)
        {
            int area = stats.Get<int>(i, (int)ConnectedComponentsTypes.Area);
            int bw = stats.Get<int>(i, (int)ConnectedComponentsTypes.Width);
            int bh = stats.Get<int>(i, (int)ConnectedComponentsTypes.Height);
            if (area < 3 || area > 480 || bw > 42 || bh > 46) continue;

            double gx = cents.Get<double>(i, 0);
            double gy = cents.Get<double>(i, 1);
            double cx = gx * 2.0 + rx0;
            double cy = gy * 2.0 + ry0;
            if (!WorldBuoyMath.InWorldBuoyEllipse(cx, cy, width, height)) continue;

            int ex0 = Math.Max(0, (int)gx - 12);
            int ey0 = Math.Max(0, (int)gy - 12);
            int ex1 = Math.Min(edgeMag.Cols, (int)gx + 12);
            int ey1 = Math.Min(edgeMag.Rows, (int)gy + 12);
            double edgeMean = 0, edgeP90 = 0;
            if (ex1 > ex0 && ey1 > ey0)
            {
                using var patch = edgeMag.SubMat(new Rect(ex0, ey0, ex1 - ex0, ey1 - ey0));
                edgeMean = Cv2.Mean(patch).Val0;
                Cv2.MinMaxLoc(patch, out _, out double maxE);
                edgeP90 = maxE * 0.85;
            }
            ranked.Add((WorldBuoyMath.RankPurpleCandidate(area, bw, bh, edgeMean, edgeP90), gx, gy));
        }

        ranked.Sort((a, b) => a.Score.CompareTo(b.Score));
        var uniq = new List<(double Gx, double Gy)>();
        foreach (var item in ranked)
        {
            if (uniq.All(o => double.Hypot(item.Gx - o.Gx, item.Gy - o.Gy) > 16.0))
                uniq.Add((item.Gx, item.Gy));
            if (uniq.Count >= 28) break;
        }
        return uniq.Select(u => new Point((int)Math.Round(u.Gx * 2.0 + rx0), (int)Math.Round(u.Gy * 2.0 + ry0))).ToList();
    }

    private static List<Point> ProposeWorldEggs(Mat hsv, int rx0, int ry0, int width, int height)
    {
        using var white = new Mat();
        using var gold = new Mat();
        using var goldDil = new Mat();
        using var seed = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 170), new Scalar(180, 90, 255), white);
        Cv2.InRange(hsv, new Scalar(15, 70, 130), new Scalar(38, 255, 255), gold);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(7, 7));
        Cv2.Dilate(gold, goldDil, kernel);
        Cv2.BitwiseAnd(white, goldDil, seed);

        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(seed, labels, stats, cents, PixelConnectivity.Connectivity8);

        var ranked = new List<(int Area, double Gx, double Gy)>();
        for (int i = 1; i < n; i++)
        {
            int area = stats.Get<int>(i, (int)ConnectedComponentsTypes.Area);
            int bw = stats.Get<int>(i, (int)ConnectedComponentsTypes.Width);
            int bh = stats.Get<int>(i, (int)ConnectedComponentsTypes.Height);
            if (area < 6 || area > 520 || bw > 46 || bh > 58) continue;
            double gx = cents.Get<double>(i, 0);
            double gy = cents.Get<double>(i, 1);
            if (!WorldBuoyMath.InWorldBuoyEllipse(gx * 2.0 + rx0, gy * 2.0 + ry0, width, height)) continue;
            ranked.Add((area, gx, gy));
        }

        ranked.Sort((a, b) => b.Area.CompareTo(a.Area));
        var uniq = new List<(double Gx, double Gy)>();
        foreach (var item in ranked)
        {
            if (uniq.All(o => double.Hypot(item.Gx - o.Gx, item.Gy - o.Gy) > 16.0))
                uniq.Add((item.Gx, item.Gy));
            if (uniq.Count >= 14) break;
        }
        return uniq.Select(u => new Point((int)Math.Round(u.Gx * 2.0 + rx0), (int)Math.Round(u.Gy * 2.0 + ry0))).ToList();
    }

    private static void VerifyProposals(
        Mat bgr, List<Point> centers, bool expectEgg, double scale,
        IconCnnDetector.Classifier worldModel, List<BuoyHit> output)
    {
        string kind = expectEgg ? DiscoveryVision.Egg : DiscoveryVision.Special;
        foreach (var c in centers)
        {
            // Stage 2A: Primary scale (1.0x) with strict confidence + margin mutual-exclusion gate.
            var s1 = worldModel.Predict(bgr, c.X, c.Y, scale, out _);
            if (WorldBuoyMath.PassesStage2Gate(s1.Egg, s1.SpecialKibo, s1.OtherIcon, s1.Background, expectEgg,
                    out float conf1, out float margin1))
            {
                // Stage 2B: Dual-scale cross-check (0.85x) to confirm buoy is not a single-scale background artifact.
                var s2 = worldModel.Predict(bgr, c.X, c.Y, scale * 0.85, out _);
                if (WorldBuoyMath.PassesStage2Gate(s2.Egg, s2.SpecialKibo, s2.OtherIcon, s2.Background, expectEgg,
                        out float conf2, out float margin2,
                        minConfidence: WorldBuoyMath.BorderlineConfidence, minMargin: 0.25f))
                {
                    output.Add(new BuoyHit(c, kind, Math.Max(conf1, conf2), Math.Max(margin1, margin2)));
                }
                continue;
            }

            // Borderline rescue: if primary scale is >= 0.70, check secondary scale (0.85x) at strict gate.
            float primaryProb = expectEgg ? s1.Egg : s1.SpecialKibo;
            if (primaryProb >= WorldBuoyMath.BorderlineConfidence)
            {
                var s2 = worldModel.Predict(bgr, c.X, c.Y, scale * 0.85, out _);
                if (WorldBuoyMath.PassesStage2Gate(s2.Egg, s2.SpecialKibo, s2.OtherIcon, s2.Background, expectEgg,
                        out float conf2, out float margin2))
                {
                    output.Add(new BuoyHit(c, kind, conf2, margin2));
                }
            }
        }
    }
}
