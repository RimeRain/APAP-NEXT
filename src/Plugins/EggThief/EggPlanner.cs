using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.EggThief;

public sealed record EggLeg(Route Route, double OriginZ, double Seconds, bool Narrow, bool SideEntry);
public sealed record EggStop(Nest Nest, EggLeg Direct, EggLeg? Connection, EggLeg? Alternate = null)
{
    public EggLeg Preferred => Connection ?? Direct;
}

public static class EggPlanner
{
    private sealed record Approach(double[][] Via, double? Roof, Dictionary<string, double> Legs, bool Level = false);
    private static readonly Dictionary<string, Approach> Baked = Read();

    private static Dictionary<string, Approach> Read()
    {
        using var stream = typeof(EggPlanner).Assembly.GetManifestResourceStream("approaches.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, Approach>>(stream, JsonSerializerOptions.Web)!;
    }

    // Optimize elapsed time, retaining a fully independent teleport route for every stop.
    public static EggStop[] Plan(GameAssets assets, Nest[] requested)
    {
        if (requested.Length == 0) return [];
        var atlas = assets.Atlas;
        if (assets.NavMesh == null) throw new DataError("atlas.required");
        var starts = assets.Teleports.Concat(assets.BossStarts)
            .Where(t => t is { Teleportable: true, Landing: not null, LandingAltitude: not null }).ToArray();
        WorldPoint Project(WorldPoint p) => new(p.X * atlas.MetersPerPixel, p.Y * atlas.MetersPerPixel);
        var pending = new List<EggStop>();
        foreach (var nest in requested.DistinctBy(n => n.Id))
        {
            var data = Baked.GetValueOrDefault(nest.Id);
            var options = starts.Where(t => data?.Legs.ContainsKey(t.Id) == true).ToArray();
            if (options.Length == 0)
                options = [.. starts.OrderBy(t => atlas.DistanceMeters(Project(t.Landing!.Value), nest.At)).Take(4)];
            EggLeg From(KiboSite t) => Leg(assets, nest, Project(t.Landing!.Value), t.LandingAltitude!.Value,
                t.Id, Project(new(t.X, t.Y)), t.Kind == "boss" ? t.Label : null);
            var legs = options.Select(From).OrderBy(l => l.Seconds).ToArray();
            var best = legs.FirstOrDefault() ?? throw new DataError("egg.noStart");
            var alternate = legs.Skip(1).FirstOrDefault(l => l.Route.Points[0].BossName == null);
            pending.Add(new(nest, best, null, alternate));
        }
        var plan = new List<EggStop>();
        while (pending.Count != 0)
        {
            EggStop? next = null;
            foreach (var candidate in pending)
            {
                var option = candidate;
                if (plan.Count > 0 && plan[^1] is { Direct: { SideEntry: false, Narrow: false } } previous &&
                    !candidate.Direct.SideEntry && Baked.GetValueOrDefault(candidate.Nest.Id)?.Legs.ContainsKey(previous.Nest.Id) == true)
                {
                    var leg = Leg(assets, candidate.Nest, previous.Nest.At, previous.Nest.Z, previous.Nest.Id, null, null);
                    if (leg.Seconds < candidate.Direct.Seconds) option = candidate with { Connection = leg };
                }
                if (next == null || option.Preferred.Seconds < next.Preferred.Seconds) next = option;
            }
            plan.Add(next!);
            pending.RemoveAll(p => p.Nest.Id == next!.Nest.Id);
        }
        return [.. plan];
    }

    private static EggLeg Leg(GameAssets assets, Nest nest, WorldPoint start, double originZ, string startId,
        WorldPoint? pin, string? boss)
    {
        var atlas = assets.Atlas;
        var mesh = assets.NavMesh!;
        var data = Baked.GetValueOrDefault(nest.Id);
        var via = data?.Via ?? [];
        bool side = via.Length != 0;
        WorldPoint At(double[] p) => new(p[0] * atlas.MetersPerPixel, p[1] * atlas.MetersPerPixel);
        var exterior = side ? At(via[0]) : nest.At;
        bool narrow = mesh.TryGroundHeight(atlas, nest.At, out float floor) && Math.Abs(floor - nest.Z) > 1.8;
        // A roost on a branch or a small rooftop may have no walkable support on one or more sides.
        int support = 0;
        for (int i = 0; i < 8; i++)
        {
            double angle = i * Math.PI / 4, r = 1.55 * atlas.UnitsPerMeter;
            var near = new WorldPoint(nest.At.X + r * Math.Cos(angle), nest.At.Y + r * Math.Sin(angle));
            if (mesh.WalkHeights(atlas, near).Any(z => Math.Abs(z - nest.Z) < 1.75)) support++;
        }
        narrow |= support < 7;
        double height = Math.Max(originZ + FlightSpeed.GroundRise, nest.Z + 9);
        height = Math.Max(height, data?.Legs.GetValueOrDefault(startId) ?? height);
        if (side) height = Math.Max(height, via[0][2]);
        // Only the outdoor leg may cross over a roof. Keep the surveyed low passage intact.
        if (data?.Level == true) height = via[0][2];
        else
        {
            int count = Math.Max(1, (int)Math.Ceiling(atlas.DistanceMeters(start, exterior)));
            for (int i = 0; i <= count; i++)
            {
                var sample = Geometry.Lerp(start, exterior, (double)i / count);
                if (mesh.TryObstacleHeight(atlas, sample, out float top)) height = Math.Max(height, top + 6);
                if (mesh.TryGroundHeight(atlas, sample, out float ground)) height = Math.Max(height, ground + 7);
            }
        }
        var points = new List<Waypoint>();
        double z = originZ + FlightSpeed.GroundRise, seconds = pin == null ? 4 : 17;
        void Add(WorldPoint p, double target, bool launch = false)
        {
            if (!launch) seconds += atlas.DistanceMeters(points[^1].Position, p) / 12;
            seconds += Math.Abs(FlightSpeed.ReferenceSeconds(target - z)) + .6;
            points.Add(new(p.X, p.Y, launch ? WaypointKind.Takeoff : WaypointKind.Stop,
                Radius: launch ? 8 : side ? 1.8 : 2.7, Travel: launch ? Travel.Ground : Travel.Air,
                Teleport: launch ? pin : null, BossName: launch ? boss : null,
                AltitudeSeconds: FlightSpeed.ReferenceSeconds(target - z))
                { HoldTarget = new(.2, Z: target) });
            z = target;
        }
        Add(start, height, true);
        // Fix XY outside the roof before descending. The two-waypoint ravine is already
        // entered at its surveyed level and has no exterior drop.
        if (side && data?.Level != true) Add(exterior, height);
        foreach (var p in via) Add(At(p), p[2]);
        double hover = nest.Z + (narrow ? 4 : 5);
        if (data?.Roof is double roof) hover = Math.Min(hover, roof - 3);
        // Stop horizontally before any long descent. The activity checks a precise stationary
        // fix here, then hands the second point at the same XY back to the vertical controller.
        Add(nest.At, z);
        Add(nest.At, hover);
        var route = new Route(nest.Id, nest.Name, atlas.Id, atlas.Version, 1, [.. points],
            Flight: true, SpatialVersion: 1) { FlightReference = FlightSpeed.ReferencePanel };
        return new(route.Checked(atlas), originZ, seconds, narrow, side);
    }
}
