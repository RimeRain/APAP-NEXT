using APAPNext.Core.Storage;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia.Perception;

public sealed record IconObservation(Discovery Hit, double ScreenX, double ScreenY)
{
    public double? Bearing { get; init; }
    internal Point Pixel { get; init; }
    internal bool StrongPurple { get; init; }
    internal float Confidence { get; init; }
    internal byte[]? Patch { get; init; }
}

// Match each previous track at most once per frame. Observer-only coordinates do not
// identify an object, so match those using normalized screen coordinates instead.
public sealed class DiscoveryTracker(double units = 0, IReadOnlyList<EggSite>? sites = null, PatrolMap? catalog = null)
{
    private sealed record Sample(double X, double Y, double Angle, Task<int?>? Range, double? Height, long At);
    private sealed record Track(IconObservation Item, long Time, bool Reported, TargetBearings? Rays, Discovery? Published, List<Sample> Samples);
    private readonly List<Track> tracks = [];
    // Reuse an unresolved egg track only if independent views point at one and the same nest.
    private string? UniqueNest(string map, double x, double y, double angle)
    {
        if (catalog?.MapId != map) return null;
        string? found = null;
        double sin = Math.Sin(angle), cos = Math.Cos(angle);
        foreach (var s in catalog.Sites)
        {
            if (s.Kind != "egg") continue;
            double dx = (s.X - x) / units, dy = (s.Y - y) / units, range = double.Hypot(dx, dy);
            if (range is < 40 or > 195 || dx * sin + dy * cos <= 0 ||
                Math.Abs(dx * cos - dy * sin) > range * Math.Sin(6 * Math.PI / 180)) continue;
            if (found != null) return null;
            found = s.Id;
        }
        return found;
    }

    // Never join two simultaneous rim icons.
    private Track? Reacquire(IconObservation item, long ms)
    {
        if (item.Bearing is not double angle || units <= 0) return null;
        var h = item.Hit;
        var nest = h.Kind == "egg" ? UniqueNest(h.MapId, h.X, h.Y, angle) : null;
        var matches = tracks.Where(t => t.Item.Hit.MapId == h.MapId && t.Item.Hit.Kind == h.Kind &&
            t.Item.Hit.Source == h.Source && ms - t.Time is > 1000 and <= 30000 &&
            (t.Published?.Estimate is { } e ? (e.Site != null || e.ErrorMeters <= 12) && Matches(e)
                : nest != null && t.Reported && ms - t.Time <= 12000 && t.Samples.Count >= 2 &&
                    t.Samples.TakeLast(2).All(s => UniqueNest(h.MapId, s.X, s.Y, s.Angle) == nest))).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;

        bool Matches(TargetEstimate e)
        {
            double x = (e.X - h.X) / units, y = (e.Y - h.Y) / units;
            double along = x * Math.Sin(angle) + y * Math.Cos(angle);
            return along is >= 40 and <= 195 &&
                Math.Abs(x * Math.Cos(angle) - y * Math.Sin(angle)) <= Math.Max(4, along * .06);
        }
    }
    private long last = -1, usedHeight = -1;
    private (long Start, long End, double Z)? HeightReading;
    public (long Start, long End, double Z)? TakeHeightReading()
    {
        var reading = HeightReading;
        HeightReading = null;
        return reading;
    }

