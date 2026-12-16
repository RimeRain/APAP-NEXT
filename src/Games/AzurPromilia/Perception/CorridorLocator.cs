using OpenCvSharp;
using OpenCvSharp.Features2D;

namespace APAPNext.Games.AzurPromilia.Perception;

// North-up, fixed scale. The reference is a moving tile of the same atlas as the dense fallback.
public sealed class CorridorLocator : IDisposable
{
    private readonly SIFT sift = SIFT.Create(0, 3, .01, 12);
    private readonly BFMatcher matcher = new(NormTypes.L2);
    private readonly Mat descriptors = new();
    private KeyPoint[] landmarks = [];
    private Rect tile;
    private const int Half = 192;
    public readonly record struct Vote(double X, double Y, double U, double V);
    public readonly record struct Result(double X, double Y, int Count, double Sigma);

    public Result? Locate(Mat atlas, Mat gray, Mat mask, int x, int y, int radius)
    {
        if (x < Half || y < Half || x + Half >= atlas.Width || y + Half >= atlas.Height) return null;
        if (tile.Width == 0 || Math.Abs(tile.X + Half - x) > 48 || Math.Abs(tile.Y + Half - y) > 48)
        {
            tile = new(x - Half, y - Half, Half * 2, Half * 2);
            using var crop = new Mat(atlas, tile);
            sift.DetectAndCompute(crop, null, out landmarks, descriptors);
        }
        if (landmarks.Length < 2 || descriptors.Empty()) return null;
        using var query = new Mat();
        using var ring = new Mat();
        Cv2.Resize(gray, query, new Size(167, 167));
        Cv2.Resize(mask, ring, query.Size(), 0, 0, InterpolationFlags.Nearest);
        using var features = new Mat();
        sift.DetectAndCompute(query, ring, out var points, features);
        if (points.Length < 6 || features.Empty()) return null;
        var used = new HashSet<int>();
        var votes = new List<Vote>();
        foreach (var pair in matcher.KnnMatch(features, descriptors, 2)
            .Where(p => p.Length == 2 && p[0].Distance < .85 * p[1].Distance).OrderBy(p => p[0].Distance))
        {
            var m = pair[0];
            var q = points[m.QueryIdx].Pt;
            var t = landmarks[m.TrainIdx].Pt;
            double u = q.X - 83, v = q.Y - 83;
            double px = tile.X + t.X - u, py = tile.Y + t.Y - v;
            if (double.Hypot(px - x, py - y) > radius + 3 || used.Contains(m.TrainIdx) ||
                votes.Any(a => double.Hypot(a.U - u, a.V - v) <= 2)) continue;
            used.Add(m.TrainIdx);
            votes.Add(new(px, py, u, v));
            if (votes.Count == 128) break;
        }
        return Consensus(votes);
    }

    public static Result? Consensus(IReadOnlyList<Vote> votes)
    {
        if (votes.Count < 6) return null;
        static double Distance(Vote a, Vote b) => double.Hypot(a.X - b.X, a.Y - b.Y);
        static double Median(IEnumerable<double> values)
        {
            var sorted = values.Order().ToArray();
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }
        var seed = votes.MaxBy(p => votes.Count(q => Distance(p, q) <= 3));
        var group = votes.Where(p => Distance(p, seed) <= 3).ToArray();
        var center = new Vote(Median(group.Select(a => a.X)), Median(group.Select(a => a.Y)), 0, 0);
        var good = votes.Where(p => Distance(p, center) <= 3).ToArray();
        var rest = votes.Where(p => Distance(p, center) > 12).ToArray();
        int n = good.Length;
        if (n < 6 || rest.Any(p => n < 2 * rest.Count(q => Distance(p, q) <= 3) + 2)) return null;
        if (n < 10 && good.Select(p => (p.U >= 0, p.V >= 0)).Distinct().Count() == 1 &&
            Math.Max(good.Max(p => p.U) - good.Min(p => p.U), good.Max(p => p.V) - good.Min(p => p.V)) < 18) return null;
        double rms = Math.Sqrt(good.Average(p => Math.Pow(Distance(p, center), 2)));
        return new(center.X, center.Y, n, 1.5 + 2 * rms / Math.Sqrt(n) + 6d / n);
    }

    public void Dispose() { descriptors.Dispose(); matcher.Dispose(); sift.Dispose(); }
}
