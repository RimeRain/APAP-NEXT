using System.Text.Json;

namespace APAPNext.Games.AzurPromilia;

// Compass degrees, clockwise from north. Inputs are relative horizontal counts.
public sealed record Sensitivity(double Ppd, double[] Samples)
{
    public static Sensitivity Default => new(15, []);
    private static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "APAP-Next", "data", "camera.json");

    public static Sensitivity Load()
    {
        if (!File.Exists(FileName)) return Default;
        var value = JsonSerializer.Deserialize<Sensitivity>(File.ReadAllText(FileName));
        return value is { Ppd: >= 4 and <= 45, Samples.Length: <= 8 } && value.Samples.All(x => x is >= 4 and <= 45)
            ? value : throw new InvalidDataException("Invalid camera.json");
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var temp = FileName + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, FileName, true);
        }
        finally { File.Delete(temp); }
    }

    public Sensitivity? Learn(double counts, double from, double to, bool interrupted) =>
        interrupted ? null : Update(counts, from, to, 500);

    public Sensitivity? LearnPair(int counts, double before, double right, double back, bool interrupted)
    {
        if (interrupted || Math.Abs(CameraCourse.Delta(back, before)) > 6 || counts / Ppd is < 45 or > 60) return null;
        // A verified return leg allows a 55° probe even on low-count devices.
        double minimum = Math.Min(500, 45 * Ppd);
        return Update(counts, before, right, minimum)?.Update(-counts, right, back, minimum);
    }

    private Sensitivity? Update(double counts, double from, double to, double minimum)
    {
        double expected = counts / Ppd;
        if (Math.Abs(counts) < minimum || Math.Abs(expected) is not (>= 40 and <= 300)) return null;
        double actual = CameraCourse.Delta(to, from);
        if (Math.Abs(expected - actual) > 180) actual += expected > actual ? 360 : -360;
        double measured = counts / actual;
        if (Math.Abs(actual) < 40 || measured is not (>= 4 and <= 45) || measured / Ppd is not (>= 0.55 and <= 1.8)) return null;
        var history = Samples.Append(measured).TakeLast(8).ToArray();
        var sorted = history.Order().ToArray();
        double median = (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        return new(Ppd + 0.55 * (median - Ppd), history);
    }
}

public readonly record struct CoursePoint(double Time, double X, double Y, double SigmaMeters, double? Arrow, double ArrowSigma);

public sealed class CameraCourse(double unitsPerMeter, double ppd)
{
    private readonly List<CoursePoint> points = [];
    private double? forwardSince;
    private double lastSync = double.NegativeInfinity;
    private double lastMouse = double.NegativeInfinity;
    private double? origin;
    private long counts;
    public double? Camera => origin is double start ? Wrap(start + counts / ppd) : null;
    public double? Motion { get; private set; }
    public double? StableHeading { get; private set; }
    public static double Wrap(double degrees) => (degrees % 360 + 360) % 360;
    public static double Delta(double a, double b) => Wrap(a - b + 180) - 180;

    public void Reset(bool clearMotion = true)
    {
        if (clearMotion)
        {
            points.Clear();
            Motion = null;
        }
        mouse.Clear();
        forwardSince = origin = StableHeading = null;
        counts = 0;
        lastSync = lastMouse = double.NegativeInfinity;
    }

    public void Mouse(double time, long dx, long travel)
    {
        if (travel == 0) return;
        counts += dx;
        lastMouse = time;
        mouse.Add((time, travel / ppd));
        StableHeading = null;
    }

    private readonly List<(double Time, double Degrees)> mouse = [];

