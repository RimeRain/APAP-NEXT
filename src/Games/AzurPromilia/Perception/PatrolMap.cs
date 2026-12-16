using APAPNext.Core.Storage;
using System.Text.Json;
using APAPNext.Games.AzurPromilia.Navigation;

namespace APAPNext.Games.AzurPromilia.Perception;

public sealed record PatrolSite(string Id, string Kind, double X, double Y, double Z);
public sealed record PatrolMap(string MapId, double Units, double Ox, double Oy, double X0, double Y0,
    double Cell, int Width, int Height, double Base, double Step, byte[] Data, PatrolSite[] Sites)
{
    public static PatrolMap? Load(string folder, string mapId)
    {
        var path = Path.Combine(folder, $"patrol-v1-{mapId}.json");
        if (!File.Exists(path)) return null;
        var hash = mapId == "felis" ? "B1FE00F0C77C181D828B1F67197ADA8886F407C79C267329CF35F48A1092BC50"
            : "D63757FC95D308CB7EDA6F2F142BF40295899C191B2813B6C2200EB10E9170BA";
        var map = JsonSerializer.Deserialize<PatrolMap>(WorldMap.Verified(path, hash));
        return map?.MapId == mapId ? map : throw new InvalidDataException("巡航目录与底图不匹配");
    }

    public double? Terrain(double x, double y)
    {
        double u = (x / Units + Ox - X0) / Cell, v = (y / Units + Oy - Y0) / Cell;
        if (!(u >= 0 && u <= Width - 1 && v >= 0 && v <= Height - 1)) return null;
        int c = Math.Min(Width - 2, (int)u), r = Math.Min(Height - 2, (int)v);
        double Column(int i) => Data[i * Height + r] * (1 - v + r) + Data[i * Height + r + 1] * (v - r);
        return Math.Round(Base + Step * (Column(c) * (1 - u + c) + Column(c + 1) * (u - c)), 1);
    }

    public TargetEstimate? NearHabitat(double x, double y)
    {
        var nearby = Sites.Where(s => s.Kind != "egg")
            .Select(s => (Site: s, Distance: double.Hypot(x - s.X, y - s.Y) / Units))
            .Where(p => p.Distance <= 16).OrderBy(p => p.Distance).Take(2).ToArray();
        if (nearby.Length == 0 || nearby[0].Site.Kind != "habitat" || nearby[0].Distance > 8 ||
            nearby.Length > 1 && nearby[1].Distance - nearby[0].Distance < 6) return null;
        var site = nearby[0].Site;
        return new(site.X, site.Y, site.Id, 0, 8);
    }

    // scan_pulse.project_3d_distance_to_horizontal, north-clockwise radians.
    public RoutePoint? Project(Sighting a, bool special)
    {
        if (a.Distance is not int d || d <= 0 || a.Z is not double z ||
            !double.IsFinite(z + a.X + a.Y + a.Angle)) return null;
        double dx = Math.Sin(a.Angle), dy = Math.Cos(a.Angle);
        RoutePoint Point(double distance) => new(a.X + distance * dx * Units, a.Y + distance * dy * Units);
        if (special)
        {
            double tolerance = Math.Max(14, .25 * d);
            double limit = Math.Clamp(Math.Atan2(10, d) * 180 / Math.PI + 4.5, 10, 16);
            double best = double.PositiveInfinity;
            PatrolSite? chosen = null;
            foreach (var s in Sites)
            {
                if (s.Kind == "egg") continue;
                double x = (s.X - a.X) / Units, y = (s.Y - a.Y) / Units;
                double r = double.Hypot(x, y);
                if (r < 1 || r > d + tolerance) continue;
                double angle = Math.Abs(Math.Atan2(x * dy - y * dx, x * dx + y * dy)) * 180 / Math.PI;
                double error = Math.Abs(double.Hypot(r, z - s.Z) - d);
                if (angle > limit || error > tolerance || error + .6 * angle >= best) continue;
                chosen = s;
                best = error + .6 * angle;
            }
            if (chosen != null)
            {
                double dz = z - chosen.Z;
                return chosen.Kind != "habitat" || Math.Abs(dz) >= d ? null : Point(Math.Sqrt(d * d - dz * dz));
            }
        }
        var p = Point(0);
        for (int i = 0; i < 3; i++)
        {
            if (Terrain(p.X, p.Y) is not double ground) return null;
            double dz = Math.Min(.85 * d, Math.Abs(z - ground));
            p = Point(Math.Sqrt(d * d - dz * dz));
        }
        return Terrain(p.X, p.Y) is double top && Math.Abs(double.Hypot(
            double.Hypot(p.X - a.X, p.Y - a.Y) / Units, z - top) - d) <= Math.Max(5, d * .08) ? p : null;
    }

    // The bearing-only solution must independently select a single static nest.
    // Never feed a height-dependent binding back into the height filter.
    public double? NestHeight(TargetEstimate geometry, IReadOnlyList<Sighting> samples)
    {
        if (geometry.Bearings < 3 || geometry.ErrorMeters > 15) return null;
        var options = Sites.Where(s => s.Kind == "egg" &&
            double.Hypot(geometry.X - s.X, geometry.Y - s.Y) / Units <= 12).Take(2).ToArray();
        if (options.Length != 1) return null;
        var site = options[0];
        List<double> values = [];
        foreach (var a in samples)
        {
            if (a.Distance is not int d) continue;
            double x = (site.X - a.X) / Units, y = (site.Y - a.Y) / Units;
            double horizontal = double.Hypot(x, y);
            if (horizontal < 40 || horizontal >= d ||
                x * Math.Sin(a.Angle) + y * Math.Cos(a.Angle) <= 0 ||
                Math.Abs(x * Math.Cos(a.Angle) - y * Math.Sin(a.Angle)) > 6) return null;
            double delta = Math.Sqrt(d * d - horizontal * horizontal);
            if (delta < .3 * d || Terrain(a.X, a.Y) is not double ground ||
                site.Z - delta > ground - 5 || site.Z + delta < ground + 4) return null;
            values.Add(site.Z + delta);
        }
        if (values.Count < 3 || values.Max() - values.Min() > 6) return null;
        values.Sort();
        return values[values.Count / 2];
    }

    private TargetEstimate? Fuse(string kind, IReadOnlyList<Sighting> samples, TargetEstimate? fix)
    {
        var points = samples.Where(a => a.Distance != null && a.Z != null).TakeLast(8)
            .Select(a => (Sample: a, Point: Project(a, kind == "special_kibo")))
            .Where(p => p.Point is RoutePoint q && double.Hypot(q.X - p.Sample.X, q.Y - p.Sample.Y) / Units is >= 40 and <= 195)
            .Select(p => (p.Sample, P: p.Point!.Value)).ToArray();
        if (points.Length < 2) return fix;
        double Distance(RoutePoint a, RoutePoint b) => double.Hypot(a.X - b.X, a.Y - b.Y) / Units;
        var seed = points.MaxBy(a => points.Count(b => Distance(a.P, b.P) <= 12));
        var group = points.Where(p => Distance(p.P, seed.P) <= 12).ToArray();
        if (group.Length * 2 <= points.Length || !group.Any(p =>
            double.Hypot(p.Sample.X - seed.Sample.X, p.Sample.Y - seed.Sample.Y) >= 3 * Units)) return fix;
        var center = new RoutePoint(group.Average(p => p.P.X), group.Average(p => p.P.Y));
        double error = Math.Max(5, group.Max(p => Distance(p.P, center)) + 3);
        if (fix == null) return new(center.X, center.Y, null, group.Length, error);
        if (Distance(center, new(fix.X, fix.Y)) > error + fix.ErrorMeters) return null;
        double weight = Math.Pow(fix.ErrorMeters, 2) / (Math.Pow(fix.ErrorMeters, 2) + error * error);
        return fix with { X = fix.X + weight * (center.X - fix.X), Y = fix.Y + weight * (center.Y - fix.Y),
            ErrorMeters = Math.Min(error, fix.ErrorMeters) };
    }

    // Competition includes bosses. Never assign a competing boss to a special spawn.
    public TargetEstimate? Bind(string kind, IReadOnlyList<Sighting> observations, TargetEstimate? fix)
    {
        if (observations.Count < 2 && fix == null) return null;
        var fused = Fuse(kind, observations, fix);
        if (fix != null && fused == null) return null;
        fix = fused;
        var candidates = new List<(PatrolSite Site, double Cost)>();
        foreach (var s in Sites)
        {
            if ((kind == "egg") != (s.Kind == "egg")) continue;
            double cost = 0;
            if (fix != null)
            {
                double delta = double.Hypot(fix.X - s.X, fix.Y - s.Y) / Units;
                if (delta > Math.Min(18, fix.ErrorMeters + 6)) continue;
                cost = Math.Pow(delta / Math.Max(3, fix.ErrorMeters * .5), 2);
            }
            int count = 0;
            foreach (var a in observations)
            {
                double dx = (s.X - a.X) / Units, dy = (s.Y - a.Y) / Units;
                double range = double.Hypot(dx, dy);
                if (range is < 40 or > 195 || dx * Math.Sin(a.Angle) + dy * Math.Cos(a.Angle) <= 0) continue;
                double residual = dx * Math.Cos(a.Angle) - dy * Math.Sin(a.Angle);
                double score = Math.Pow(residual / double.Hypot(kind == "egg" ? 3 : 6, range * .04363), 2);
                if (a.Distance is int distance)
                {
                    double error = a.Z is double z ? Math.Abs(double.Hypot(range, z - s.Z) - distance)
                        : Math.Max(0, range - distance);
                    if (error > Math.Max(12, distance * .15)) { cost = double.PositiveInfinity; break; }
                    score += Math.Pow(error / Math.Max(5, distance * .06), 2);
                }
                cost += Math.Min(16, score);
                count++;
            }
            if (count == observations.Count && cost <= 4 * Math.Max(1, count)) candidates.Add((s, cost));
        }
        var top = candidates.OrderBy(c => c.Cost).Take(2).ToArray();
        if (top.Length == 0)
        {
            if (fix == null) return null;
            // A slant distance is always an upper bound on horizontal distance.
            if (observations.Any(o => o.Distance is int d &&
                double.Hypot(fix.X - o.X, fix.Y - o.Y) / Units > d + Math.Max(3, d * .05) + fix.ErrorMeters))
                return null;
            return fix;
        }
        if (top[0].Site.Kind.StartsWith("boss_", StringComparison.Ordinal) ||
            top.Length > 1 && top[1].Cost - top[0].Cost < 6) return null;
        var best = top[0].Site;
        if (fix == null && !observations.Any(a => a.Distance.HasValue && a.Z.HasValue))
        {
            // A fixed nest can be identified before the unrestricted intersection is well conditioned.
            // Require separate viewpoints, real parallax and no plausible competing nest.
            if (kind != "egg" || observations.Count < 3 || top.Length != 1 ||
                top[0].Cost > 2.25 * observations.Count || !observations.Any(a => observations.Any(b =>
                    double.Hypot(a.X - b.X, a.Y - b.Y) >= 10 * Units &&
                    Math.Abs(Math.Sin(a.Angle - b.Angle)) >= Math.Sin(5 * Math.PI / 180) &&
                    observations.Any(c => double.Hypot(c.X - a.X, c.Y - a.Y) >= 3 * Units &&
                        double.Hypot(c.X - b.X, c.Y - b.Y) >= 3 * Units)))) return null;
            foreach (var a in observations)
            {
                double dx = best.X - a.X, dy = best.Y - a.Y;
                if (Math.Abs(dx * Math.Cos(a.Angle) - dy * Math.Sin(a.Angle)) >
                    double.Hypot(dx, dy) * Math.Sin(6 * Math.PI / 180)) return null;
            }
        }
        return new(best.X, best.Y, best.Id, observations.Count, fix?.ErrorMeters ?? 12);
    }
}

public sealed record Sighting(double X, double Y, double Angle, int? Distance, double? Z);
