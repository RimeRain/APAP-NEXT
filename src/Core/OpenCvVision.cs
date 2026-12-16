using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace ApapNext.Core;

public sealed record MapRegistrationResult(
    bool Success,
    double MapX,
    double MapY,
    double Scale,
    int Inliers);

public sealed record AmbiguousTemplateMatch(
    bool Found,
    bool IsAmbiguous,
    double BestScore,
    double SecondScore,
    PixelPoint Center,
    PixelRect Bounds);

public static class OpenCvVision
{
    public static TemplateMatchResult MatchTemplate(
        FramePacket frame,
        TemplateImage template,
        PixelRect? searchRoi = null,
        double threshold = 0.85)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || template.Width <= 0 || template.Height <= 0)
            return new TemplateMatchResult(false, 0.0, new PixelPoint(0, 0), new PixelRect(0, 0, 0, 0));

        var roi = searchRoi ?? new PixelRect(0, 0, frame.Width, frame.Height);
        var x0 = Math.Clamp(roi.X, 0, frame.Width);
        var y0 = Math.Clamp(roi.Y, 0, frame.Height);
        var w = Math.Clamp(roi.Width, 0, frame.Width - x0);
        var h = Math.Clamp(roi.Height, 0, frame.Height - y0);

        using var fullMat = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.BgraBuffer);
        using var roiMat = new Mat(fullMat, new Rect(x0, y0, w, h));
        using var tplMat = Mat.FromPixelData(template.Height, template.Width, MatType.CV_8UC4, template.BgraPixels);
        using var roiBgr = new Mat();
        using var tplRawBgr = new Mat();
        Cv2.CvtColor(roiMat, roiBgr, ColorConversionCodes.BGRA2BGR);
        Cv2.CvtColor(tplMat, tplRawBgr, ColorConversionCodes.BGRA2BGR);

        Mat tplBgr = tplRawBgr;
        Mat? scaledTpl = null;
        if (frame.Height >= 360 && Math.Abs(frame.Height - 1080) > 12)
        {
            var scale = frame.Height / 1080.0;
            var sw = Math.Max(4, (int)Math.Round(template.Width * scale));
            var sh = Math.Max(4, (int)Math.Round(template.Height * scale));
            if (sw != template.Width || sh != template.Height)
            {
                scaledTpl = new Mat();
                Cv2.Resize(tplRawBgr, scaledTpl, new Size(sw, sh), 0, 0, scale < 1.0 ? InterpolationFlags.Area : InterpolationFlags.Linear);
                tplBgr = scaledTpl;
            }
        }

        try
        {
            if (w < tplBgr.Width || h < tplBgr.Height)
                return new TemplateMatchResult(false, 0.0, new PixelPoint(0, 0), new PixelRect(0, 0, 0, 0));

            using var result = new Mat();
            Cv2.MatchTemplate(roiBgr, tplBgr, result, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(result, out _, out var maxVal, out _, out var maxLoc);

            var bx = x0 + maxLoc.X;
            var by = y0 + maxLoc.Y;
            var bounds = new PixelRect(bx, by, tplBgr.Width, tplBgr.Height);
            var center = new PixelPoint(bx + tplBgr.Width / 2, by + tplBgr.Height / 2);
            return new TemplateMatchResult(maxVal >= threshold, maxVal, center, bounds);
        }
        finally
        {
            scaledTpl?.Dispose();
        }
    }

    public static AmbiguousTemplateMatch MatchTemplateWithAmbiguityCheck(
        FramePacket frame,
        TemplateImage template,
        double threshold = 0.85,
        double maxSecondPeakRatio = 0.94)
    {
        if (frame.Width < template.Width || frame.Height < template.Height || template.Width <= 0 || template.Height <= 0)
            return new AmbiguousTemplateMatch(false, false, 0, 0, new PixelPoint(0, 0), new PixelRect(0, 0, 0, 0));

        using var fullMat = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.BgraBuffer);
        using var tplMat = Mat.FromPixelData(template.Height, template.Width, MatType.CV_8UC4, template.BgraPixels);
        using var fullBgr = new Mat();
        using var tplBgr = new Mat();
        Cv2.CvtColor(fullMat, fullBgr, ColorConversionCodes.BGRA2BGR);
        Cv2.CvtColor(tplMat, tplBgr, ColorConversionCodes.BGRA2BGR);

        using var result = new Mat();
        Cv2.MatchTemplate(fullBgr, tplBgr, result, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(result, out _, out var bestScore, out _, out var bestLoc);

        var bounds = new PixelRect(bestLoc.X, bestLoc.Y, template.Width, template.Height);
        var center = new PixelPoint(bestLoc.X + template.Width / 2, bestLoc.Y + template.Height / 2);

        if (bestScore < threshold)
            return new AmbiguousTemplateMatch(false, false, bestScore, 0, center, bounds);

        // Mask out primary peak neighborhood to measure strongest competing peak (K4)
        var maskHalfW = Math.Max(2, template.Width / 2);
        var maskHalfH = Math.Max(2, template.Height / 2);
        var mx0 = Math.Max(0, bestLoc.X - maskHalfW);
        var my0 = Math.Max(0, bestLoc.Y - maskHalfH);
        var mx1 = Math.Min(result.Cols, bestLoc.X + maskHalfW + 1);
        var my1 = Math.Min(result.Rows, bestLoc.Y + maskHalfH + 1);
        if (mx1 > mx0 && my1 > my0)
        {
            using var suppress = new Mat(result, new Rect(mx0, my0, mx1 - mx0, my1 - my0));
            suppress.SetTo(new Scalar(-1.0));
        }

        Cv2.MinMaxLoc(result, out _, out var secondScore, out _, out _);
        var ambiguous = secondScore >= bestScore * maxSecondPeakRatio && secondScore >= threshold * 0.9;
        return new AmbiguousTemplateMatch(!ambiguous, ambiguous, bestScore, Math.Max(0, secondScore), center, bounds);
    }

    public static MapRegistrationResult RegisterSubMap(
        byte[] mapGray,
        int mapWidth,
        int mapHeight,
        byte[] queryGray,
        int queryWidth,
        int queryHeight,
        int minInliers = 6)
    {
        if (mapWidth <= 0 || mapHeight <= 0 || queryWidth <= 0 || queryHeight <= 0)
            return new MapRegistrationResult(false, 0, 0, 1.0, 0);

        using var mapMat = Mat.FromPixelData(mapHeight, mapWidth, MatType.CV_8UC1, mapGray);
        using var queryMat = Mat.FromPixelData(queryHeight, queryWidth, MatType.CV_8UC1, queryGray);
        using var sift = OpenCvSharp.Features2D.SIFT.Create(nFeatures: 600);
        using var descMap = new Mat();
        using var descQuery = new Mat();

        sift.DetectAndCompute(mapMat, null, out var kpMap, descMap);
        sift.DetectAndCompute(queryMat, null, out var kpQuery, descQuery);

        if (descMap.Empty() || descQuery.Empty() || kpMap.Length < minInliers || kpQuery.Length < minInliers)
            return new MapRegistrationResult(false, 0, 0, 1.0, 0);

        using var matcher = new BFMatcher(NormTypes.L2, crossCheck: false);
        var knn = matcher.KnnMatch(descQuery, descMap, k: 2);
        var srcPts = new List<Point2f>();
        var dstPts = new List<Point2f>();

        foreach (var pair in knn)
        {
            if (pair.Length >= 2 && pair[0].Distance < 0.75f * pair[1].Distance)
            {
                srcPts.Add(kpQuery[pair[0].QueryIdx].Pt);
                dstPts.Add(kpMap[pair[0].TrainIdx].Pt);
            }
        }

        if (srcPts.Count < minInliers)
            return new MapRegistrationResult(false, 0, 0, 1.0, 0);

        using var inlierMask = new Mat();
        using var affine = Cv2.EstimateAffinePartial2D(
            InputArray.Create(srcPts),
            InputArray.Create(dstPts),
            inlierMask,
            RobustEstimationAlgorithms.RANSAC,
            ransacReprojThreshold: 4.0);

        if (affine is null || affine.Empty())
            return new MapRegistrationResult(false, 0, 0, 1.0, 0);

        var inliers = Cv2.CountNonZero(inlierMask);
        if (inliers < minInliers)
            return new MapRegistrationResult(false, 0, 0, 1.0, inliers);

        var a = affine.At<double>(0, 0);
        var b = affine.At<double>(0, 1);
        var tx = affine.At<double>(0, 2);
        var c = affine.At<double>(1, 0);
        var d = affine.At<double>(1, 1);
        var ty = affine.At<double>(1, 2);

        var cx = queryWidth * 0.5;
        var cy = queryHeight * 0.5;
        var mapX = a * cx + b * cy + tx;
        var mapY = c * cx + d * cy + ty;
        var scale = double.Hypot(a, c);
        var rotRad = Math.Abs(Math.Atan2(c, a));
        if (!double.IsFinite(scale) || scale < 0.80 || scale > 1.25 || rotRad > 0.25 ||
            mapX < 0 || mapX >= mapWidth || mapY < 0 || mapY >= mapHeight)
            return new MapRegistrationResult(false, 0, 0, scale, inliers);
        return new MapRegistrationResult(true, mapX, mapY, scale, inliers);
    }
}

