using Apap.Core;
using OpenCvSharp;
using OpenCvSharp.Features2D;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>
/// Unified minimap localizer combining Scheme D (default for on-foot / precise arrival)
/// and Scheme F with 3-tier fallback (default for mounted flight / high-speed travel).
/// </summary>
internal sealed class MiniSearch : IDisposable
{
    public const double DefaultScale = .5845;
    private const int Diameter = 184;
    private const int Half = 76;
    private const int Tile = 2 * Half;
    // Match v91 spectral_localizer.py r_in=34px to fully exclude the rotating player arrow and FOV cone.
    private const int InnerMaskRadius = 34;
    private const double PhaseResponseFloor = 0.08;
    private const double PhaseMaxShiftPx = 42.0;

    private readonly Mat _scaledBgr;
    private readonly Mat _edgeRef;
    private readonly Mat _grayRef;
    private readonly Mat _ringMask;
    private readonly Mat _phaseWindow;
    private readonly DirectLocator _direct;
    private readonly SIFT _sift = SIFT.Create(600, contrastThreshold: 0.01, edgeThreshold: 12);
    private readonly BFMatcher _matcher = new(NormTypes.L2);
    private readonly double _metersX;
    private readonly double _metersY;
    private int _missStreak;

    private KeyPoint[]? _globalKps;
    private Mat? _globalDesc;

