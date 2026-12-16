using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record AtlasInfo(
    string Id = "sprout-valley", string Version = "1", int Width = 8192, int Height = 8192,
    double MetersPerPixel = 0.256348, bool HasImage = false, string Revision = "0")
{
    public bool Contains(WorldPoint p) =>
        p.X >= 0 && p.Y >= 0 && p.X < Width * MetersPerPixel && p.Y < Height * MetersPerPixel;
}

public enum WaypointKind { Stop, Pass, Interact, Takeoff, Land }
public enum Travel { Ground, Air }
public enum AltitudeMode { Stop, Smooth }
public enum RouteSource { Local, Builtin, Workshop }

public sealed record Waypoint(double X, double Y, WaypointKind Kind = WaypointKind.Stop,
    double Radius = 3, int Layer = 0, Travel Travel = Travel.Ground, string Interaction = "",
    WorldPoint? Teleport = null, double? Height = null, double AltitudeSeconds = 0,
    AltitudeMode AltitudeMode = AltitudeMode.Stop, string? BossName = null, string? BossLocale = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldPoint Position => new(X, Y);
}

public sealed record Route(
    string Id, string Name, string MapId, string MapVersion, int Revision, Waypoint[] Points,
    WorldPoint[][]? Fences = null, WorldPoint[][]? Roads = null, bool Loop = false, string? BaseHash = null,
    bool Flight = false, bool PreviewOnly = false)
{
    // Existing imported boss names predate language tags and were calibrated on the Simplified Chinese client.
    [System.Text.Json.Serialization.JsonIgnore]
    public string ClientLocale => Points.FirstOrDefault() is { BossName: { Length: > 0 } } first
        ? first.BossLocale ?? "zh-CN" : "common";

    public static bool GroundLeg(Waypoint? from, Waypoint to, int layer) =>
        to.Layer == layer && to.Travel == Travel.Ground && to.Kind is not (WaypointKind.Takeoff or WaypointKind.Land)
        && (from == null || from.Layer == layer && from.Kind != WaypointKind.Takeoff &&
            (from.Travel == Travel.Ground || from.Kind == WaypointKind.Land));

    // A supervised flight starts at a measured origin or a ground/land transition. Timed vertical inputs must be explicit.
    public static bool LevelFlightLeg(Waypoint? from, Waypoint to, int layer) =>
        to.Layer == layer && to.Height is null &&
        (to.Kind == WaypointKind.Takeoff && to.Travel == Travel.Ground &&
            (from is null || from.Layer == layer && from.Kind != WaypointKind.Takeoff &&
                (from.Travel == Travel.Ground || from.Kind == WaypointKind.Land)) ||
         to.Kind is WaypointKind.Pass or WaypointKind.Stop or WaypointKind.Land &&
            to.Travel == Travel.Air && to.Teleport is null &&
            from != null && from.Layer == layer &&
            (from.Kind == WaypointKind.Takeoff || (from.Travel == Travel.Air && from.Kind != WaypointKind.Land)));

    public bool CanContinueMoving(int index)
    {
        if (index <= 0 || index >= Points.Length || (index + 1 == Points.Length && !Loop)) return false;
        var here = Points[index];
        var next = Points[(index + 1) % Points.Length];
        if (here.Kind != WaypointKind.Pass || here.Teleport != null || next.Teleport != null ||
            (here.AltitudeSeconds != 0 && here.AltitudeMode == AltitudeMode.Stop) ||
            !(GroundLeg(here, next, Points[0].Layer) ||
              Flight && LevelFlightLeg(here, next, Points[0].Layer))) return false;
        var incoming = Geometry.Bearing(Points[index - 1].Position, here.Position);
        var outgoing = Geometry.Bearing(here.Position, next.Position);
        return Math.Abs(Geometry.Turn(incoming, outgoing)) <= 32;
    }

    public Route Checked(AtlasInfo atlas, bool editing = false)
    {
        if (MapId != atlas.Id || MapVersion != atlas.Version) throw new DataError("route.version");
        if (Points == null || (!editing && Points.Length == 0) || Points.Length > 4096)
            throw new DataError("route.pointCount");
        if (!editing && (string.IsNullOrWhiteSpace(Name) || Name.Length > 100))
            throw new DataError("route.name");
        var points = new Waypoint[Points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var point = Points[i];
            if (point == null || !atlas.Contains(point.Position) ||
                (point.Teleport is { } anchor && !atlas.Contains(anchor)))
                throw new DataError("route.bounds");
            if (!double.IsFinite(point.AltitudeSeconds) || Math.Abs(point.AltitudeSeconds) > 30 ||
                (point.AltitudeSeconds != 0 && !Flight)) throw new DataError("route.flight");
            if (!editing && Flight && (Loop ||
                !(LevelFlightLeg(i > 0 ? points[i - 1] : null, point, Points[0].Layer) ||
                  GroundLeg(i > 0 ? points[i - 1] : null, point, Points[0].Layer))))
                throw new DataError("route.flight");
            points[i] = point with
            {
                Radius = Math.Clamp(point.Radius, .5, 60),
                Interaction = (point.Interaction ?? "").Trim(),
                BossName = i == 0 && point.Kind == WaypointKind.Takeoff && point.Teleport.HasValue
                    ? point.BossName?.Trim() : null,
                Layer = Math.Clamp(point.Layer, -128, 128)
            };
        }
        var fences = Lines(Fences, 3, atlas, editing);
        var roads = Lines(Roads, 2, atlas, editing);
        return this with { Points = points, Fences = fences, Roads = roads, Name = Name?.Trim() ?? "" };
    }

    private static WorldPoint[][] Lines(WorldPoint[][]? lines, int minCount, AtlasInfo atlas, bool editing)
    {
        if (lines == null) return [];
        if (lines.Length > 1024 || lines.Any(line => line == null ||
            (!editing && line.Length < minCount) || line.Any(p => !atlas.Contains(p))) ||
            lines.Sum(line => (long)line.Length) > 30000)
            throw new DataError("route.geometry");
        return lines.Where(line => line.Length >= minCount).ToArray();
    }
}

public sealed record RouteSummary(string Id, string Name, int Revision, RouteSource Source,
    int PointCount, string MapVersion, string MapId, bool Flight, bool PreviewOnly, bool ManualStart);
public sealed record Leg(int From, int To, WorldPoint[] Path, bool Gap, int Layer, Travel Travel);
public sealed record RoutePlan(Leg[] Legs, double Distance);
