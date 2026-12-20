using System.Text.Json.Serialization;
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

/// <summary>Exactly one height reference. Tolerance is the half-width in metres.</summary>
public sealed record VerticalTarget(double Tolerance, double? Z = null, double? AboveGround = null)
{
    internal bool Valid => (Z.HasValue != AboveGround.HasValue) && double.IsFinite(Tolerance) && Tolerance > 0 &&
        (Z is null or >= -2000 and <= 5000) && (AboveGround is null or >= 0 and <= 5000);

    public double? Absolute(double? groundZ) => Valid && (Z ?? (groundZ + AboveGround)) is double z &&
        double.IsFinite(z) ? z : null;
}

public sealed record FarmStation(int Seconds, int Soft, int Hard, string Mode = "auto",
    WorldPoint[]? Inner = null, WorldPoint[]? Outer = null, WorldPoint[]? Sweep = null, int Laps = 1,
    int BossCampKills = 5, double BossRespawnS = 60, int BossDailyLimit = 5)
{
    public WorldPoint? ResolveBoss(WorldPoint center, IEnumerable<WorldPoint> sites)
    {
        if (Mode == "normal") return null;
        double limit = Mode == "boss" ? Math.Max(80, Soft + 35) : Math.Max(35, Soft + 15);
        WorldPoint? nearest = null;
        foreach (var site in sites)
        {
            double distance = center.DistanceTo(site);
            if (distance > limit || nearest.HasValue && distance == limit) continue;
            nearest = site;
            limit = distance;
        }
        return nearest;
    }

    public static bool Outside(WorldPoint[]? vertices, int radius, WorldPoint center, WorldPoint position) =>
        vertices is { Length: >= 3 } ? !Geometry.Inside(position, vertices) :
        radius > 0 && center.DistanceTo(position) > radius;

    public bool AtBoss(WorldPoint center, WorldPoint position, WorldPoint boss, WorldPoint[] sites) =>
        !Outside(Outer, Hard, center, position) && ResolveBoss(position, sites) == boss;

    public void Check(AtlasInfo atlas, WorldPoint center)
    {
        if (BossCampKills is < 1 or > 20 || BossDailyLimit is < 0 or > 50 ||
            !double.IsFinite(BossRespawnS) || BossRespawnS is < 5 or > 600)
            throw new DataError("farm.badCamp");
        if (Mode is not ("auto" or "normal" or "boss") || Laps is < 1 or > 20 ||
            Sweep is { Length: < 2 or > 128 }) throw new DataError("farm.badZone");
        foreach (var path in new[] { Inner, Outer })
            if (path != null && (path.Length is < 3 or > 128 || !path.All(atlas.Contains) ||
                !Geometry.Inside(center, path))) throw new DataError("farm.badZone");
        foreach (var p in Sweep ?? [])
            if (!atlas.Contains(p) || Outside(Outer, Hard, center, p) || Outside(Inner, Soft, center, p))
                throw new DataError("farm.badZone");
    }
}

/// <summary>
/// Height is an estimate of the floor for layered ground routes. Altitude is different: the world
/// height a point was recorded at, kept only for tasks that climb and descend by the difference
/// between points. The editor does not estimate it and the patrol ignores it.
/// At a calibration stop, Vertical is the arrival target before touchdown. The next leg starts with takeoff.
/// </summary>
public sealed record Waypoint(double X, double Y, WaypointKind Kind = WaypointKind.Stop,
    double Radius = 3, int Layer = 0, Travel Travel = Travel.Ground, string Interaction = "",
    WorldPoint? Teleport = null, double? Height = null, double AltitudeSeconds = 0,
    AltitudeMode AltitudeMode = AltitudeMode.Stop, string? BossName = null, string? BossLocale = null,
    double? Altitude = null, FarmStation? Station = null, VerticalTarget? Vertical = null, double? DwellSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CalibrateGround = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool StationaryAltitude = false)
{
    [JsonIgnore]
    public WorldPoint Position => new(X, Y);
}

public sealed record FarmPreset(bool Smart, string[]? Axis, int Delay, int DeathRetryCount, int Rounds);

public sealed record FlightDefaults(double AboveGround, double Radius, double Tolerance);

