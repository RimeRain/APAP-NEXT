using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>
/// Scheme D: 3-level pyramid 4-channel (Lab + Sobel magnitude) 2-DOF Huber Gauss-Newton direct alignment.
/// Default high-precision minimap localizer for on-foot travel and precise waypoint arrival.
/// </summary>
internal sealed class DirectLocator : IDisposable
{
    private const int Tile = 152;
    private const int Half = 76;
    private static readonly double[] Scales = [0.25, 0.5, 1.0];
    private static readonly int[] MaxIters = [8, 6, 5];
    private static readonly double[] HuberDeltas = [1.6, 1.2, 0.9];

    private readonly Mat[] _refPyr;
    private readonly Mat[] _gxPyr;
    private readonly Mat[] _gyPyr;
    private readonly double _metersX;
    private readonly double _metersY;

    public DirectLocator(Mat scaledBgr, double metersX, double metersY)
    {
        _metersX = metersX;
        _metersY = metersY;

        var f0 = BuildFeatures(scaledBgr);
        var f1 = new Mat();
        var f2 = new Mat();
        Cv2.PyrDown(f0, f1);
        Cv2.PyrDown(f1, f2);
        _refPyr = [f0, f1, f2];
        _gxPyr = new Mat[3];
        _gyPyr = new Mat[3];
        for (int i = 0; i < 3; i++)
        {
            var gx = new Mat();
            var gy = new Mat();
            Cv2.Sobel(_refPyr[i], gx, MatType.CV_32F, 1, 0, ksize: 3, scale: 0.125);
            Cv2.Sobel(_refPyr[i], gy, MatType.CV_32F, 0, 1, ksize: 3, scale: 0.125);
            _gxPyr[i] = gx;
            _gyPyr[i] = gy;
        }
    }

    internal static Mat BuildFeatures(Mat bgr)
    {
        using var lab8 = new Mat();
        Cv2.CvtColor(bgr, lab8, ColorConversionCodes.BGR2Lab);
        using var lab = new Mat();
        lab8.ConvertTo(lab, MatType.CV_32FC3);
        var ch = Cv2.Split(lab);
        try
        {
            using var gx = new Mat();
            using var gy = new Mat();
            using var gmag = new Mat();
            Cv2.Sobel(ch[0], gx, MatType.CV_32F, 1, 0, ksize: 3);
            Cv2.Sobel(ch[0], gy, MatType.CV_32F, 0, 1, ksize: 3);
            Cv2.Magnitude(gx, gy, gmag);
            gmag.ConvertTo(gmag, MatType.CV_32FC1, 0.25);

            using var aScaled = new Mat();
            using var bScaled = new Mat();
            ch[1].ConvertTo(aScaled, MatType.CV_32FC1, 1.4, -128.0 * 1.4);
            ch[2].ConvertTo(bScaled, MatType.CV_32FC1, 1.4, -128.0 * 1.4);

            var merged = new Mat();
            Cv2.Merge([ch[0], gmag, aScaled, bScaled], merged);
            return merged;
        }
        finally
        {
            foreach (var m in ch) m.Dispose();
        }
    }

