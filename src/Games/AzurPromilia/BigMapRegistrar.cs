using System.Runtime.CompilerServices;
using APAPNext.Core.Vision;
using OpenCvSharp;
using OpenCvSharp.Features2D;

namespace APAPNext.Games.AzurPromilia;

// Coordinates are relative to the visible content, not the WGC frame or screen.
public sealed record MapRegistration(string MapId, long FrameTime, double A, double B, double Tx, double Ty,
    int Matches, int Inliers, double MaxResidualWorld)
{
    public double MedianResidualWorld { get; init; }
    public (double X, double Y) ToWorld(double x, double y) =>
        (A * x - B * y + Tx, Ty - B * x - A * y);
}

public static class BigMapRegistrar
{
    private const int Side = 1920;
    private const int Minimum = 15;

    private sealed class ReferenceCache(KeyPoint[] landmarks, Mat descriptors)
    {
        public KeyPoint[] Landmarks { get; } = landmarks;
        public Mat Descriptors { get; } = descriptors;
        public object Gate { get; } = new();
    }

    private static readonly ConditionalWeakTable<WorldMap, ReferenceCache> Cache = new();

    private static ReferenceCache GetReference(WorldMap map) => Cache.GetValue(map, static m =>
    {
        using var sift = SIFT.Create(6000);
        using var reference = new Mat();
        using (var original = Cv2.ImDecode(m.Png, ImreadModes.Grayscale))
        {
            if (original.Empty() || original.Width != original.Height) throw new InvalidDataException("底图无效");
            Cv2.Resize(original, reference, new Size(Side, Side), 0, 0, InterpolationFlags.Area);
        }
        var descriptors = new Mat();
        sift.DetectAndCompute(reference, null, out var landmarks, descriptors);
        return new(landmarks, descriptors);
    });

    // One-shot calibration only. Never reuse a transform after map drag or zoom.
    public static MapRegistration Register(FrameSnapshot frame, WorldMap map)
    {
        double units = (double)map.Side / Side;
        var reference = GetReference(map);
        var landmarks = reference.Landmarks;
        var referenceFeatures = reference.Descriptors;
        using var sift = SIFT.Create(6000);
        var area = frame.Content;
        using var raw = Mat.FromPixelData(frame.Bgra.Length / frame.Stride, frame.Stride / 4,
            MatType.CV_8UC4, frame.Bgra.ToArray(), frame.Stride);
        using var crop = new Mat(raw, new Rect(area.Left, area.Top, area.Width, area.Height));
        using var gray = new Mat();
        Cv2.CvtColor(crop, gray, ColorConversionCodes.BGRA2GRAY);
        using var features = new Mat();
        sift.DetectAndCompute(gray, null, out var points, features);
        if (features.Empty() || referenceFeatures.Rows < 2) throw new InvalidDataException("地图特征不足");

        DMatch[][] rawMatches;
        lock (reference.Gate)
        {
            using var matcher = new BFMatcher(NormTypes.L2);
            rawMatches = matcher.KnnMatch(features, referenceFeatures, 2);
        }
        var matches = rawMatches
            .Where(pair => pair.Length == 2 && pair[0].Distance < 0.75 * pair[1].Distance)
            .Select(pair => pair[0]).OrderBy(m => m.Distance).DistinctBy(m => m.TrainIdx).ToArray();
        if (matches.Length < Minimum) throw new InvalidDataException($"有效匹配不足：{matches.Length}（请确认游戏大地图已打开且所选地图 {map.Id} 与当前区域一致）");
        var src = matches.Select(m => points[m.QueryIdx].Pt).ToArray();
        var dst = matches.Select(m => landmarks[m.TrainIdx].Pt).ToArray();
        using var from = Mat.FromPixelData(src.Length, 1, MatType.CV_32FC2, src);
        using var to = Mat.FromPixelData(dst.Length, 1, MatType.CV_32FC2, dst);
        using var mask = new Mat();
        using var fit = Cv2.EstimateAffinePartial2D(from, to, mask, RobustEstimationAlgorithms.RANSAC, 10, 5000);
        if (fit == null || fit.Empty() || mask.Empty()) throw new InvalidDataException("无法求解大地图变换");
        var indices = Enumerable.Range(0, src.Length).Where(i => mask.At<byte>(i, 0) != 0).ToArray();
        if (indices.Length < Minimum) throw new InvalidDataException($"配准内点不足：{indices.Length}/{src.Length}（请确认游戏处于 {map.Id} 区域大地图且未缩放过度）");
        double a = fit.At<double>(0, 0), b = fit.At<double>(1, 0);
        double tx = fit.At<double>(0, 2), ty = fit.At<double>(1, 2);
        if (!(a > 0) || Math.Abs(b) > a * 0.1) throw new InvalidDataException("与北向地图不符");
        var residuals = indices.Select(i =>
        {
            var ex = a * src[i].X - b * src[i].Y + tx - dst[i].X;
            var ey = b * src[i].X + a * src[i].Y + ty - dst[i].Y;
            return Math.Sqrt(ex * ex + ey * ey) * units;
        }).Order().ToArray();
        double residual = residuals[^1];
        if (residuals.Any(r => !double.IsFinite(r))) throw new InvalidDataException("配准残差无效");
        return new(map.Id, frame.ReceivedAt, a * units, b * units, (tx - Side / 2) * units,
            (Side / 2 - ty) * units, matches.Length, indices.Length, residual)
            { MedianResidualWorld = residuals[residuals.Length / 2] };
    }
}
