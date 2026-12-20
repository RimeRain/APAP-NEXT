using Apap.Core;

namespace Apap.Games.AzurPromilia;

// At the file boundary only. The source has already passed the legacy schema checks.
internal static class FlightMigration
{
    public static Route Upgrade(Route route, AtlasInfo atlas, TerrainGrid? terrain)
    {
        if (!route.Flight || route.SpatialVersion != null || route.PreviewOnly) return route;
        if (route.MapVersion != atlas.Version || route.MapId != atlas.Id) throw new DataError("route.version");
        if (terrain == null) throw new DataError("route.flightTerrain");
        double Ground(WorldPoint point) => terrain.Elevation(point) ?? throw new DataError("route.flightTerrain");
        var points = route.Points;
        var heights = new double[points.Length];
        bool shiny = route.Purpose == RoutePurpose.FarmShiny;
        // The surface relief over this known cave is its roof, not the flight corridor.
        bool cave = !shiny && atlas.Id == "felis" && points.Length == 4 &&
            points[0].Position.DistanceTo(new(424.9224, 1479.1536)) < .1 &&
            points[^1].Position.DistanceTo(new(438.5296, 1561.2557)) < .1;
        double level = Ground(points[0].Position) + FlightHeight.GroundRise;
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            double floor = Ground(p.Position);
            if (shiny)
            {
                heights[i] = Math.Max(floor, p.Altitude ?? floor) + 6;
                continue;
            }
            // Moving holds start on departure, so their change belongs to the next point.
            double delta = FlightSpeed.NominalDistance(p.AltitudeSeconds, p.AltitudeMode);
            bool moving = p.AltitudeMode == AltitudeMode.Smooth && i + 1 < points.Length;
            double target = moving ? level : level + delta;
            heights[i] = cave ? target : Math.Max(target, floor + 6);
            level += delta;
        }

        // Raise only the higher endpoint; clearance adjustments must not accumulate downstream.
        for (int i = 1; !cave && i < points.Length; i++)
        {
            var a = points[i - 1].Position;
            var b = points[i].Position;
            int higher = heights[i - 1] > heights[i] ? i - 1 : i;
            double peak = terrain.Peak(a, b) ?? throw new DataError("route.flightTerrain");
            heights[higher] = Math.Max(heights[higher], peak + 6);
        }
        var converted = points.Select((p, i) => p with
        {
            Altitude = null, AltitudeSeconds = 0, AltitudeMode = AltitudeMode.Stop,
            Vertical = new(1, Z: Math.Round(heights[i], 2)), Radius = shiny && i > 0 ? 6.5 : p.Radius
        }).ToArray();
        return (route with { Points = converted, SpatialVersion = 1 }).Checked(atlas);
    }
}