    public Discovery[] Update(IEnumerable<IconObservation> items, long ms, Mat? image = null, bool reliable = false, Func<IconObservation, Task<int?>?>? range = null, double? altitude = null)
    {
        if (ms <= last) return [];
        last = ms;
        HeightReading = null;
        tracks.RemoveAll(t => ms - t.Time > (t.Published?.Estimate != null && t.Rays != null ? 30000 :
            t.Reported && t.Item.Hit.Kind == "egg" && t.Samples.Count >= 2 ? 12000 : 2500));
        List<Discovery> fresh = [];
        var detections = items.ToArray();
        // Independent models can corroborate a fleeting icon. Publish only the minimap
        // evidence immediately; a world marker alone still needs temporal confirmation.
        var specials = detections.Where(d => d.Hit.Kind == "special_kibo").ToArray();
        var paired = reliable && specials.Length == 2 && specials.All(d => d.StrongPurple) &&
            specials[0].Hit.MapId == specials[1].Hit.MapId && specials.Count(d => d.Hit.Source == "world_observer") == 1
            ? specials.Single(d => d.Hit.Source != "world_observer") : null;
        // Score the whole frame before updating any track. A weak first match must not
        // steal the only good partner from a later detection.
        var pairs = new List<(int Item, int Track, double Cost)>();
        for (int j = 0; j < detections.Length; j++)
        {
            var item = detections[j];
            var hit = item.Hit;
            bool projected = hit.Source == "minimap_estimate";
            for (int i = 0; i < tracks.Count; i++)
            {
                var old = tracks[i];
                var prior = old.Item.Hit;
                if (hit.Source == "rim_observer" && ms - old.Time > 1000) continue;
                if (prior.Kind != hit.Kind || prior.MapId != hit.MapId || prior.Source != hit.Source) continue;
                double distance = projected ? double.Hypot(hit.X - prior.X, hit.Y - prior.Y)
                    : double.Hypot(item.ScreenX - old.Item.ScreenX, item.ScreenY - old.Item.ScreenY);
                if (distance >= (projected ? 12 : 36)) continue;
                if (hit.Source == "rim_observer" && reliable && units > 0 && item.Bearing is double angle &&
                    old.Published?.Estimate is { } point)
                {
                    double x = (point.X - hit.X) / units, y = (point.Y - hit.Y) / units;
                    double residual = Math.Abs(x * Math.Cos(angle) - y * Math.Sin(angle));
                    if (x * Math.Sin(angle) + y * Math.Cos(angle) <= 0 ||
                        residual > Math.Max(8, point.ErrorMeters + .07 * double.Hypot(x, y))) continue;
                    distance += residual;
                }
                pairs.Add((j, i, distance));
            }
        }
        var matches = new Track?[detections.Length];
        var taken = new HashSet<int>();
        var options = new int[detections.Length];
        foreach (var p in pairs) options[p.Item]++;
        foreach (var p in pairs.OrderBy(p => options[p.Item]).ThenBy(p => p.Cost))
            if (matches[p.Item] == null && taken.Add(p.Track)) matches[p.Item] = tracks[p.Track];
        for (int j = 0; j < detections.Length; j++)
        {
            var item = detections[j];
            var hit = item.Hit;
            bool projected = hit.Source == "minimap_estimate";
            int best = matches[j] is { } match ? tracks.FindIndex(t => ReferenceEquals(t, match)) : -1;
            IconObservation Capture()
            {
                if (image == null || item.Patch == null) return item;
                return item with { Hit = IconScanner.WithEvidence(hit, image, item.Pixel, item.Confidence, item.Patch), Patch = null };
            }
            bool edge = hit.Kind is "egg" or "special_kibo" && hit.Source == "rim_observer" && units > 0;
            bool continuous = best >= 0 && ms - tracks[best].Time <= 1000;
            var seed = edge && reliable && !continuous && detections.Count(d => d.Hit.Kind == hit.Kind &&
                d.Hit.Source == hit.Source) == 1 ? Reacquire(item, ms) : null;
            // Keep the new screenshot and review independent even when continuing the geometry.
            if (seed != null) tracks.Remove(seed);
            var rays = edge ? (continuous ? tracks[best].Rays : seed?.Rays) ?? new TargetBearings(units, hit.Kind == "egg" && catalog?.MapId != hit.MapId ? sites ?? [] : []) : null;
            List<Sample> samples = continuous ? tracks[best].Samples : seed?.Samples ?? [];
            TargetEstimate? estimate = null;
            var inherited = seed?.Published?.Estimate ?? (continuous ? tracks[best].Item.Hit.Estimate : null);
            if (reliable)
            {
                if (rays != null && item.Bearing is double bearing)
                {
                    estimate = rays.Add(hit.X, hit.Y, bearing);
                    if (estimate == null && inherited != null && samples.Any(s =>
                        double.Hypot(s.X - hit.X, s.Y - hit.Y) < 3 * units)) estimate = inherited;
                    if (catalog != null && catalog.MapId == hit.MapId)
                    {
                        var same = detections.Where(d => d.Hit.Kind == hit.Kind).ToArray();
                        var world = same.Length == 2 ? same.FirstOrDefault(d => d.Hit.Source == "world_observer") : null;
                        if (samples.All(s => double.Hypot(s.X - hit.X, s.Y - hit.Y) >= 3 * units))
                        {
                            if (samples.Count >= 48) samples.RemoveAt(0);
                            samples.Add(new(hit.X, hit.Y, bearing, world == null ? null : range?.Invoke(world), altitude, ms));
                        }
                        else if (world != null && range != null)
                        {
                            // A buoy may appear after the rim icon. Retry OCR on a fresh pair at the
                            // same viewpoint, replacing the complete sample rather than mixing frames.
                            int near = samples.FindIndex(s => double.Hypot(s.X - hit.X, s.Y - hit.Y) < 3 * units);
                            var old = samples[near];
                            if ((old.Range == null || old.Range is { IsCompletedSuccessfully: true, Result: null }) &&
                                ms - old.At >= 300 && range(world) is { } retry)
                                samples[near] = new(hit.X, hit.Y, bearing, retry, altitude, ms);
                        }
                        var evidence = samples.Select(s => new Sighting(s.X, s.Y, s.Angle,
                            s.Range is { IsCompletedSuccessfully: true } ? s.Range.Result : null, s.Height)).ToArray();
                        if (hit.Kind == "egg" && estimate is { Site: null } geometry && HeightReading == null)
                        {
                            var indices = Enumerable.Range(0, samples.Count).Where(i => samples[i].At > usedHeight &&
                                ms - samples[i].At < 4000 && evidence[i].Distance.HasValue).OrderBy(i => samples[i].At).TakeLast(3).ToArray();
                            if (indices.Length == 3 &&
                                catalog.NestHeight(geometry, indices.Select(i => evidence[i]).ToArray()) is double z)
                            {
                                usedHeight = samples[indices[^1]].At;
                                HeightReading = (samples[indices[0]].At, usedHeight, z);
                            }
                        }
                        if (estimate != null || hit.Kind == "egg" && evidence.Length >= 3 || evidence.Any(s => s.Distance != null))
                            estimate = catalog.Bind(hit.Kind, evidence, estimate);
                    }
                }
                else if (hit.Kind == "egg" && projected && sites != null)
                    estimate = TargetBearings.Match(hit.X, hit.Y, units, sites);
                else if (hit.Kind == "special_kibo" && projected && catalog?.MapId == hit.MapId)
                    estimate = catalog.NearHabitat(hit.X, hit.Y);
            }
            if (best < 0)
            {
                var captured = Capture();
                bool corroborated = ReferenceEquals(item, paired);
                var evidence = captured.Hit with { Estimate = estimate, Confirmed = corroborated };
                if (corroborated) fresh.Add(evidence);
                var stored = corroborated ? evidence with { Encode = null } : evidence;
                tracks.Add(new(captured with { Hit = stored }, ms, corroborated, rays,
                    corroborated ? stored : null, samples));
            }
            else
            {
                var prior = tracks[best];
                bool confirmed = prior.Reported || ms - prior.Time <= 1000;
                var published = prior.Published;
                if (confirmed && !prior.Reported)
                {
                    // Use the screenshot pose for bearings. FrameId identifies confirmation, Evidence.FirstFrame the capture.
                    var source = prior.Item.Hit.Evidence != null ? prior.Item.Hit : hit;
                    published = source with { FrameId = hit.FrameId, Confirmed = true, Estimate = estimate, Encode = null };
                    fresh.Add(published with { Encode = prior.Item.Hit.Encode });
                }
                else if (edge && published != null && estimate != null && (published.Estimate == null ||
                    published.Estimate.Site == null && (estimate.Site != null || samples.Any(s => s.Range is { IsCompletedSuccessfully: true, Result: not null }) &&
                    estimate.ErrorMeters + 2 < published.Estimate.ErrorMeters)))
                {
                    published = published with { Estimate = estimate };
                    fresh.Add(published with { Refinement = true });
                }
                tracks[best] = new(confirmed ? item with { Patch = null, Hit = hit with { Encode = null } } : Capture(),
                    ms, confirmed, rays, published, samples);
            }
        }
        if (tracks.Count > 256) tracks.RemoveRange(0, tracks.Count - 256);
        return fresh.ToArray();
    }
}