    public MiniFix? TryAlign(Mat minimapBgrTile, WorldPoint prior, double maxRadiusM = 60.0)
    {
        if (minimapBgrTile.Rows != Tile || minimapBgrTile.Cols != Tile || minimapBgrTile.Channels() != 3)
            return null;

        double cx = prior.X / _metersX;
        double cy = prior.Y / _metersY;
        if (!double.IsFinite(cx) || !double.IsFinite(cy)) return null;

        using var msk0 = BuildValidMask(minimapBgrTile);
        if (Cv2.CountNonZero(msk0) < 400) return null;

        using var qry0 = BuildFeatures(minimapBgrTile);
        using var qry1 = new Mat();
        using var qry2 = new Mat();
        Cv2.PyrDown(qry0, qry1);
        Cv2.PyrDown(qry1, qry2);
        Mat[] qryPyr = [qry0, qry1, qry2];

        using var msk1F = new Mat();
        using var msk2F = new Mat();
        using var msk1 = new Mat();
        using var msk2 = new Mat();
        Cv2.PyrDown(msk0, msk1F);
        Cv2.Threshold(msk1F, msk1, 0.7, 1.0, ThresholdTypes.Binary);
        Cv2.PyrDown(msk1, msk2F);
        Cv2.Threshold(msk2F, msk2, 0.7, 1.0, ThresholdTypes.Binary);
        Mat[] mskPyr = [msk0, msk1, msk2];

        const double center0 = Half;
        for (int lvl = 0; lvl < 3; lvl++)
        {
            int pyrIdx = 2 - lvl;
            double scale = Scales[lvl];
            int maxIter = MaxIters[lvl];
            double dNorm = HuberDeltas[lvl];
            double maxStep = lvl < 2 ? 4.0 : 2.0;

            var refF = _refPyr[pyrIdx];
            var refGx = _gxPyr[pyrIdx];
            var refGy = _gyPyr[pyrIdx];
            var qryF = qryPyr[pyrIdx];
            var msk = mskPyr[pyrIdx];

            var samples = ExtractValidQuery(qryF, msk, (center0 + 0.5) * scale - 0.5, out var qNorm);
            if (samples.Count < 30) return null;

            double lx = (cx + 0.5) * scale - 0.5;
            double ly = (cy + 0.5) * scale - 0.5;
            int rw = refF.Cols, rh = refF.Rows;

            var rVals = new Vec4f[samples.Count];
            var rGxs = new Vec4f[samples.Count];
            var rGys = new Vec4f[samples.Count];

            for (int iter = 0; iter < maxIter; iter++)
            {
                if (!SampleReference(refF, refGx, refGy, samples, lx, ly, rw, rh, rVals, rGxs, rGys))
                    return null;

                ComputeMeanStd(rVals, out var rMean, out var rStd);

                double h00 = 1e-4, h01 = 0, h11 = 1e-4, b0 = 0, b1 = 0;
                for (int k = 0; k < samples.Count; k++)
                {
                    var rv = rVals[k];
                    var gx = rGxs[k];
                    var gy = rGys[k];
                    var qv = qNorm[k];

                    double r0 = (rv.Item0 - rMean.Item0) / rStd.Item0 - qv.Item0;
                    double r1 = (rv.Item1 - rMean.Item1) / rStd.Item1 - qv.Item1;
                    double r2 = (rv.Item2 - rMean.Item2) / rStd.Item2 - qv.Item2;
                    double r3 = (rv.Item3 - rMean.Item3) / rStd.Item3 - qv.Item3;

                    double pixErr = Math.Sqrt(r0 * r0 + r1 * r1 + r2 * r2 + r3 * r3);
                    double w = pixErr <= dNorm ? 1.0 : dNorm / (pixErr + 1e-6);

                    double jx0 = gx.Item0 / rStd.Item0, jy0 = gy.Item0 / rStd.Item0;
                    double jx1 = gx.Item1 / rStd.Item1, jy1 = gy.Item1 / rStd.Item1;
                    double jx2 = gx.Item2 / rStd.Item2, jy2 = gy.Item2 / rStd.Item2;
                    double jx3 = gx.Item3 / rStd.Item3, jy3 = gy.Item3 / rStd.Item3;

                    h00 += w * (jx0 * jx0 + jx1 * jx1 + jx2 * jx2 + jx3 * jx3);
                    h01 += w * (jx0 * jy0 + jx1 * jy1 + jx2 * jy2 + jx3 * jy3);
                    h11 += w * (jy0 * jy0 + jy1 * jy1 + jy2 * jy2 + jy3 * jy3);
                    b0 += w * (jx0 * r0 + jx1 * r1 + jx2 * r2 + jx3 * r3);
                    b1 += w * (jy0 * r0 + jy1 * r1 + jy2 * r2 + jy3 * r3);
                }

                double det = h00 * h11 - h01 * h01;
                if (Math.Abs(det) < 1e-8) break;
                double dx = -(h11 * b0 - h01 * b1) / det;
                double dy = -(-h01 * b0 + h00 * b1) / det;
                double stepMag = double.Hypot(dx, dy);
                if (stepMag > maxStep)
                {
                    dx *= maxStep / stepMag;
                    dy *= maxStep / stepMag;
                }
                lx += dx;
                ly += dy;
                if (stepMag < 0.02) break;
            }

            cx = (lx + 0.5) / scale - 0.5;
            cy = (ly + 0.5) / scale - 0.5;
        }

        // Full-resolution Huber-robust inlier-filtered ZNCC verification.
        var fullSamples = ExtractValidQuery(qry0, msk0, center0, out var qFull);
        if (fullSamples.Count < 200) return null;
        var rFull = new Vec4f[fullSamples.Count];
        if (!SampleReferenceValues(_refPyr[0], fullSamples, cx, cy, _refPyr[0].Cols, _refPyr[0].Rows, rFull))
            return null;

        ComputeMeanStd(rFull, out var rfMean, out var rfStd);
        var inliers = new List<int>(fullSamples.Count);
        double allDot = 0;
        for (int k = 0; k < fullSamples.Count; k++)
        {
            double rn0 = (rFull[k].Item0 - rfMean.Item0) / rfStd.Item0;
            double rn1 = (rFull[k].Item1 - rfMean.Item1) / rfStd.Item1;
            double rn2 = (rFull[k].Item2 - rfMean.Item2) / rfStd.Item2;
            double rn3 = (rFull[k].Item3 - rfMean.Item3) / rfStd.Item3;
            var qv = qFull[k];
            double d0 = rn0 - qv.Item0, d1 = rn1 - qv.Item1, d2 = rn2 - qv.Item2, d3 = rn3 - qv.Item3;
            allDot += rn0 * qv.Item0 + rn1 * qv.Item1 + rn2 * qv.Item2 + rn3 * qv.Item3;
            if (Math.Sqrt(d0 * d0 + d1 * d1 + d2 * d2 + d3 * d3) <= 1.8)
                inliers.Add(k);
        }

        double inlierRatio = (double)inliers.Count / fullSamples.Count;
        double score;
        if (inliers.Count >= 200)
        {
            var rIn = new Vec4f[inliers.Count];
            var qIn = new Vec4f[inliers.Count];
            for (int i = 0; i < inliers.Count; i++)
            {
                int k = inliers[i];
                rIn[i] = rFull[k];
                qIn[i] = qFull[k];
            }
            ComputeMeanStd(rIn, out var rmIn, out var rsIn);
            ComputeMeanStd(qIn, out var qmIn, out var qsIn);
            double dot = 0;
            for (int i = 0; i < inliers.Count; i++)
            {
                dot += ((rIn[i].Item0 - rmIn.Item0) / rsIn.Item0) * ((qIn[i].Item0 - qmIn.Item0) / qsIn.Item0)
                     + ((rIn[i].Item1 - rmIn.Item1) / rsIn.Item1) * ((qIn[i].Item1 - qmIn.Item1) / qsIn.Item1)
                     + ((rIn[i].Item2 - rmIn.Item2) / rsIn.Item2) * ((qIn[i].Item2 - qmIn.Item2) / qsIn.Item2)
                     + ((rIn[i].Item3 - rmIn.Item3) / rsIn.Item3) * ((qIn[i].Item3 - qmIn.Item3) / qsIn.Item3);
            }
            score = dot / (inliers.Count * 4.0);
        }
        else
        {
            score = allDot / (fullSamples.Count * 4.0);
        }

        WorldPoint world = new(cx * _metersX, cy * _metersY);
        if (world.DistanceTo(prior) > maxRadiusM * 1.25) return null;

        bool accepted = (score >= 0.36 && inlierRatio >= 0.35) || (score >= 0.28 && inlierRatio >= 0.55);
        if (!accepted || !double.IsFinite(score)) return null;
        return new MiniFix(world, Math.Clamp(score, 0, 1), 0, false);
    }