    public void Observe(double time, MinimapFix fix, HeadingVector? arrow, bool forwardOnly, bool calibrating = false)
    {
        if (points.Count > 0 && time <= points[^1].Time) return;
        if (points.Count > 0 && time - points[^1].Time > 0.65) Reset();
        forwardSince = forwardOnly ? forwardSince ?? time : null;
        points.RemoveAll(p => time - p.Time > 0.9);
        mouse.RemoveAll(p => time - p.Time > 0.9);
        // Conservative quality proxies until there is a measured noise model.
        points.Add(new(time, fix.X / unitsPerMeter, fix.Y / unitsPerMeter, fix.Score >= 0.65 ? 1 : 2,
            arrow?.Bearing, arrow == null ? 0 : 3 + 25 * (1 - arrow.Strength)));
        Motion = Direction(points);
        StableHeading = null;
        if (Motion is not double course || forwardSince is not double start || time - start < (calibrating && Camera == null ? .6 : 1.25) ||
            time - lastMouse < 0.15 || mouse.Sum(m => m.Degrees) > 5.5) return;
        if (points.Any(p => p.Arrow.HasValue && p.ArrowSigma is not (> 0 and <= 8.5))) return;
        var arrows = points.Where(p => p.Arrow.HasValue).ToArray();
        // AA pivot fallback: when the arrow is hidden, a sustained measured
        // straight displacement can initialize yaw. Never override a disagreeing arrow.
        if (calibrating && Camera == null && arrows.Length == 0 && time - start >= .85 &&
            points.Count >= 5 && points.All(p => p.SigmaMeters <= 1) && time - lastMouse >= .9 &&
            points.Zip(points.Skip(1)).All(pair => pair.Second.Time - pair.First.Time <= .2))
        {
            var path = points.Where(p => p.Time >= start).ToArray();
            if (path.Length >= 5 && time - path[0].Time >= .55 &&
                double.Hypot(path[^1].X - path[0].X, path[^1].Y - path[0].Y) >= 5 &&
                Direction(path) is double measured)
            {
                StableHeading = origin = measured;
                counts = 0;
                lastSync = time;
                return;
            }
        }
        if (arrows.Length < 5 || arrows[^1].Time - arrows[0].Time < 0.65 || time - arrows[^1].Time > 0.35 ||
            mouse.Where(m => m.Time > arrows[^1].Time).Sum(m => m.Degrees) > 2 ||
            arrows.Zip(arrows.Skip(1)).Any(p => p.Second.Time - p.First.Time > 0.35)) return;
        var heading = Consensus(course, arrows.Select(p => p.Arrow!.Value).ToArray());
        StableHeading = heading;
        if (heading == null || time - lastSync < 1.8) return;
        if (Camera is double predicted && Math.Abs(Delta(heading.Value, predicted)) < Math.Clamp(1.8 * arrows.Max(p => p.ArrowSigma), 6, 9)) return;
        origin = heading;
        counts = 0;
        lastSync = time;
    }

    public static double? Consensus(double course, double[] bearings)
    {
        if (bearings.Length < 5) return null;
        var offsets = bearings.Select(b => Delta(b, course)).ToArray();
        var mean = offsets.Average();
        return offsets.Max() - offsets.Min() <= 12.5 && Math.Abs(mean) <= 15 ? Wrap(course + mean) : null;
    }

    // Metric coordinates, seconds. The newest fix defines the observation time.
    public static double? Direction(IReadOnlyList<CoursePoint> path, double speed = 8.7)
    {
        if (path.Count < 3) return null;
        var a = path[0];
        double dt = path[^1].Time - a.Time, dx = path[^1].X - a.X, dy = path[^1].Y - a.Y;
        double distance = double.Hypot(dx, dy), sigma = path.Max(p => p.SigmaMeters);
        if (dt is not (>= 0.5 and <= 0.900001) || sigma is not (> 0 and <= 3.5) ||
            !(distance >= Math.Max(4.5, 3.5 * sigma) && distance / dt >= 0.35 * speed && distance / dt <= 1.8 * speed)) return null;
        for (int i = 1; i < path.Count; i++)
        {
            var p = path[i - 1];
            var q = path[i];
            double gap = q.Time - p.Time, x = q.X - p.X, y = q.Y - p.Y;
            double noise = double.Hypot(p.SigmaMeters, q.SigmaMeters);
            if (gap is not (> 0 and <= 0.65) || !double.IsFinite(x + y + noise) ||
                double.Hypot(x, y) > 1.8 * speed * gap + 2.5 * noise || x * dx + y * dy < -noise * distance ||
                Math.Abs((q.X - a.X) * dy - (q.Y - a.Y) * dx) > Math.Max(2, 2.5 * sigma) * distance) return null;
        }
        return Wrap(Math.Atan2(dx, dy) * 180 / Math.PI);
    }
}
