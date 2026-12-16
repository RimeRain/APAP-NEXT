using System;
using System.IO;
using ApapNext.Core;
using OpenCvSharp;

namespace ApapNext.Games.AzurPromilia;

public readonly record struct VisualPoseFix(
    bool Accepted,
    double WorldX,
    double WorldZ,
    double Response,
    string Backend,
    double? HeadingRad = null);

public sealed class PhaseCorrelateLocalizer : IDisposable
{
    public const double MinimapCenterRatioX = 144.5 / 1920.0;
    public const double MinimapCenterRatioY = 123.0 / 1080.0;
    public const double MinimapRadiusPx1080 = 92.8;
    public const double QueryHalfPx = 83.0;
    public const double QueryRIn = 30.0;
    public const double QueryROut = 82.8;
    public const double MinimapRadiusMeters = 60.0;
    public const double MinimapPxPerMeter = MinimapRadiusPx1080 / MinimapRadiusMeters;

    private readonly Mat _refSignal;
    private readonly Mat _refGray8;
    private readonly Mat _annularWindow;
    private readonly Mat _validMask;
    private readonly double _scaleFromBigMap;
    private readonly int _querySide;
    private int _missStreak;

    public bool IsReady => !_refSignal.Empty();
    public int RefWidth => _refSignal.Cols;
    public int RefHeight => _refSignal.Rows;

    private PhaseCorrelateLocalizer(Mat refSignal, Mat refGray8, double scaleFromBigMap, int querySide = 167)
    {
        _refSignal = refSignal;
        _refGray8 = refGray8;
        _scaleFromBigMap = scaleFromBigMap;
        _querySide = querySide;
        var winCx = querySide == 167 ? 83.5 : querySide / 2.0;
        var winCy = querySide == 167 ? 83.0 : querySide / 2.0;
        _annularWindow = BuildAnnularCosineWindow(querySide, querySide, winCx, winCy, QueryRIn, QueryROut, 12.0);
        _validMask = new Mat();
        Cv2.Compare(_annularWindow, new Scalar(0.05), _validMask, CmpType.GT);
    }

    public static PhaseCorrelateLocalizer? TryLoadFromBigMap(string bigMapImagePath)
    {
        if (string.IsNullOrWhiteSpace(bigMapImagePath) || !File.Exists(bigMapImagePath))
            return null;

        using var bgr = Cv2.ImRead(bigMapImagePath, ImreadModes.Color);
        if (bgr.Empty())
            return null;

        var scaleFromBigMap = MinimapPxPerMeter / SproutValleyMapProjection.BigMapPxPerMeter;
        var scaledW = Math.Max(256, (int)Math.Round(8192.0 * scaleFromBigMap));
        var scaledH = Math.Max(256, (int)Math.Round(8192.0 * scaleFromBigMap));

        using var resized = new Mat();
        Cv2.Resize(bgr, resized, new Size(scaledW, scaledH), 0, 0, InterpolationFlags.Area);
        var refGray8 = new Mat();
        Cv2.CvtColor(resized, refGray8, ColorConversionCodes.BGR2GRAY);
        var refSignal = ComputeEdgeSignal(resized);
        return new PhaseCorrelateLocalizer(refSignal, refGray8, scaleFromBigMap);
    }

    public static PhaseCorrelateLocalizer CreateFromReferenceMat(Mat refBgr, double scaleFromBigMap = 1.0, int querySide = 167)
    {
        var refGray8 = new Mat();
        if (refBgr.Channels() == 3)
            Cv2.CvtColor(refBgr, refGray8, ColorConversionCodes.BGR2GRAY);
        else
            refBgr.CopyTo(refGray8);
        var refSignal = ComputeEdgeSignal(refBgr);
        return new PhaseCorrelateLocalizer(refSignal, refGray8, scaleFromBigMap, querySide);
    }

