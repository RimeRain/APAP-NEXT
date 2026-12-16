using System.Text.Json;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

// Explicit coordinate spaces to prevent mixing top-left pixels, centered map pixels, game-world meters, and atlas meters.
public readonly record struct AtlasPixel(double X, double Y);
public readonly record struct CenteredMapPixel(double X, double Y);
public readonly record struct GameWorldPoint(double X, double Z);

public static class MapIdCatalog
{
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim().ToLowerInvariant() switch
        {
            "sprout-valley" or "sprout_valley" => "sprout-valley",
            "felis" => "felis",
            _ => null
        };
    }

    public static bool IsSupported(string? id) => Normalize(id) is not null;

    public static string? ToLegacyId(string? id) => Normalize(id) switch
    {
        "sprout-valley" => "sprout_valley",
        "felis" => "felis",
        _ => null
    };
}

public sealed record TeleportAnchor(
    int MarkId,
    string Name,
    string Kind,
    int MarkType,
    bool CrossMap,
    int TargetCityId,
    CenteredMapPixel CenteredPixel,
    WorldPoint Position,
    double? AltitudeMeters,
    WorldPoint? LandingPosition = null,
    double? LandingYawDeg = null);

public sealed record MapScaleContract(
    string MapId,
    string Version,
    int CityId,
    int AreaId,
    int WidthPx,
    int HeightPx,
    double OffsetWorldX,
    double OffsetWorldZ,
    double SceneWidthMeters,
    double SceneHeightMeters,
    double PxPerMeterX,
    double PxPerMeterZ,
    double NorthAngleDeg,
    TeleportAnchor[] Teleports)
{
    public double MetersPerPixelX => 1.0 / PxPerMeterX;
    public double MetersPerPixelZ => 1.0 / PxPerMeterZ;

    public IEnumerable<TeleportAnchor> SameMapTeleports =>
        Teleports.Where(static t => !t.CrossMap);

    public double? FindLandingHeading(WorldPoint? teleportAnchor, WorldPoint? landingPosition = null,
        double maxDistanceMeters = 12.0)
    {
        if (teleportAnchor is null && landingPosition is null) return null;
        double bestDist = maxDistanceMeters;
        double? bestYaw = null;
        foreach (var tp in SameMapTeleports)
        {
            if (tp.LandingYawDeg is not { } yaw) continue;
            double d = double.PositiveInfinity;
            if (teleportAnchor is { } a) d = Math.Min(d, a.DistanceTo(tp.Position));
            if (landingPosition is { } l) d = Math.Min(d, l.DistanceTo(tp.LandingPosition ?? tp.Position));
            if (d <= bestDist)
            {
                bestDist = d;
                bestYaw = yaw;
            }
        }
        return bestYaw;
    }

    public AtlasPixel ToAtlasPixel(CenteredMapPixel centered) =>
        new(centered.X + WidthPx * 0.5, HeightPx * 0.5 - centered.Y);

    public CenteredMapPixel ToCenteredPixel(AtlasPixel pixel) =>
        new(pixel.X - WidthPx * 0.5, HeightPx * 0.5 - pixel.Y);

    public WorldPoint ToWorldPoint(AtlasPixel pixel) =>
        new(pixel.X / PxPerMeterX, pixel.Y / PxPerMeterZ);

    public AtlasPixel ToAtlasPixel(WorldPoint position) =>
        new(position.X * PxPerMeterX, position.Y * PxPerMeterZ);

    public WorldPoint ToWorldPoint(CenteredMapPixel centered) =>
        ToWorldPoint(ToAtlasPixel(centered));

    public CenteredMapPixel ToCenteredPixel(WorldPoint position) =>
        ToCenteredPixel(ToAtlasPixel(position));

    public GameWorldPoint ToGameWorld(CenteredMapPixel centered) =>
        new(centered.X / PxPerMeterX + OffsetWorldX, centered.Y / PxPerMeterZ + OffsetWorldZ);

    public CenteredMapPixel ToCenteredPixel(GameWorldPoint gameWorld) =>
        new((gameWorld.X - OffsetWorldX) * PxPerMeterX, (gameWorld.Z - OffsetWorldZ) * PxPerMeterZ);

    public GameWorldPoint ToGameWorld(WorldPoint position) =>
        ToGameWorld(ToCenteredPixel(position));

    public WorldPoint ToWorldPoint(GameWorldPoint gameWorld) =>
        ToWorldPoint(ToCenteredPixel(gameWorld));

    public bool ContainsPixel(AtlasPixel pixel) =>
        double.IsFinite(pixel.X) && double.IsFinite(pixel.Y) &&
        pixel.X >= 0 && pixel.Y >= 0 && pixel.X <= WidthPx && pixel.Y <= HeightPx;

    public bool MatchesAtlas(AtlasInfo atlas, double scaleTolerance = 1e-4)
    {
        if (atlas == null) return false;
        if (MapIdCatalog.Normalize(atlas.Id) != MapId) return false;
        if (!string.IsNullOrWhiteSpace(Version) && atlas.Version != Version) return false;
        if (atlas.Width != WidthPx || atlas.Height != HeightPx) return false;
        return Math.Abs(atlas.MetersPerPixel - MetersPerPixelX) <= scaleTolerance &&
               Math.Abs(atlas.MetersPerPixel - MetersPerPixelZ) <= scaleTolerance;
    }

    public static bool TryParseV91Json(
        string json,
        string expectedMapId,
        string expectedVersion,
        out MapScaleContract? contract,
        out string? error)
    {
        contract = null;
        error = null;
        var canonical = MapIdCatalog.Normalize(expectedMapId);
        var legacy = MapIdCatalog.ToLegacyId(expectedMapId);
        if (canonical is null || legacy is null)
        {
            error = "map.unsupported";
            return false;
        }
        if (string.IsNullOrWhiteSpace(expectedVersion))
        {
            error = "map.versionMissing";
            return false;
        }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            error = "map.invalidJson";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("maps", out var maps) ||
                maps.ValueKind != JsonValueKind.Object)
            {
                error = "map.missingMapsRoot";
                return false;
            }

            if (!TryGetMapNode(maps, legacy, canonical, out var node))
            {
                error = "map.entryMissing";
                return false;
            }

            if (!TryReadPair(node, "map_size_px", out double wPx, out double hPx) ||
                wPx is <= 0 or > 32768 || hPx is <= 0 or > 32768)
            {
                error = "map.invalidDimensions";
                return false;
            }

            if (!TryReadDouble(node, "px_per_meter_x", out double pxX) || pxX <= 0 ||
                !TryReadDouble(node, "px_per_meter_z", out double pxZ) || pxZ <= 0)
            {
                error = "map.invalidScale";
                return false;
            }

            if (!TryReadPair(node, "map_offset_world", out double ox, out double oz))
            {
                error = "map.invalidOffset";
                return false;
            }

            if (!TryReadPair(node, "scene_size_m", out double sceneW, out double sceneH) ||
                sceneW <= 0 || sceneH <= 0)
            {
                error = "map.invalidSceneSize";
                return false;
            }

            int widthPx = (int)Math.Round(wPx);
            int heightPx = (int)Math.Round(hPx);
            if (Math.Abs(widthPx - wPx) > 1e-6 || Math.Abs(heightPx - hPx) > 1e-6)
            {
                error = "map.nonIntegerDimensions";
                return false;
            }

            int cityId = ReadInt(node, "city_id");
            int areaId = ReadInt(node, "area_id");
            double north = TryReadDouble(node, "north_angle_deg", out double deg) ? deg : 0;

            var draft = new MapScaleContract(
                canonical, expectedVersion.Trim(), cityId, areaId,
                widthPx, heightPx, ox, oz, sceneW, sceneH, pxX, pxZ, north, []);

            List<TeleportAnchor> anchors = [];
            if (node.TryGetProperty("teleports", out var tpArray))
            {
                if (tpArray.ValueKind != JsonValueKind.Array)
                {
                    error = "map.invalidTeleports";
                    return false;
                }
                foreach (var item in tpArray.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (!TryReadDouble(item, "icon_map_x", out double mx) ||
                        !TryReadDouble(item, "icon_map_y", out double my))
                    {
                        error = "map.invalidTeleportCoord";
                        return false;
                    }
                    var centered = new CenteredMapPixel(mx, my);
                    var pixel = draft.ToAtlasPixel(centered);
                    if (!draft.ContainsPixel(pixel))
                    {
                        error = "map.teleportOutOfBounds";
                        return false;
                    }
                    bool crossMap = item.TryGetProperty("cross_map", out var cm) &&
                                    cm.ValueKind == JsonValueKind.True;
                    int targetCity = ReadInt(item, "target_city_id");
                    if (targetCity > 0 && cityId > 0 && targetCity != cityId) crossMap = true;
                    double? alt = TryReadDouble(item, "icon_world_y_alt", out double altVal) ? altVal : null;
                    WorldPoint? landingPos = null;
                    if (TryReadDouble(item, "landing_map_x", out double lx) &&
                        TryReadDouble(item, "landing_map_y", out double ly))
                    {
                        var lpx = draft.ToAtlasPixel(new CenteredMapPixel(lx, ly));
                        if (draft.ContainsPixel(lpx)) landingPos = draft.ToWorldPoint(lpx);
                    }
                    double? landingYaw = TryReadDouble(item, "landing_yaw_deg", out double rawYaw)
                        ? ((rawYaw + north) % 360.0 + 360.0) % 360.0
                        : null;
                    anchors.Add(new TeleportAnchor(
                        ReadInt(item, "mark_id"),
                        ReadString(item, "name"),
                        ReadString(item, "kind"),
                        ReadInt(item, "mark_type"),
                        crossMap,
                        targetCity,
                        centered,
                        draft.ToWorldPoint(pixel),
                        alt,
                        landingPos,
                        landingYaw));
                }
            }

            contract = draft with { Teleports = [.. anchors] };
            return true;
        }
    }

    private static bool TryGetMapNode(JsonElement maps, string legacy, string canonical, out JsonElement node)
    {
        if (maps.TryGetProperty(legacy, out node) && node.ValueKind == JsonValueKind.Object) return true;
        if (maps.TryGetProperty(canonical, out node) && node.ValueKind == JsonValueKind.Object) return true;
        node = default;
        return false;
    }

    private static bool TryReadDouble(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number) return false;
        if (!prop.TryGetDouble(out value)) return false;
        return double.IsFinite(value);
    }

    private static bool TryReadPair(JsonElement obj, string name, out double a, out double b)
    {
        a = b = 0;
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 2)
            return false;
        var e0 = arr[0];
        var e1 = arr[1];
        if (e0.ValueKind != JsonValueKind.Number || e1.ValueKind != JsonValueKind.Number) return false;
        return e0.TryGetDouble(out a) && e1.TryGetDouble(out b) && double.IsFinite(a) && double.IsFinite(b);
    }

    private static int ReadInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v)
            ? v : 0;

    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? (prop.GetString() ?? "").Trim() : "";

    public static bool AllowsPackFile(string type, string file) =>
        type == "map" && file is "nav2d.json" or "nav2d.png"
            or "map_scale_and_tp.json" or "elevation.json" or "z_cal_pins.json";

    public static (Pixel Start, Pixel End) MapPan(PixelRect safe, Pixel target, int retry = 0)
    {
        // Keep both ends well inside the viewport, even for a multi-screen journey.
        var center = safe.Center;
        int dx = Math.Clamp(center.X - target.X, -safe.Width * 2 / 3, safe.Width * 2 / 3);
        int dy = Math.Clamp(center.Y - target.Y, -safe.Height * 2 / 3, safe.Height * 2 / 3);
        var from = new Pixel(center.X - dx / 2, center.Y - dy / 2);
        // A quest pin can eat a drag. Retry on an adjacent strip without changing the vector.
        int offset = retry switch { 1 => -1, 2 => 1, _ => 0 };
        int x = offset * (safe.Width - Math.Abs(dx)) / 4;
        int y = offset * (safe.Height - Math.Abs(dy)) / 4;
        from = new Pixel(from.X + x, from.Y + y);
        return (from, new(from.X + dx, from.Y + dy));
    }
}