    public MiniSearch(Mat atlasColorOrGray, double metersPerPixel, double miniScale)
    {
        int width = (int)Math.Round(atlasColorOrGray.Width * metersPerPixel / miniScale);
        int height = (int)Math.Round(atlasColorOrGray.Height * metersPerPixel / miniScale);
        if (width < Tile || height < Tile || (long)width * height > 100_000_000)
            throw new InvalidDataException("vision.mapScale");
        _metersX = atlasColorOrGray.Width * metersPerPixel / width;
        _metersY = atlasColorOrGray.Height * metersPerPixel / height;

        using var bgrSource = new Mat();
        if (atlasColorOrGray.Channels() == 1)
            Cv2.CvtColor(atlasColorOrGray, bgrSource, ColorConversionCodes.GRAY2BGR);
        else if (atlasColorOrGray.Channels() == 4)
            Cv2.CvtColor(atlasColorOrGray, bgrSource, ColorConversionCodes.BGRA2BGR);
        else
            atlasColorOrGray.CopyTo(bgrSource);

        _scaledBgr = new Mat();
        Cv2.Resize(bgrSource, _scaledBgr, new Size(width, height), interpolation: InterpolationFlags.Area);
        _grayRef = new Mat();
        Cv2.CvtColor(_scaledBgr, _grayRef, ColorConversionCodes.BGR2GRAY);
        _edgeRef = BuildEdgeSignal(_grayRef);
        _direct = new DirectLocator(_scaledBgr, _metersX, _metersY);

        _ringMask = new Mat(Tile, Tile, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(_ringMask, new Point(Half, Half), Half - 2, Scalar.White, -1);
        Cv2.Circle(_ringMask, new Point(Half, Half), InnerMaskRadius, Scalar.Black, -1);
        _phaseWindow = BuildAnnularWindow(Tile, Half, InnerMaskRadius, Half - 2.0);
    }

    public MiniFix? Match(Frame frame, PixelRect region, WorldPoint? nearby, bool wide,
        CancellationToken token, MiniLocateMode mode = MiniLocateMode.Fast)
    {
        if (region.Width <= 0 || region.Height <= 0) return null;
        using var bgrTile = ExtractMinimapBgrTile(frame, region);
        if (bgrTile == null) return null;
        token.ThrowIfCancellationRequested();
        return MatchTile(bgrTile, nearby, wide, token, mode);
    }

    internal MiniFix? MatchTile(Mat bgrTile, WorldPoint? nearby, bool wide,
        CancellationToken token, MiniLocateMode mode)
    {
        if (bgrTile.Rows != Tile || bgrTile.Cols != Tile || bgrTile.Channels() != 3)
            return null;

        if (mode == MiniLocateMode.Precision && nearby is { } prior && !wide)
        {
            if (_direct.TryAlign(bgrTile, prior) is { } directFix)
            {
                _missStreak = 0;
                return directFix;
            }
            // Cold-recovery via Scheme F 3-tier stack, then immediately polish once with Scheme D.
            var coarse = LocatePhaseFThreeTier(bgrTile, prior, wide: false, token);
            if (coarse is { Ambiguous: false, Position: { } cp })
                return _direct.TryAlign(bgrTile, cp) ?? coarse;
            return coarse;
        }

        var fastFix = LocatePhaseFThreeTier(bgrTile, nearby, wide, token);
        if (mode == MiniLocateMode.Precision && fastFix is { Ambiguous: false, Position: { } pos })
            return _direct.TryAlign(bgrTile, pos) ?? fastFix;
        return fastFix;
    }

    /// <summary>
    /// Scheme F 3-tier automatic stack (no legacy template-matching fallback):
    /// Tier 1: Annular FFT phase correlation + 4-iter Huber Gauss-Newton polish
    /// Tier 2: SIFT annular translation voting (expanded radius / full-map on streak)
    /// Tier 3: Scheme E multi-channel masked FFT normalized correlation (L, a, b, Grad)
    /// </summary>
    internal MiniFix? LocatePhaseFThreeTier(Mat bgrTile, WorldPoint? prior, bool wide, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var gray = new Mat();
        Cv2.CvtColor(bgrTile, gray, ColorConversionCodes.BGR2GRAY);
        using var edge = BuildEdgeSignal(gray);

        // Tier 1: PhaseF FFT + Huber Gauss-Newton sub-pixel polish (try whenever prior is available; slightly stricter floor when wide).
        bool outOfRadius = false;
        if (prior is { } p)
        {
            double floor = wide ? 0.12 : PhaseResponseFloor;
            var tier1 = TryPhaseCorrelate(bgrTile, edge, p, floor, out outOfRadius);
            if (tier1 != null)
            {
                _missStreak = 0;
                return tier1;
            }
        }

        token.ThrowIfCancellationRequested();

        // Tier 2: SIFT annular translation voting (search around prior first even when wide/recovering; only go global if local misses or no prior).
        MiniFix? ambiguousFallback = null;
        MiniFix? tier2 = null;
        if (prior is { } p2)
        {
            double siftRadiusM = (wide || outOfRadius || _missStreak >= 1) ? 280.0 : 110.0;
            tier2 = TrySiftVote(gray, p2, siftRadiusM, token);
            if (tier2 is { Ambiguous: true })
            {
                ambiguousFallback = tier2;
                tier2 = null;
            }
        }
        if (tier2 == null)
        {
            tier2 = TrySiftVote(gray, null, 0, token);
            if (tier2 is { Ambiguous: true })
            {
                ambiguousFallback ??= tier2;
                tier2 = null;
            }
        }
        if (tier2 != null)
        {
            _missStreak = 0;
            return tier2;
        }

        token.ThrowIfCancellationRequested();

        // Tier 3: Scheme E multi-channel masked FFT normalized correlation (defeats textureless areas).
        if (prior is { } p3)
        {
            var tier3 = TrySpectralE(bgrTile, p3, wide ? 160.0 : 75.0);
            if (tier3 is { Ambiguous: false })
            {
                _missStreak = 0;
                return tier3;
            }
            if (tier3 != null) ambiguousFallback ??= tier3;
        }

        _missStreak++;
        return ambiguousFallback;
    }

    private MiniFix? TryPhaseCorrelate(Mat bgrTile, Mat qryEdge, WorldPoint prior, double responseFloor, out bool outOfRadius)
    {
        outOfRadius = false;
        int cx = (int)Math.Round(prior.X / _metersX);
        int cy = (int)Math.Round(prior.Y / _metersY);
        int x0 = cx - Half, y0 = cy - Half;
        if (x0 < 0 || y0 < 0 || x0 + Tile > _edgeRef.Cols || y0 + Tile > _edgeRef.Rows)
            return null;

        using var refCrop = new Mat(_edgeRef, new Rect(x0, y0, Tile, Tile));
        using var qNorm = NormalizeMasked(qryEdge, _ringMask);
        using var rNorm = NormalizeMasked(refCrop, _ringMask);
        if (qNorm == null || rNorm == null) return null;

        var shift = Cv2.PhaseCorrelate(qNorm, rNorm, _phaseWindow, out double response);
        if (!double.IsFinite(response) || !double.IsFinite(shift.X) || !double.IsFinite(shift.Y))
            return null;
        if (Math.Abs(shift.X) > PhaseMaxShiftPx || Math.Abs(shift.Y) > PhaseMaxShiftPx)
        {
            outOfRadius = true;
            return null;
        }
        if (response < responseFloor) return null;

        double dx = shift.X;
        double dy = shift.Y;

        // 4-iteration single-channel Huber Gauss-Newton sub-pixel polish (~0.6ms).
        int cx2 = (int)Math.Round(cx + dx);
        int cy2 = (int)Math.Round(cy + dy);
        int rx0 = cx2 - Half - 3, ry0 = cy2 - Half - 3;
        if (rx0 >= 0 && ry0 >= 0 && rx0 + Tile + 6 <= _edgeRef.Cols && ry0 + Tile + 6 <= _edgeRef.Rows)
        {
            using var refPad = new Mat(_edgeRef, new Rect(rx0, ry0, Tile + 6, Tile + 6));
            using var gxPad = new Mat();
            using var gyPad = new Mat();
            Cv2.Sobel(refPad, gxPad, MatType.CV_32F, 1, 0, ksize: 3, scale: 0.125);
            Cv2.Sobel(refPad, gyPad, MatType.CV_32F, 0, 1, ksize: 3, scale: 0.125);

            double subDx = (cx + dx) - cx2;
            double subDy = (cy + dy) - cy2;
            double initDx = subDx, initDy = subDy;
            bool ok = true;

            for (int iter = 0; iter < 4; iter++)
            {
                double sumR = 0, sumRR = 0;
                int n = 0;
                for (int v = 2; v < Tile - 2; v += 2)
                for (int u = 2; u < Tile - 2; u += 2)
                {
                    if (_phaseWindow.Get<float>(v, u) < 0.05f) continue;
                    var px = bgrTile.At<Vec3b>(v, u);
                    if (Math.Max(px.Item0, Math.Max(px.Item1, px.Item2)) < 42) continue;
                    double rv = Bilinear1(refPad, u + 3.0 + subDx, v + 3.0 + subDy);
                    sumR += rv;
                    sumRR += rv * rv;
                    n++;
                }
                if (n < 150) { ok = false; break; }
                double rMean = sumR / n;
                double rStd = Math.Sqrt(Math.Max(0, sumRR / n - rMean * rMean)) + 1e-3;

                double h00 = 1e-4, h01 = 0, h11 = 1e-4, b0 = 0, b1 = 0;
                for (int v = 2; v < Tile - 2; v += 2)
                for (int u = 2; u < Tile - 2; u += 2)
                {
                    if (_phaseWindow.Get<float>(v, u) < 0.05f) continue;
                    var px = bgrTile.At<Vec3b>(v, u);
                    if (Math.Max(px.Item0, Math.Max(px.Item1, px.Item2)) < 42) continue;
                    double sx = u + 3.0 + subDx;
                    double sy = v + 3.0 + subDy;
                    double rv = (Bilinear1(refPad, sx, sy) - rMean) / rStd;
                    double jx = Bilinear1(gxPad, sx, sy) / rStd;
                    double jy = Bilinear1(gyPad, sx, sy) / rStd;
                    double res = rv - qNorm.Get<float>(v, u);
                    double ar = Math.Abs(res);
                    double w = ar <= 1.2 ? 1.0 : 1.2 / (ar + 1e-6);
                    h00 += w * jx * jx;
                    h01 += w * jx * jy;
                    h11 += w * jy * jy;
                    b0 += w * jx * res;
                    b1 += w * jy * res;
                }
                double det = h00 * h11 - h01 * h01;
                if (Math.Abs(det) < 1e-8) { ok = false; break; }
                double stepX = Math.Clamp(-(h11 * b0 - h01 * b1) / det, -1.0, 1.0);
                double stepY = Math.Clamp(-(-h01 * b0 + h00 * b1) / det, -1.0, 1.0);
                subDx += stepX;
                subDy += stepY;
                if (double.Hypot(stepX, stepY) < 0.005) break;
            }

            if (ok && double.Hypot(subDx - initDx, subDy - initDy) <= 2.5)
            {
                dx = (cx2 - cx) + subDx;
                dy = (cy2 - cy) + subDy;
            }
        }

        WorldPoint refined = new((cx + dx) * _metersX, (cy + dy) * _metersY);
        return new MiniFix(refined, Math.Clamp(response, 0.0, 1.0), 0, false);
    }

    private MiniFix? TrySiftVote(Mat qryGray, WorldPoint? prior, double radiusM, CancellationToken token)
    {
        using var qDesc = new Mat();
        _sift.DetectAndCompute(qryGray, _ringMask, out var qKps, qDesc);
        if (qKps.Length < 6 || qDesc.Empty()) return null;

        KeyPoint[] rKps;
        Mat rDesc;
        int offsetX = 0, offsetY = 0;
        bool disposeRef = false;

        if (prior is { } p && radiusM > 0)
        {
            int cx = (int)Math.Round(p.X / _metersX);
            int cy = (int)Math.Round(p.Y / _metersY);
            int rx = (int)Math.Ceiling(radiusM / _metersX) + Half;
            int ry = (int)Math.Ceiling(radiusM / _metersY) + Half;
            var box = new Rect(cx - rx, cy - ry, 2 * rx, 2 * ry)
                .Intersect(new Rect(0, 0, _grayRef.Cols, _grayRef.Rows));
            if (box.Width < Tile || box.Height < Tile) return null;
            offsetX = box.X;
            offsetY = box.Y;
            using var sub = new Mat(_grayRef, box);
            rDesc = new Mat();
            disposeRef = true;
            _sift.DetectAndCompute(sub, null, out rKps, rDesc);
        }
        else
        {
            EnsureGlobalSift(token);
            if (_globalKps == null || _globalDesc == null || _globalDesc.Empty()) return null;
            rKps = _globalKps;
            rDesc = _globalDesc;
        }

        try
        {
            if (rKps.Length < 6 || rDesc.Empty()) return null;
            var knn = _matcher.KnnMatch(qDesc, rDesc, 2);
            var votes = new List<(double X, double Y)>();
            foreach (var pair in knn)
            {
                if (pair.Length < 2 || pair[0].Distance >= 0.85f * pair[1].Distance) continue;
                var qpt = qKps[pair[0].QueryIdx].Pt;
                var rpt = rKps[pair[0].TrainIdx].Pt;
                votes.Add((offsetX + rpt.X - qpt.X + Half, offsetY + rpt.Y - qpt.Y + Half));
            }
            if (votes.Count < 6) return null;

            // 2D translation consensus voting aligned with v91 (CLUSTER_PX=3.0, MIN_INLIERS=6, inliers >= 2*second+2).
            int bestCount = 0, runnerCount = 0;
            double bestX = 0, bestY = 0;
            for (int i = 0; i < votes.Count; i++)
            {
                int cnt = 0;
                double sx = 0, sy = 0;
                for (int j = 0; j < votes.Count; j++)
                {
                    if (double.Hypot(votes[j].X - votes[i].X, votes[j].Y - votes[i].Y) <= 3.0)
                    {
                        cnt++;
                        sx += votes[j].X;
                        sy += votes[j].Y;
                    }
                }
                if (cnt > bestCount)
                {
                    if (bestCount > 0 && double.Hypot(sx / cnt - bestX, sy / cnt - bestY) > 12.0)
                        runnerCount = bestCount;
                    bestCount = cnt;
                    bestX = sx / cnt;
                    bestY = sy / cnt;
                }
                else if (cnt > runnerCount && double.Hypot(sx / cnt - bestX, sy / cnt - bestY) > 12.0)
                {
                    runnerCount = cnt;
                }
            }

            if (bestCount < 6) return null;
            double score = Math.Clamp(bestCount / 14.0, 0.0, 1.0);
            double runnerScore = Math.Clamp(runnerCount / 14.0, 0.0, 1.0);
            if (bestCount < 2 * runnerCount + 2)
                return new MiniFix(null, score, runnerScore, true);

            return new MiniFix(new WorldPoint(bestX * _metersX, bestY * _metersY), score, runnerScore, false);
        }
        finally
        {
            if (disposeRef) rDesc.Dispose();
        }
    }

    internal MiniFix? TrySpectralE(Mat bgrTile, WorldPoint prior, double radiusM)
    {
        int cx = (int)Math.Round(prior.X / _metersX);
        int cy = (int)Math.Round(prior.Y / _metersY);
        int rx = Math.Min((int)Math.Ceiling(radiusM / _metersX), 120);
        int ry = Math.Min((int)Math.Ceiling(radiusM / _metersY), 120);
        int x0 = Math.Max(0, cx - Half - rx);
        int y0 = Math.Max(0, cy - Half - ry);
        int x1 = Math.Min(_scaledBgr.Cols, cx + Half + rx);
        int y1 = Math.Min(_scaledBgr.Rows, cy + Half + ry);
        int w = x1 - x0, h = y1 - y0;
        if (w < Tile + 8 || h < Tile + 8) return null;

        using var refSub = new Mat(_scaledBgr, new Rect(x0, y0, w, h));
        using var refGray = new Mat();
        using var qryGray = new Mat();
        Cv2.CvtColor(refSub, refGray, ColorConversionCodes.BGR2GRAY);
        Cv2.CvtColor(bgrTile, qryGray, ColorConversionCodes.BGR2GRAY);
        using var refDog = BuildDogBandpass(refGray);
        using var qryDog = BuildDogBandpass(qryGray);

        using var refLab = new Mat();
        using var qryLab = new Mat();
        Cv2.CvtColor(refSub, refLab, ColorConversionCodes.BGR2Lab);
        Cv2.CvtColor(bgrTile, qryLab, ColorConversionCodes.BGR2Lab);

        var rCh = Cv2.Split(refLab);
        var qCh = Cv2.Split(qryLab);
        using var combined = new Mat(h - Tile + 1, w - Tile + 1, MatType.CV_32FC1, Scalar.All(0));
        double totalWeight = 0.0;
        try
        {
            using (var dogResp = FftMaskedNcc(refDog, qryDog, _phaseWindow))
            {
                if (dogResp != null)
                {
                    Cv2.AddWeighted(combined, 1.0, dogResp, 0.50, 0, combined);
                    totalWeight += 0.50;
                }
            }

            // CIELAB chroma channels (a, b), skipping near-flat chroma (e.g. uniform snow) per v91 _crop_lab_ab.
            for (int c = 1; c <= 2; c++)
            {
                using var rF = new Mat();
                using var qF = new Mat();
                rCh[c].ConvertTo(rF, MatType.CV_32FC1);
                qCh[c].ConvertTo(qF, MatType.CV_32FC1);
                Cv2.MeanStdDev(qF, out _, out var qStd, _ringMask);
                if (qStd.Val0 < 1.5) continue;
                using var resp = FftMaskedNcc(rF, qF, _phaseWindow);
                if (resp != null)
                {
                    Cv2.AddWeighted(combined, 1.0, resp, 0.25, 0, combined);
                    totalWeight += 0.25;
                }
            }
        }
        finally
        {
            foreach (var m in rCh) m.Dispose();
            foreach (var m in qCh) m.Dispose();
        }

        if (totalWeight < 1e-6) return null;
        combined.ConvertTo(combined, MatType.CV_32FC1, 1.0 / totalWeight);

        Cv2.MinMaxLoc(combined, out _, out double peak, out _, out Point best);
        if (!double.IsFinite(peak) || peak < 0.28) return null;
        Cv2.Circle(combined, best, 14, Scalar.All(-1), -1);
        Cv2.MinMaxLoc(combined, out _, out double runner);
        if (peak - runner < 0.045) return new MiniFix(null, Math.Clamp(peak, 0, 1), Math.Clamp(runner, 0, 1), true);

        WorldPoint pos = new((x0 + best.X + Half) * _metersX, (y0 + best.Y + Half) * _metersY);
        return new MiniFix(pos, Math.Clamp(peak, 0, 1), Math.Clamp(runner, 0, 1), false);
    }

    /// <summary>
    /// Padfield (2012) local-energy masked FFT NCC matching v91 spectral_localizer._fft_masked_ncc_surface.
    /// Prevents bright high-contrast patches from creating false global peaks.
    /// </summary>
    private static Mat? FftMaskedNcc(Mat fieldF, Mat queryF, Mat weightF)
    {
        double wSum = Cv2.Sum(weightF).Val0;
        if (wSum < 1e-6) return null;

        using var qW = new Mat();
        Cv2.Multiply(queryF, weightF, qW);
        double qMean = Cv2.Sum(qW).Val0 / wSum;

        using var qZero = new Mat();
        Cv2.Subtract(queryF, Scalar.All(qMean), qZero);
        using var qwImg = new Mat();
        Cv2.Multiply(qZero, weightF, qwImg);
        double qNorm = Cv2.Norm(qwImg, NormTypes.L2);
        double qEnergy = qNorm * qNorm;
        if (qEnergy < 1e-6) return null;

        int outH = fieldF.Rows - queryF.Rows + 1;
        int outW = fieldF.Cols - queryF.Cols + 1;
        int dftH = Cv2.GetOptimalDFTSize(fieldF.Rows);
        int dftW = Cv2.GetOptimalDFTSize(fieldF.Cols);

        double sMean = Cv2.Mean(fieldF).Val0;
        using var sCentered = new Mat();
        Cv2.Subtract(fieldF, Scalar.All(sMean), sCentered);
        using var s2 = new Mat();
        Cv2.Multiply(sCentered, sCentered, s2);
        using var w2 = new Mat();
        Cv2.Multiply(weightF, weightF, w2);

        using var num = Correlate2D(sCentered, qwImg, dftH, dftW, outH, outW);
        using var locE = Correlate2D(s2, w2, dftH, dftW, outH, outW);

        Cv2.Max(locE, 0.0, locE);
        locE.ConvertTo(locE, MatType.CV_32FC1, qEnergy);
        Cv2.Sqrt(locE, locE);
        Cv2.Add(locE, Scalar.All(1e-5), locE);

        var ncc = new Mat();
        Cv2.Divide(num, locE, ncc);
        Cv2.Min(ncc, 1.0, ncc);
        Cv2.Max(ncc, -1.0, ncc);
        return ncc;
    }

    private static Mat Correlate2D(Mat a, Mat b, int dftH, int dftW, int outH, int outW)
    {
        using var aPad = new Mat(dftH, dftW, MatType.CV_32FC1, Scalar.All(0));
        using var bPad = new Mat(dftH, dftW, MatType.CV_32FC1, Scalar.All(0));
        using (var aRoi = new Mat(aPad, new Rect(0, 0, a.Cols, a.Rows)))
            a.CopyTo(aRoi);
        using (var bRoi = new Mat(bPad, new Rect(0, 0, b.Cols, b.Rows)))
            b.CopyTo(bRoi);

        using var aSpec = new Mat();
        using var bSpec = new Mat();
        using var prod = new Mat();
        using var inv = new Mat();
        Cv2.Dft(aPad, aSpec, DftFlags.ComplexOutput);
        Cv2.Dft(bPad, bSpec, DftFlags.ComplexOutput);
        Cv2.MulSpectrums(aSpec, bSpec, prod, DftFlags.None, conjB: true);
        Cv2.Dft(prod, inv, DftFlags.Inverse | DftFlags.RealOutput | DftFlags.Scale);
        return new Mat(inv, new Rect(0, 0, outW, outH)).Clone();
    }

    private static Mat BuildDogBandpass(Mat gray)
    {
        using var grayF = new Mat();
        gray.ConvertTo(grayF, MatType.CV_32FC1);
        using var gSmall = new Mat();
        using var gLarge = new Mat();
        Cv2.GaussianBlur(grayF, gSmall, new Size(0, 0), 1.2);
        Cv2.GaussianBlur(grayF, gLarge, new Size(0, 0), 4.0);
        var dog = new Mat();
        Cv2.Subtract(gSmall, gLarge, dog);
        return dog;
    }

    private void EnsureGlobalSift(CancellationToken token)
    {
        if (_globalKps != null) return;
        token.ThrowIfCancellationRequested();
        using var globalSift = SIFT.Create(6000, contrastThreshold: 0.03);
        _globalDesc = new Mat();
        globalSift.DetectAndCompute(_grayRef, null, out _globalKps, _globalDesc);
    }

    private static Mat? ExtractMinimapBgrTile(Frame frame, PixelRect region)
    {
        using var source = frame.View();
        using var crop = source.Crop(region);
        using var normalized = new Mat();
        Cv2.Resize(crop, normalized, new Size(Diameter, Diameter), interpolation:
            region.Width > Diameter ? InterpolationFlags.Area : InterpolationFlags.Linear);
        using var bgr = new Mat();
        if (normalized.Channels() == 4)
            Cv2.CvtColor(normalized, bgr, ColorConversionCodes.BGRA2BGR);
        else
            normalized.CopyTo(bgr);
        Rect box = new(Diameter / 2 - Half, Diameter / 2 - Half, Tile, Tile);
        return new Mat(bgr, box).Clone();
    }

    private static Mat BuildEdgeSignal(Mat gray)
    {
        using var grayF = new Mat();
        gray.ConvertTo(grayF, MatType.CV_32FC1);
        using var gx = new Mat();
        using var gy = new Mat();
        using var mag = new Mat();
        Cv2.Sobel(grayF, gx, MatType.CV_32F, 1, 0, ksize: 3);
        Cv2.Sobel(grayF, gy, MatType.CV_32F, 0, 1, ksize: 3);
        Cv2.Magnitude(gx, gy, mag);
        var fused = new Mat();
        Cv2.AddWeighted(mag, 0.65, grayF, 0.35, 0, fused);
        return fused;
    }

    private static Mat? NormalizeMasked(Mat src32F, Mat mask8U)
    {
        Cv2.MeanStdDev(src32F, out var mean, out var stddev, mask8U);
        if (stddev.Val0 < 1e-4) return null;
        var norm = new Mat();
        src32F.ConvertTo(norm, MatType.CV_32FC1, 1.0 / (stddev.Val0 + 1e-3), -mean.Val0 / (stddev.Val0 + 1e-3));
        return norm;
    }

    private static double Bilinear1(Mat m, double x, double y)
    {
        int ix = Math.Clamp((int)Math.Floor(x), 0, m.Cols - 2);
        int iy = Math.Clamp((int)Math.Floor(y), 0, m.Rows - 2);
        double fx = x - ix, fy = y - iy;
        return (m.Get<float>(iy, ix) * (1 - fx) + m.Get<float>(iy, ix + 1) * fx) * (1 - fy)
             + (m.Get<float>(iy + 1, ix) * (1 - fx) + m.Get<float>(iy + 1, ix + 1) * fx) * fy;
    }

    private static Mat BuildAnnularWindow(int size, double center, double innerR, double outerR)
    {
        var win = new Mat(size, size, MatType.CV_32FC1, Scalar.All(0));
        const double innerFeather = 6.0;
        const double outerFeather = 12.0;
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

    public void Dispose()
    {
        _globalDesc?.Dispose();
        _matcher.Dispose();
        _sift.Dispose();
        _direct.Dispose();
        _phaseWindow.Dispose();
        _ringMask.Dispose();
        _edgeRef.Dispose();
        _grayRef.Dispose();
        _scaledBgr.Dispose();
    }
}