    public static Mat ComputeEdgeSignal(Mat input)
    {
        using var gray8 = new Mat();
        if (input.Channels() == 3)
            Cv2.CvtColor(input, gray8, ColorConversionCodes.BGR2GRAY);
        else if (input.Channels() == 4)
            Cv2.CvtColor(input, gray8, ColorConversionCodes.BGRA2GRAY);
        else
            input.CopyTo(gray8);

        using var gray32 = new Mat();
        gray8.ConvertTo(gray32, MatType.CV_32FC1);
        using var gx = new Mat();
        using var gy = new Mat();
        Cv2.Sobel(gray32, gx, MatType.CV_32FC1, 1, 0, ksize: 3);
        Cv2.Sobel(gray32, gy, MatType.CV_32FC1, 0, 1, ksize: 3);
        using var mag = new Mat();
        Cv2.Magnitude(gx, gy, mag);

        var signal = new Mat();
        Cv2.AddWeighted(mag, 0.65, gray32, 0.35, 0.0, signal);
        return signal;
    }

    public static Mat BuildAnnularCosineWindow(int rows, int cols, double cx, double cy, double rIn, double rOut, double taper = 12.0)
    {
        var win = new Mat(rows, cols, MatType.CV_32FC1);
        var t = Math.Max(1.0, taper);
        for (var y = 0; y < rows; y++)
        {
            var dy = y - cy;
            for (var x = 0; x < cols; x++)
            {
                var r = double.Hypot(x - cx, dy);
                float w;
                if (r <= rIn || r >= rOut)
                {
                    w = 0f;
                }
                else if (r < rIn + t)
                {
                    var u = (r - rIn) / t;
                    w = (float)(0.5 * (1.0 - Math.Cos(Math.PI * u)));
                }
                else if (r > rOut - t)
                {
                    var u = (rOut - r) / t;
                    w = (float)(0.5 * (1.0 - Math.Cos(Math.PI * u)));
                }
                else
                {
                    w = 1f;
                }
                win.Set(y, x, w);
            }
        }
        return win;
    }

    public (double RefX, double RefY) WorldToRefPixel(double worldX, double worldZ)
    {
        var scale = _refSignal.Cols / 8192.0;
        var rx = (worldX + 4096.0) * scale;
        var ry = (4096.0 - worldZ) * scale;
        return (rx, ry);
    }

    public (double WorldX, double WorldZ) RefPixelToWorld(double refX, double refY)
    {
        var scale = _refSignal.Cols / 8192.0;
        var wx = refX / scale - 4096.0;
        var wz = 4096.0 - refY / scale;
        return (wx, wz);
    }