public sealed record Route(
    string Id, string Name, string MapId, string MapVersion, int Revision, Waypoint[] Points,
    WorldPoint[][]? Fences = null, WorldPoint[][]? Roads = null, bool Loop = false, string? BaseHash = null,
    bool Flight = false, bool PreviewOnly = false, string Purpose = RoutePurpose.Patrol, FarmPreset? FarmOptions = null,
    string? SourceId = null, int? SpatialVersion = null, FlightDefaults? Defaults = null)
{
    /// <summary>
    /// What the line was before it was stored here: the identifier it has where it was made. It does not
    /// change with the file name, so two copies of one line, a personal one and a shipped one, share it
    /// even after one of them was corrected. A line made in the editor has none.
    /// </summary>
    public string Identity => SourceId is { Length: > 0 } source ? "id:" + source : "name:" + Name;

    public bool CombatStop(Waypoint point) => Purpose == RoutePurpose.FarmShiny && point.Kind == WaypointKind.Stop;

    // Checked XYZ files carry a compatibility flag for older, timed-only clients.
    public bool IsPreviewOnly(bool enableSpatialFlight) => PreviewReason(enableSpatialFlight) != null;

    public string? PreviewReason(bool enableSpatialFlight, Func<(string Version, TerrainGrid? Terrain)>? terrain = null)
    {
        if (SpatialVersion == null) return PreviewOnly ? "route.previewOnly" : null;
        if (!enableSpatialFlight) return "route.flightDisabled";
        if (SpatialVersion != 1 || Points.Length < 2) return "route.spatialVersion";
        if (Points[0].Teleport == null) return "route.flightOrigin";
        if (Points.Any(point => point.CalibrateGround)) return "route.flightCalibration";
        if (terrain == null) return null;
        var map = terrain();
        if (MapVersion != map.Version) return "route.version";
        return HasFlightTerrain(map.Terrain) ? null : "route.flightTerrain";
    }

    public bool HasFlightTerrain(TerrainGrid? terrain) => terrain != null && Points.All(point =>
        point.Vertical?.AboveGround == null || terrain.Elevation(point.Position) != null);

    // Older shiny lines used a fixed transit radius regardless of the stored editor radius.
    public double ArrivalRadius(int index) => SpatialVersion == null && Purpose == RoutePurpose.FarmShiny && index > 0
        ? 6.5 : Points[index].Radius;

    /// <summary>
    /// What a line holds, without the three fields that only tell which copy it is: its id, its revision
    /// and the hash of the file it was edited from. Two lines with one key hold the same points.
    /// </summary>
    public string ContentKey()
    {
        Route content = this with { Id = "", BaseHash = null, Revision = 0, SourceId = null };
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(content, JsonFile.Options)));
    }

    // Existing imported boss names predate language tags and were calibrated on the Simplified Chinese client.
    [System.Text.Json.Serialization.JsonIgnore]
    public string ClientLocale => Points.FirstOrDefault() is { BossName: { Length: > 0 } } first
        ? first.BossLocale ?? "zh-CN" : "common";

    public WorldPoint? HealingPin(WorldPoint? here)
    {
        if (Points.FirstOrDefault() is not { Teleport: { } start } first) return null;
        if (string.IsNullOrWhiteSpace(first.BossName)) return start;
        return Points.Where(p => string.IsNullOrWhiteSpace(p.BossName) && p.Teleport.HasValue && p.Teleport != start)
            .OrderBy(p => p.Teleport!.Value.DistanceTo(here ?? first.Position))
            .Select(p => p.Teleport).FirstOrDefault();
    }

    public static bool GroundLeg(Waypoint? from, Waypoint to, int layer) =>
        to.Layer == layer && to.Travel == Travel.Ground && to.Kind is not (WaypointKind.Takeoff or WaypointKind.Land)
        && (from == null || from.Layer == layer && from.Kind != WaypointKind.Takeoff && from.Travel == Travel.Ground);

    // A supervised flight starts at a measured origin. Timed vertical inputs must be explicit.
    public static bool LevelFlightLeg(Waypoint? from, Waypoint to, int layer) =>
        to.Layer == layer && to.Height is null &&
        (to.Kind == WaypointKind.Takeoff && to.Travel == Travel.Ground && from is null ||
         to.Kind is WaypointKind.Pass or WaypointKind.Stop && to.Travel == Travel.Air && to.Teleport is null &&
         from != null && from.Layer == layer && (from.Kind == WaypointKind.Takeoff || from.Travel == Travel.Air));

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
        // A line of an unknown purpose, or a farm line that is not flown, is run by no task.
        if (!RoutePurpose.Known(Purpose) || Purpose == RoutePurpose.FarmShiny && !Flight) throw new DataError("route.purpose");
        if (Points == null || (!editing && Points.Length == 0) || Points.Length > 4096)
            throw new DataError("route.pointCount");
        if (SpatialVersion != null && (SpatialVersion != 1 || !Flight || !editing && Points.Length < 2))
            throw new DataError("route.spatialVersion");
        if (Defaults is { } d && (SpatialVersion == null || !(d.Radius is >= .5 and <= 60) ||
            !new VerticalTarget(d.Tolerance, AboveGround: d.AboveGround).Valid))
            throw new DataError("route.verticalTarget");
        if (!editing && (string.IsNullOrWhiteSpace(Name) || Name.Length > 100))
            throw new DataError("route.name");
        if (FarmOptions is { } preset && (preset.Axis != null && !BattleSequence.Valid(preset.Axis) ||
            preset.Delay is < 180 or > 5000 || preset.DeathRetryCount is < 0 or > 2 || preset.Rounds is < 1 or > 999))
            throw new DataError("convert.axis");
        int planned = Points.Length;
        var points = new Waypoint[Points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var point = Points[i];
            if (point == null || !atlas.Contains(point.Position) ||
                (point.Teleport is { } anchor && !atlas.Contains(anchor)))
                throw new DataError("route.bounds");
            if (point.DwellSeconds is { } dwell && (SpatialVersion == null || Purpose != RoutePurpose.Patrol ||
                point.Kind != WaypointKind.Stop || i == 0 || !(dwell is >= 0 and <= 600)))
                throw new DataError("route.dwell");
            if (point.StationaryAltitude && (SpatialVersion == null || Purpose != RoutePurpose.Patrol || i == 0))
                throw new DataError("route.verticalTarget");
            if (point.CalibrateGround && (SpatialVersion == null || i == 0 ||
                point.Kind != WaypointKind.Stop || point.Travel != Travel.Air))
                throw new DataError("route.calibrateGround");
            if (SpatialVersion == null ? point.Vertical != null :
                point.Altitude != null || point.AltitudeSeconds != 0 || point.AltitudeMode != AltitudeMode.Stop ||
                point.Height != null || point.Vertical is { Valid: false } ||
                (!editing && i > 0 && point.Vertical == null) || !(point.Radius is >= .5 and <= 60))
                throw new DataError("route.verticalTarget");
            if (point.Station is { } area)
            {
                area.Check(atlas, point.Position);
                if (area.Sweep != null) planned += (area.Sweep.Length + 1) * area.Laps;
                if (planned > 4096) throw new DataError("farm.badZone");
            }
            if (point.Station is { } site &&
                (point.Kind != WaypointKind.Stop || point.Travel != Travel.Ground || site.Seconds is < 1 or > 600
                || site.Soft is < 0 or > 500 || site.Hard is < 0 or > 500 || site.Hard > 0 && site.Soft >= site.Hard))
                throw new DataError("farm.zoneError");
            if (!double.IsFinite(point.AltitudeSeconds) || Math.Abs(point.AltitudeSeconds) > 30 ||
                (point.AltitudeSeconds != 0 && !Flight)) throw new DataError("route.flight");
            if (point.Altitude is { } altitude && (!double.IsFinite(altitude) || altitude < -2000 || altitude > 5000))
                throw new DataError("route.altitude");
            if (!editing && Flight && (Loop || !LevelFlightLeg(i > 0 ? points[i-1] : null, point, Points[0].Layer)))
                throw new DataError("route.flight");
            points[i] = point with
            {
                Radius = Math.Clamp(point.Radius, .5, 60),
                Interaction = (point.Interaction ?? "").Trim(),
                BossName = i == 0 && point.Travel == Travel.Ground && point.Teleport.HasValue
                    ? point.BossName?.Trim() : null,
                Layer = Math.Clamp(point.Layer, -128, 128)
            };
        }
        var fences = Lines(Fences, 3, atlas, editing);
        var roads = Lines(Roads, 2, atlas, editing);
        // Persist previewOnly as well: timed controllers must never interpret XYZ as level flight.
        return this with { Points = points, Fences = fences, Roads = roads, Name = Name?.Trim() ?? "",
            PreviewOnly = PreviewOnly || SpatialVersion != null };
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

