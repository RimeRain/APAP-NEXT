using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void SpatialRoutes(Waypoint origin, Waypoint air)
    {
        var atlas = new AtlasInfo();
        var absolute = air with { Vertical = new(2, Z: 0) };
        var relative = air with { X = 5, Vertical = new(3, AboveGround: 10) };
        var route = new Route("xyz", "xyz", atlas.Id, atlas.Version, 1,
            [origin, absolute, relative], Flight: true, SpatialVersion: 1);
        Route RoundTrip(Route r) => JsonSerializer.Deserialize<Route>(
            JsonSerializer.Serialize(r, JsonFile.Options), JsonFile.Options)!.Checked(atlas);
        var saved = RoundTrip(route);
        var configured = RoundTrip(route with { Defaults = new(30, 5, 4),
            Points = [origin, absolute with { DwellSeconds = 2.5 }] });
        Check(configured.Defaults == new FlightDefaults(30, 5, 4) && configured.Points[1].DwellSeconds == 2.5 &&
            configured.Points[1].Vertical == absolute.Vertical, "new-point defaults do not rewrite existing targets");
        var shiny = RoundTrip(route with { Purpose = RoutePurpose.FarmShiny });
        Check(shiny.Points.SequenceEqual(saved.Points) && shiny.PreviewOnly &&
            shiny.CombatStop(shiny.Points[1]) && !saved.CombatStop(saved.Points[1]) &&
            !shiny.CombatStop(origin) && !shiny.CombatStop(air with { Kind = WaypointKind.Pass }),
            "patrol and shiny share coordinates; only shiny stops are combat points");
        Check(shiny.ArrivalRadius(1) == saved.ArrivalRadius(1) &&
            (shiny with { SpatialVersion = null }).ArrivalRadius(1) == 6.5,
            "XYZ shares radius, legacy shiny keeps its measured transit tolerance");
        Check(saved.PreviewOnly && saved.Points[1].Vertical?.Absolute(null) == 0,
            "XYZ cannot enter a timed controller; absolute zero needs no grid");
        var target = saved.Points[2].Vertical!;
        Check(target.Absolute(null) == null && target.Absolute(-5) == 5 && target.Tolerance == 3,
            "relative target requires terrain, preserving tolerance");
        var legacy = RoundTrip(route with { SpatialVersion = null, Points = [origin, air with { AltitudeSeconds = -2, Altitude = 100 }] });
        Check(!legacy.PreviewOnly && legacy.Points[1] is { AltitudeSeconds: -2, Altitude: 100, Vertical: null },
            "legacy time and recorded height retain independent meanings");
        foreach (var invalid in new Route[] {
            configured with { Purpose = RoutePurpose.FarmShiny }, route with { Defaults = new(30, 0, 4) },
            route with { Points = [origin, relative with { Kind = WaypointKind.Pass, DwellSeconds = 5 }] },
            route with { Points = [origin, relative with { DwellSeconds = 601 }] },
            route with { SpatialVersion = 2 }, route with { SpatialVersion = null },
            route with { Points = [origin] }, route with { Points = [origin, air] },
            route with { Points = [origin, absolute with { AltitudeSeconds = 1 }] },
            route with { Points = [origin, relative with { Altitude = 20 }] },
            route with { Points = [origin, air with { Vertical = new(1, 10, 20) }] },
            route with { Points = [origin, air with { Vertical = new(0, 10) }] },
            route with { Points = [origin, air with { Vertical = new(1, AboveGround: -1) }] },
            route with { Points = [origin, air with { Vertical = new(1, double.NaN) }] } })
        {
            bool rejected = false;
            try { invalid.Checked(atlas); }
            catch (DataError e) when (e.Key is "route.verticalTarget" or "route.spatialVersion" or "route.dwell") { rejected = true; }
            Check(rejected, "reject incomplete, mixed or unsupported spatial schema");
        }
    }
}