    public VisualPoseFix LocateFromMinimapPatch(Mat minimapPatchBgr, double priorRefX, double priorRefY, double maxShiftPx = 45.0, double minResponse = 0.14)
    {
        if (minimapPatchBgr.Empty() || _refSignal.Empty())
            return new VisualPoseFix(false, 0, 0, 0, "PhaseF:Empty");

        using var patch = minimapPatchBgr.Cols == _querySide && minimapPatchBgr.Rows == _querySide
            ? minimapPatchBgr.Clone()
            : minimapPatchBgr.Resize(new Size(_querySide, _querySide), 0, 0, InterpolationFlags.Area);

        var half = _querySide / 2;
        var roiCenterX = _querySide == 167 ? 83.5 : half;
        var roiCenterY = _querySide == 167 ? 83.0 : half;
        var cx = (int)Math.Round(priorRefX);
        var cy = (int)Math.Round(priorRefY);
        var x0 = cx - half;
        var y0 = cy - half;
        if (x0 < 0 || y0 < 0 || x0 + _querySide > _refSignal.Cols || y0 + _querySide > _refSignal.Rows)
            return new VisualPoseFix(false, 0, 0, 0, "PhaseF:OutOfBounds");

        using var qrySig = ComputeEdgeSignal(patch);
        using var refPatch = new Mat(_refSignal, new Rect(x0, y0, _querySide, _querySide));

        Cv2.MeanStdDev(qrySig, out var qMean, out var qStd, _validMask);
        Cv2.MeanStdDev(refPatch, out var rMean, out var rStd, _validMask);

        using var qNorm = new Mat();
        using var rNorm = new Mat();
        Cv2.Subtract(qrySig, qMean, qNorm);
        Cv2.Divide(qNorm, new Scalar(qStd.Val0 + 1e-3), qNorm);
        Cv2.Subtract(refPatch, rMean, rNorm);
        Cv2.Divide(rNorm, new Scalar(rStd.Val0 + 1e-3), rNorm);

        using var q64 = new Mat();
        using var r64 = new Mat();
        using var w64 = new Mat();
        qNorm.ConvertTo(q64, MatType.CV_64FC1);
        rNorm.ConvertTo(r64, MatType.CV_64FC1);
        _annularWindow.ConvertTo(w64, MatType.CV_64FC1);

        var shift = Cv2.PhaseCorrelate(q64, r64, w64, out var response);
        var heading = EstimateCenterArrowHeading(patch);

        var estRefX = x0 + roiCenterX + shift.X;
        var estRefY = y0 + roiCenterY + shift.Y;

        // Pass 2: v91 single-channel Huber Gauss-Newton sub-pixel polish (~0.6ms)
        if (response >= 0.10 && double.IsFinite(shift.X) && double.IsFinite(shift.Y))
        {
            var cx2 = (int)Math.Round(cx + shift.X);
            var cy2 = (int)Math.Round(cy + shift.Y);
            var x02 = cx2 - half - 3;
            var y02 = cy2 - half - 3;
            var w2 = _querySide + 6;
            var h2 = _querySide + 6;
            if (x02 >= 0 && y02 >= 0 && x02 + w2 <= _refSignal.Cols && y02 + h2 <= _refSignal.Rows)
            {
                using var refPad = new Mat(_refSignal, new Rect(x02, y02, w2, h2));
                using var gxPad = new Mat();
                using var gyPad = new Mat();
                Cv2.Sobel(refPad, gxPad, MatType.CV_32FC1, 1, 0, ksize: 3, scale: 0.125);
                Cv2.Sobel(refPad, gyPad, MatType.CV_32FC1, 0, 1, ksize: 3, scale: 0.125);

                var initSubDx = (cx + shift.X) - cx2;
                var initSubDy = (cy + shift.Y) - cy2;
                var subDx = initSubDx;
                var subDy = initSubDy;
                var validCoords = new System.Collections.Generic.List<(float X, float Y, float Q)>(8192);
                var isBgr = patch.Channels() == 3;

                for (var py = 0; py < _querySide; py++)
                {
                    for (var px = 0; px < _querySide; px++)
                    {
                        if (_validMask.At<byte>(py, px) == 0) continue;
                        if (isBgr)
                        {
                            var bgr = patch.At<Vec3b>(py, px);
                            if (Math.Max(bgr.Item0, Math.Max(bgr.Item1, bgr.Item2)) < 42) continue;
                        }
                        validCoords.Add((px + 3f, py + 3f, qNorm.At<float>(py, px)));
                    }
                }

                if (validCoords.Count >= 400)
                {
                    var n = validCoords.Count;
                    var rv = new float[n];
                    var rgx = new float[n];
                    var rgy = new float[n];
                    var okPolish = true;

                    for (var iter = 0; iter < 4; iter++)
                    {
                        double sumR = 0.0;
                        for (var i = 0; i < n; i++)
                        {
                            var sx = validCoords[i].X + (float)subDx;
                            var sy = validCoords[i].Y + (float)subDy;
                            var ix = (int)Math.Floor(sx);
                            var iy = (int)Math.Floor(sy);
                            if (ix < 0 || iy < 0 || ix + 1 >= w2 || iy + 1 >= h2)
                            {
                                okPolish = false;
                                break;
                            }
                            var fx = sx - ix;
                            var fy = sy - iy;
                            var w00 = (1f - fx) * (1f - fy);
                            var w10 = fx * (1f - fy);
                            var w01 = (1f - fx) * fy;
                            var w11 = fx * fy;

                            var v = w00 * refPad.At<float>(iy, ix) + w10 * refPad.At<float>(iy, ix + 1)
                                  + w01 * refPad.At<float>(iy + 1, ix) + w11 * refPad.At<float>(iy + 1, ix + 1);
                            rv[i] = v;
                            sumR += v;
                            rgx[i] = w00 * gxPad.At<float>(iy, ix) + w10 * gxPad.At<float>(iy, ix + 1)
                                   + w01 * gxPad.At<float>(iy + 1, ix) + w11 * gxPad.At<float>(iy + 1, ix + 1);
                            rgy[i] = w00 * gyPad.At<float>(iy, ix) + w10 * gyPad.At<float>(iy, ix + 1)
                                   + w01 * gyPad.At<float>(iy + 1, ix) + w11 * gyPad.At<float>(iy + 1, ix + 1);
                        }
                        if (!okPolish) break;

                        var rAvg = sumR / n;
                        double sumSq = 0.0;
                        for (var i = 0; i < n; i++)
                        {
                            var d = rv[i] - rAvg;
                            sumSq += d * d;
                        }
                        var rStdInv = 1.0 / (Math.Sqrt(sumSq / n) + 1e-3);

                        double h00 = 1e-4, h01 = 0.0, h11 = 1e-4, b0 = 0.0, b1 = 0.0;
                        for (var i = 0; i < n; i++)
                        {
                            var rn = (rv[i] - rAvg) * rStdInv;
                            var jx = rgx[i] * rStdInv;
                            var jy = rgy[i] * rStdInv;
                            var res = rn - validCoords[i].Q;
                            var absRes = Math.Abs(res);
                            var w = absRes <= 1.2 ? 1.0 : 1.2 / (absRes + 1e-6);
                            h00 += w * jx * jx;
                            h01 += w * jx * jy;
                            h11 += w * jy * jy;
                            b0 += w * jx * res;
                            b1 += w * jy * res;
                        }
                        var det = h00 * h11 - h01 * h01;
                        if (Math.Abs(det) < 1e-8)
                        {
                            okPolish = false;
                            break;
                        }
                        var stepX = -(h11 * b0 - h01 * b1) / det;
                        var stepY = -(-h01 * b0 + h00 * b1) / det;
                        subDx += Math.Clamp(stepX, -1.0, 1.0);
                        subDy += Math.Clamp(stepY, -1.0, 1.0);
                        if (double.Hypot(stepX, stepY) < 0.005) break;
                    }

                    if (okPolish && double.Hypot(subDx - initSubDx, subDy - initSubDy) <= 2.5)
                    {
                        estRefX = (cx2 - half + roiCenterX) + subDx;
                        estRefY = (cy2 - half + roiCenterY) + subDy;
                    }
                }
            }
        }

        if (response >= minResponse && double.Hypot(estRefX - priorRefX, estRefY - priorRefY) <= maxShiftPx)
        {
            _missStreak = 0;
            var (wx, wz) = RefPixelToWorld(estRefX, estRefY);
            return new VisualPoseFix(true, wx, wz, response, "PhaseF", heading);
        }

        // Level-2 SIFT fallback inside a local corridor window around prior (widens on consecutive misses)
        var pad = _missStreak >= 1 ? 256 : 160;
        var sx0 = Math.Max(0, cx - pad);
        var sy0 = Math.Max(0, cy - pad);
        var sw = Math.Min(_refGray8.Cols - sx0, pad * 2);
        var sh = Math.Min(_refGray8.Rows - sy0, pad * 2);
        if (sw >= _querySide && sh >= _querySide)
        {
            using var subRef = new Mat(_refGray8, new Rect(sx0, sy0, sw, sh));
            using var subQry = new Mat();
            if (patch.Channels() == 3) Cv2.CvtColor(patch, subQry, ColorConversionCodes.BGR2GRAY);
            else patch.CopyTo(subQry);

            using var subRefCont = subRef.Clone();
            using var subQryCont = subQry.Clone();
            var refBytes = new byte[subRefCont.Rows * subRefCont.Cols];
            var qryBytes = new byte[subQryCont.Rows * subQryCont.Cols];
            System.Runtime.InteropServices.Marshal.Copy(subRefCont.Data, refBytes, 0, refBytes.Length);
            System.Runtime.InteropServices.Marshal.Copy(subQryCont.Data, qryBytes, 0, qryBytes.Length);
            var sift = OpenCvVision.RegisterSubMap(refBytes, subRefCont.Cols, subRefCont.Rows, qryBytes, subQryCont.Cols, subQryCont.Rows, minInliers: 6);
            if (sift.Success)
            {
                _missStreak = 0;
                var siftRefX = sx0 + sift.MapX;
                var siftRefY = sy0 + sift.MapY;
                var (wx, wz) = RefPixelToWorld(siftRefX, siftRefY);
                return new VisualPoseFix(true, wx, wz, Math.Min(1.0, sift.Inliers / 20.0), "PhaseF:SiftFallback", heading);
            }
        }

        // Level-3 Spectral/Masked NCC fallback (handles low-texture grass/water regions)
        var specPad = 140;
        var tx0 = Math.Max(0, cx - specPad);
        var ty0 = Math.Max(0, cy - specPad);
        var tw = Math.Min(_refSignal.Cols - tx0, specPad * 2);
        var th = Math.Min(_refSignal.Rows - ty0, specPad * 2);
        if (tw > _querySide && th > _querySide)
        {
            using var subSig = new Mat(_refSignal, new Rect(tx0, ty0, tw, th));
            using var res = new Mat();
            Cv2.MatchTemplate(subSig, qrySig, res, TemplateMatchModes.CCoeffNormed, _validMask);
            Cv2.MinMaxLoc(res, out _, out var maxVal, out _, out var maxLoc);
            if (double.IsFinite(maxVal) && maxVal >= 0.30)
            {
                _missStreak = 0;
                var specRefX = tx0 + maxLoc.X + roiCenterX;
                var specRefY = ty0 + maxLoc.Y + roiCenterY;
                var (wx, wz) = RefPixelToWorld(specRefX, specRefY);
                return new VisualPoseFix(true, wx, wz, maxVal, "PhaseF:SpectralFallback", heading);
            }
        }

        _missStreak++;
        return new VisualPoseFix(false, 0, 0, response, "PhaseF:LowResponse", heading);
    }