    private static Mat BuildValidMask(Mat bgr)
    {
        var mask = new Mat(Tile, Tile, MatType.CV_32FC1, Scalar.All(0));
        // Match v91 r_in=34px so the rotating player arrow and glowing FOV cone never pollute alignment.
        const double innerSq = 34.0 * 34.0;
        const double outerSq = (Half - 2.0) * (Half - 2.0);
        for (int y = 0; y < Tile; y++)
        {
            double dy = y - Half;
            for (int x = 0; x < Tile; x++)
            {
                double dx = x - Half;
                double r2 = dx * dx + dy * dy;
                if (r2 < innerSq || r2 > outerSq) continue;
                var px = bgr.At<Vec3b>(y, x);
                int maxC = Math.Max(px.Item0, Math.Max(px.Item1, px.Item2));
                if (maxC >= 42) mask.Set(y, x, 1.0f);
            }
        }
        return mask;
    }

    private static List<(double Ox, double Oy)> ExtractValidQuery(Mat qryF, Mat msk, double center, out Vec4f[] qNorm)
    {
        var coords = new List<(double Ox, double Oy)>();
        var vals = new List<Vec4f>();
        int rows = qryF.Rows;
        int cols = qryF.Cols;
        int stride = rows >= Tile ? 2 : 1;
        for (int y = 0; y < rows; y += stride)
        for (int x = 0; x < cols; x += stride)
        {
            if (msk.Get<float>(y, x) <= 0.5f) continue;
            coords.Add((x - center, y - center));
            vals.Add(qryF.At<Vec4f>(y, x));
        }
        var arr = vals.ToArray();
        ComputeMeanStd(arr, out var mean, out var std);
        qNorm = new Vec4f[arr.Length];
        for (int i = 0; i < arr.Length; i++)
        {
            qNorm[i] = new Vec4f(
                (arr[i].Item0 - mean.Item0) / std.Item0,
                (arr[i].Item1 - mean.Item1) / std.Item1,
                (arr[i].Item2 - mean.Item2) / std.Item2,
                (arr[i].Item3 - mean.Item3) / std.Item3);
        }
        return coords;
    }