/// <summary>
/// What a stored line is for. An ordinary line states no purpose: it runs with the patrol and with the
/// farm task, which sets its stations on it. A line of the farm batch states its own purpose and runs
/// with that task only. Lines of different purposes are kept apart everywhere: each page lists its own.
/// <see cref="Accepts"/> is the single gate.
/// </summary>
public static class RoutePurpose
{
    public const string Patrol = "patrol", FarmShiny = "farm_shiny";

    public static bool Known(string? purpose) => purpose is Patrol or FarmShiny;

    /// <summary>Whether the task named by its plugin identifier may run this line.</summary>
    public static bool Accepts(Route route, string plugin) => plugin switch
    {
        Patrol => route.Purpose == Patrol,
        "farm" => route.Purpose == Patrol && route.SpatialVersion == null,
        FarmShiny => route.Purpose == FarmShiny,
        _ => false,
    };
}

/// <summary>
/// What a line contains, without the two fields that only identify the copy: its id and its revision.
/// Two lines with the same key are the same line.
/// </summary>
public sealed record RouteSummary(string Id, string Name, int Revision, RouteSource Source,
    int PointCount, string MapVersion, string MapId, bool Flight, bool PreviewOnly, bool ManualStart,
    string Purpose = RoutePurpose.Patrol, int? SpatialVersion = null, string? PreviewReason = null);
public sealed record Leg(int From, int To, WorldPoint[] Path, bool Gap, int Layer, Travel Travel);
public sealed record RoutePlan(Leg[] Legs, double Distance);