    public VisualPoseFix Locate(FramePacket frame, double priorWorldX, double priorWorldZ)
    {
        if (frame.Width < 320 || frame.Height < 240 || _refSignal.Empty())
            return new VisualPoseFix(false, priorWorldX, priorWorldZ, 0, "PhaseF:SmallFrame");

        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.BgraBuffer);
        using var bgr = new Mat();
        Cv2.CvtColor(raw, bgr, ColorConversionCodes.BGRA2BGR);

        var scale = frame.Height / 1080.0;
        var half = Math.Max(32, (int)Math.Round(QueryHalfPx * scale));
        var side = half * 2 + 1;
        var cx = frame.Width == 1920 && frame.Height == 1080 ? 144 : (int)Math.Floor(MinimapCenterRatioX * frame.Width);
        var cy = frame.Width == 1920 && frame.Height == 1080 ? 123 : (int)Math.Round(MinimapCenterRatioY * frame.Height);
        var x0 = Math.Clamp(cx - half, 0, Math.Max(0, frame.Width - 2));
        var y0 = Math.Clamp(cy - half, 0, Math.Max(0, frame.Height - 2));
        var w = Math.Min(side, frame.Width - x0);
        var h = Math.Min(side, frame.Height - y0);
        if (w < 32 || h < 32)
            return new VisualPoseFix(false, priorWorldX, priorWorldZ, 0, "PhaseF:CropInvalid");