    private static bool SampleReference(Mat refF, Mat refGx, Mat refGy,
        List<(double Ox, double Oy)> samples, double lx, double ly, int rw, int rh,
        Vec4f[] rVals, Vec4f[] rGxs, Vec4f[] rGys)
    {
        for (int k = 0; k < samples.Count; k++)
        {
            double sx = lx + samples[k].Ox;
            double sy = ly + samples[k].Oy;
            if (sx < 2 || sy < 2 || sx > rw - 3 || sy > rh - 3) return false;
            rVals[k] = Bilinear4(refF, sx, sy);
            rGxs[k] = Bilinear4(refGx, sx, sy);
            rGys[k] = Bilinear4(refGy, sx, sy);
        }
        return true;
    }

    private static bool SampleReferenceValues(Mat refF, List<(double Ox, double Oy)> samples,
        double cx, double cy, int rw, int rh, Vec4f[] rVals)
    {
        for (int k = 0; k < samples.Count; k++)
        {
            double sx = cx + samples[k].Ox;
            double sy = cy + samples[k].Oy;
            if (sx < 1 || sy < 1 || sx > rw - 2 || sy > rh - 2) return false;
            rVals[k] = Bilinear4(refF, sx, sy);
        }
        return true;
    }

    private static Vec4f Bilinear4(Mat m, double x, double y)
    {
        int ix = (int)Math.Floor(x);
        int iy = (int)Math.Floor(y);
        float fx = (float)(x - ix);
        float fy = (float)(y - iy);
        float w00 = (1 - fx) * (1 - fy);
        float w10 = fx * (1 - fy);
        float w01 = (1 - fx) * fy;
        float w11 = fx * fy;
        var v00 = m.At<Vec4f>(iy, ix);
        var v10 = m.At<Vec4f>(iy, ix + 1);
        var v01 = m.At<Vec4f>(iy + 1, ix);
        var v11 = m.At<Vec4f>(iy + 1, ix + 1);
        return new Vec4f(
            v00.Item0 * w00 + v10.Item0 * w10 + v01.Item0 * w01 + v11.Item0 * w11,
            v00.Item1 * w00 + v10.Item1 * w10 + v01.Item1 * w01 + v11.Item1 * w11,
            v00.Item2 * w00 + v10.Item2 * w10 + v01.Item2 * w01 + v11.Item2 * w11,
            v00.Item3 * w00 + v10.Item3 * w10 + v01.Item3 * w01 + v11.Item3 * w11);
    }

    private static void ComputeMeanStd(Vec4f[] vals, out Vec4f mean, out Vec4f std)
    {
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0;
        int n = vals.Length;
        for (int i = 0; i < n; i++)
        {
            s0 += vals[i].Item0;
            s1 += vals[i].Item1;
            s2 += vals[i].Item2;
            s3 += vals[i].Item3;
        }
        double m0 = s0 / n, m1 = s1 / n, m2 = s2 / n, m3 = s3 / n;
        double v0 = 0, v1 = 0, v2 = 0, v3 = 0;
        for (int i = 0; i < n; i++)
        {
            double d0 = vals[i].Item0 - m0; v0 += d0 * d0;
            double d1 = vals[i].Item1 - m1; v1 += d1 * d1;
            double d2 = vals[i].Item2 - m2; v2 += d2 * d2;
            double d3 = vals[i].Item3 - m3; v3 += d3 * d3;
        }
        mean = new Vec4f((float)m0, (float)m1, (float)m2, (float)m3);
        std = new Vec4f(
            (float)(Math.Sqrt(v0 / n) + 1e-3),
            (float)(Math.Sqrt(v1 / n) + 1e-3),
            (float)(Math.Sqrt(v2 / n) + 1e-3),
            (float)(Math.Sqrt(v3 / n) + 1e-3));
    }

    public void Dispose()
    {
        for (int i = 0; i < 3; i++)
        {
            _refPyr[i].Dispose();
            _gxPyr[i].Dispose();
            _gyPyr[i].Dispose();
        }
    }
}
