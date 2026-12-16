using APAPNext.Core.Storage;

namespace APAPNext.Games.AzurPromilia.Perception;

public sealed record EggSite(string Id, double X, double Y);

// APAP bearing_fix: solve perpendicular residuals in metres, never project a world buoy.
public sealed class TargetBearings(double units, IReadOnlyList<EggSite> sites)
{
    private readonly record struct Ray(double X, double Y, double Dx, double Dy);
    private readonly List<Ray> lines = [];
    public static TargetEstimate? Match(double x, double y, double units, IReadOnlyList<EggSite> sites,
        int count = 0, double uncertainty = 10)
    {
        if (!(units > 0)) return null;
        var candidates = sites.Select(s => (Site: s, Distance: double.Hypot(s.X - x, s.Y - y) / units))
            .OrderBy(s => s.Distance).Take(2).ToArray();
        if (candidates.Length == 0 || candidates[0].Distance > Math.Min(12, uncertainty) ||
            candidates.Length > 1 && candidates[1].Distance - candidates[0].Distance < uncertainty) return null;
        var site = candidates[0].Site;
        return new(site.X, site.Y, site.Id, count, uncertainty);
    }

    public TargetEstimate? Add(double x, double y, double bearing)
    {
        if (!(units > 0) || !double.IsFinite(x + y + bearing)) return null;
        var ray = new Ray(x / units, y / units, Math.Sin(bearing), Math.Cos(bearing));
        if (lines.Any(a => double.Hypot(a.X - ray.X, a.Y - ray.Y) < 3)) return null;
        if (lines.Count == 48) lines.RemoveAt(0);
        lines.Add(ray);
        if (lines.Count < 2) return null;
        var active = lines.ToList();
        for (int drops = 0; drops <= 2; drops++)
        {
            if (!Spread(active) || Solve(active) is not { } result) return null;
            var (px, py, error, total, worst, index) = result;
            double gate = 16 + 3 * (active.Count - 2);
            if ((worst > 9 || total > gate) && active.Count >= 4 && drops < 2)
            {
                var reduced = active.ToList();
                reduced.RemoveAt(index);
                if (Spread(reduced)) { active = reduced; continue; }
            }
            if (total > gate || !(error <= 25) || Math.Max(Math.Abs(px), Math.Abs(py)) * units > 4096)
                return null;
            foreach (var a in active)
            {
                double range = (px - a.X) * a.Dx + (py - a.Y) * a.Dy;
                if (range is < 40 or > 195) return null;
            }
            return Match(px * units, py * units, units, sites, active.Count, error)
                ?? new(px * units, py * units, null, active.Count, error);
        }
        return null;
    }

    private static bool Spread(List<Ray> active) => active.Any(a => active.Any(b =>
        Math.Abs(a.Dx * b.Dy - a.Dy * b.Dx) >= Math.Sin(8 * Math.PI / 180)));

    // Legacy bearing_fix.triangulate, bearing-only branch. Fit robustly, then
    // recompute covariance without Huber weighting to assess the retained rays.
    private static (double X, double Y, double Error, double Total, double Worst, int Index)? Solve(List<Ray> active)
    {
        double px = 0, py = 0;
        Span<double> huber = stackalloc double[active.Count];
        huber.Fill(1);
        for (int i = 0; i <= 5; i++)
        {
            double xx = 0, xy = 0, yy = 0, bx = 0, by = 0, worst = 0, total = 0;
            int index = 0;
            for (int j = 0; j < active.Count; j++)
            {
                var a = active[j];
                double along = i == 0 ? 60 : Math.Max(1, (px - a.X) * a.Dx + (py - a.Y) * a.Dy);
                double sigma = double.Hypot(3, along * Math.PI * 2.5 / 180);
                double b = a.X * a.Dy - a.Y * a.Dx;
                double weight = (i == 5 ? 1 : huber[j]) / (sigma * sigma);
                if (i == 5)
                {
                    double residual = px * a.Dy - py * a.Dx - b;
                    double chi = residual * residual * weight;
                    total += chi;
                    if (chi > worst) { worst = chi; index = j; }
                }
                huber[j] = sigma;
                xx += weight * a.Dy * a.Dy;
                xy -= weight * a.Dx * a.Dy;
                yy += weight * a.Dx * a.Dx;
                bx += weight * a.Dy * b;
                by -= weight * a.Dx * b;
            }
            double spread = double.Hypot(xx - yy, 2 * xy);
            double minimum = (xx + yy - spread) / 2;
            if (!(minimum > 0) || xx + yy + spread > 2e6 * minimum) return null;
            if (i == 5) return (px, py, 2 / Math.Sqrt(minimum), total, worst, index);
            double det = xx * yy - xy * xy;
            px = (bx * yy - by * xy) / det;
            py = (by * xx - bx * xy) / det;
            for (int j = 0; j < active.Count; j++)
            {
                var a = active[j];
                double r = Math.Abs((px - a.X) * a.Dy - (py - a.Y) * a.Dx);
                huber[j] = r <= 2 * huber[j] ? 1 : 2 * huber[j] / r;
            }
        }
        return null;
    }
}