        using var crop = new Mat(bgr, new Rect(x0, y0, w, h));
        var (refX, refY) = WorldToRefPixel(priorWorldX, priorWorldZ);
        return LocateFromMinimapPatch(crop, refX, refY);
    }

    public double? EstimateHeading(FramePacket frame)
    {
        if (frame.Width < 320 || frame.Height < 240)
            return null;

        var scale = frame.Height / 1080.0;
        var half = Math.Max(32, (int)Math.Round(QueryHalfPx * scale));
        var side = half * 2 + 1;
        var cx = frame.Width == 1920 && frame.Height == 1080 ? 144 : (int)Math.Floor(MinimapCenterRatioX * frame.Width);
        var cy = frame.Width == 1920 && frame.Height == 1080 ? 123 : (int)Math.Round(MinimapCenterRatioY * frame.Height);
        var x0 = Math.Clamp(cx - half, 0, Math.Max(0, frame.Width - 2));
        var y0 = Math.Clamp(cy - half, 0, Math.Max(0, frame.Height - 2));
        var w = Math.Min(side, frame.Width - x0);
        var h = Math.Min(side, frame.Height - y0);
        if (w < 48 || h < 48)
            return null;

        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.BgraBuffer);
        using var roiBgra = new Mat(raw, new Rect(x0, y0, w, h));
        using var roiBgr = new Mat();
        Cv2.CvtColor(roiBgra, roiBgr, ColorConversionCodes.BGRA2BGR);
        return EstimateCenterArrowHeading(roiBgr);
    }

    public static double? EstimateCenterArrowHeading(Mat minimapPatchBgr)
    {
        if (minimapPatchBgr.Empty() || minimapPatchBgr.Cols < 48 || minimapPatchBgr.Rows < 48)
            return null;

        using var hsv = new Mat();
        Cv2.CvtColor(minimapPatchBgr, hsv, ColorConversionCodes.BGR2HSV);

        var cx = minimapPatchBgr.Cols / 2.0;
        var cy = minimapPatchBgr.Rows / 2.0;
        var rMax = Math.Min(16.0, Math.Min(cx, cy) - 1.0);
        var x0 = Math.Max(0, (int)Math.Floor(cx - rMax));
        var y0 = Math.Max(0, (int)Math.Floor(cy - rMax));
        var x1 = Math.Min(minimapPatchBgr.Cols - 1, (int)Math.Ceiling(cx + rMax));
        var y1 = Math.Min(minimapPatchBgr.Rows - 1, (int)Math.Ceiling(cy + rMax));

        // Step 1: Compute golden arrow soft centroid using v91 gold_membership (HSV Hue [9,45], S>55, V>125)
        var sumW = 0.0;
        var sumX = 0.0;
        var sumY = 0.0;
        var wGrid = new double[y1 - y0 + 1, x1 - x0 + 1];

        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if (double.Hypot(x - cx, y - cy) > rMax) continue;
                var p = hsv.At<Vec3b>(y, x);
                var h = (double)p.Item0;
                var s = (double)p.Item1;
                var v = (double)p.Item2;
                var hue = Math.Clamp(Math.Min(h - 9.0, 45.0 - h) / 4.0, 0.0, 1.0);
                var sat = Math.Clamp((s - 55.0) / 40.0, 0.0, 1.0);
                var val = Math.Clamp((v - 125.0) / 40.0, 0.0, 1.0);
                var g = hue * sat * val;
                if (g <= 0.05) continue;

                wGrid[y - y0, x - x0] = g;
                sumW += g;
                sumX += x * g;
                sumY += y * g;
            }
        }

        if (sumW < 6.0) return null;
        var gx = sumX / sumW;
        var gy = sumY / sumW;
        if (double.Hypot(gx - cx, gy - cy) > 5.0) return null;

        // Step 2: Polar tip histogram relative to golden centroid (tip extends furthest from centroid)
        const int bins = 72;
        var hist = new double[bins];
        var totalWeight = 0.0;

        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var g = wGrid[y - y0, x - x0];
                if (g <= 0.05) continue;
                var dx = x - gx;
                var dy = y - gy;
                var dist = double.Hypot(dx, dy);
                if (dist < 1.5 || dist > rMax) continue;

                var w = g * dist * dist;
                var angle = Math.Atan2(-dy, dx);
                var bin = (int)Math.Floor((angle + Math.PI) / (2.0 * Math.PI) * bins) % bins;
                if (bin < 0) bin += bins;
                hist[bin] += w;
                totalWeight += w;
            }
        }

        if (totalWeight < 15.0) return null;

        var bestBin = 0;
        var bestScore = -1.0;
        for (var i = 0; i < bins; i++)
        {
            var prev = hist[(i - 1 + bins) % bins];
            var next = hist[(i + 1) % bins];
            var s = 0.2 * prev + 0.6 * hist[i] + 0.2 * next;
            if (s > bestScore)
            {
                bestScore = s;
                bestBin = i;
            }
        }

        if (bestScore <= totalWeight / 18.0) return null;

        var peakAngle = ((bestBin + 0.5) / bins) * 2.0 * Math.PI - Math.PI;
        var sumSin = 0.0;
        var sumCos = 0.0;
        for (var i = 0; i < bins; i++)
        {
            var binAngle = ((i + 0.5) / bins) * 2.0 * Math.PI - Math.PI;
            if (Math.Abs(MinimapSteering.WrapAngle(binAngle - peakAngle)) <= 0.40)
            {
                sumCos += Math.Cos(binAngle) * hist[i];
                sumSin += Math.Sin(binAngle) * hist[i];
            }
        }

        if (double.Hypot(sumCos, sumSin) < 1e-6) return null;
        return MinimapSteering.WrapAngle(Math.Atan2(sumSin, sumCos));
    }

    public void Dispose()
    {
        _refSignal.Dispose();
        _refGray8.Dispose();
        _annularWindow.Dispose();
        _validMask.Dispose();
    }
}
