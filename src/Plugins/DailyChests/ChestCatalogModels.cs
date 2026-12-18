using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed record ChestCatalogEntry(
    string Id,
    int SourceId,
    string MapId,
    double WorldX,
    double HeightY,
    double WorldZ,
    double MapUnitX,
    double MapUnitY);

public sealed record TeleportAnchorConfig(
    string Name,
    double MapUnitX,
    double MapUnitY,
    double? ElevationMeters = null);

public sealed record ChestWaypointOverride(
    string ChestId,
    double[]? ViewpointOverrideMapXY = null,
    double? ViewpointAltitudeAboveChestMeters = null,
    bool ForceApproach = false,
    ChestExitPolicy? ExitPolicy = null,
    double[][]? BeforeTransitMapXY = null,
    bool IsReviewFlagged = false,
    string ReviewReason = "");

public sealed record ChestMapPlanConfig(
    string MapId,
    string DisplayName,
    TeleportAnchorConfig[] Teleports,
    ChestCatalogEntry[] Chests,
    string[]? MustEndSegmentChestIds = null,
    ChestWaypointOverride[]? Overrides = null);

public sealed record ChestPlannerOptions(
    double ViewpointLeadMeters = 6.0,
    double DefaultViewpointAltitudeAboveChestMeters = 4.0,
    double SafeObstacleClearanceMeters = 4.5,
    double HorizontalCruiseMetersPerSecond = 12.5,
    double AscendMetersPerSecond = 8.57,
    double DescendMetersPerSecond = 8.57,
    double TeleportOverheadSeconds = 10.5,
    double ClimbTimePenaltyMultiplier = 1.25,
    double DescendTimePenaltyMultiplier = 1.15,
    int MaxChestsPerSegment = 8,
    double MaxSegmentFlightMeters = 1200.0,
    double MaxDirectLegMeters = 380.0,
    double MinAltitudeCommandSeconds = 0.25,
    double MaxAltitudeCommandSeconds = 28.0,
    double TakeoffWaypointRadiusMeters = 8.0,
    double ViewpointWaypointRadiusMeters = 3.5,
    double TransitWaypointRadiusMeters = 6.0,
    double ApproachRadiusMeters = 2.5,
    double MaxStaySeconds = 45.0,
    double SampleStepMeters = 2.0)
{
    public void Validate()
    {
        if (!double.IsFinite(ViewpointLeadMeters) || ViewpointLeadMeters is < 1.0 or > 25.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DefaultViewpointAltitudeAboveChestMeters) || DefaultViewpointAltitudeAboveChestMeters is < 0.0 or > 10.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(SafeObstacleClearanceMeters) || SafeObstacleClearanceMeters is < 0.5 or > 30.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(HorizontalCruiseMetersPerSecond) || HorizontalCruiseMetersPerSecond <= 1.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(AscendMetersPerSecond) || AscendMetersPerSecond <= 0.5)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DescendMetersPerSecond) || DescendMetersPerSecond <= 0.5)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(TeleportOverheadSeconds) || TeleportOverheadSeconds is < 0.0 or > 60.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(ClimbTimePenaltyMultiplier) || ClimbTimePenaltyMultiplier is < 0.5 or > 5.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DescendTimePenaltyMultiplier) || DescendTimePenaltyMultiplier is < 0.5 or > 5.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (MaxChestsPerSegment is < 1 or > 32)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MaxSegmentFlightMeters) || MaxSegmentFlightMeters <= 10.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MaxDirectLegMeters) || MaxDirectLegMeters <= 10.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MinAltitudeCommandSeconds) || MinAltitudeCommandSeconds < 0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MaxAltitudeCommandSeconds) || MaxAltitudeCommandSeconds is <= 0 or > 30.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(SampleStepMeters) || SampleStepMeters is < 0.5 or > 20.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
    }
}

public static class ChestCoordinateTransform
{
    public static string NormalizeMapId(string mapId) => (mapId ?? "").Trim().ToLowerInvariant() switch
    {
        "sprout_valley" or "sprout-valley" => "sprout-valley",
        "felis" => "felis",
        var other => other
    };

    /// <summary>
    /// Converts AutoPilot map-unit offset (mx, my) into APAP-NEXT top-left WorldPoint meters using dynamic AtlasInfo.
    /// </summary>
    public static WorldPoint MapUnitsToWorld(AtlasInfo atlas, double mapUnitX, double mapUnitY)
    {
        if (atlas.Width <= 0 || atlas.Height <= 0 || atlas.MetersPerPixel <= 0)
            throw new DataError("dailyChests.invalidAtlas");
        return new(
            (atlas.Width / 2.0 + mapUnitX) * atlas.MetersPerPixel,
            (atlas.Height / 2.0 - mapUnitY) * atlas.MetersPerPixel);
    }

    public static ChestCatalogEntry[] ParseChestsJson(string json, string? filterMapId = null)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new DataError("dailyChests.invalidCatalog");
        string? normalizedFilter = string.IsNullOrWhiteSpace(filterMapId) ? null : NormalizeMapId(filterMapId);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("points", out var pointsEl) || pointsEl.ValueKind != JsonValueKind.Array)
            throw new DataError("dailyChests.invalidCatalog");

        List<ChestCatalogEntry> list = [];
        foreach (var item in pointsEl.EnumerateArray())
        {
            string id = item.GetProperty("id").GetString() ?? "";
            int sourceId = item.GetProperty("source_id").GetInt32();
            string rawMap = item.GetProperty("map_id").GetString() ?? "";
            string normMap = NormalizeMapId(rawMap);
            if (normalizedFilter != null && normMap != normalizedFilter) continue;

            var xyz = item.GetProperty("xyz");
            var apXy = item.GetProperty("ap_xy");
            if (xyz.GetArrayLength() < 3 || apXy.GetArrayLength() < 2)
                throw new DataError("dailyChests.invalidCatalog");

            list.Add(new ChestCatalogEntry(
                id,
                sourceId,
                normMap,
                xyz[0].GetDouble(),
                xyz[1].GetDouble(),
                xyz[2].GetDouble(),
                apXy[0].GetDouble(),
                apXy[1].GetDouble()));
        }
        return [.. list];
    }

    public static TeleportAnchorConfig[] ParseTeleportsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new DataError("dailyChests.invalidTeleports");
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("teleports", out var tps) || tps.ValueKind != JsonValueKind.Array)
            throw new DataError("dailyChests.invalidTeleports");

        List<TeleportAnchorConfig> list = [];
        int index = 0;
        foreach (var item in tps.EnumerateArray())
        {
            index++;
            double x = item.GetProperty("x").GetDouble();
            double y = item.GetProperty("y").GetDouble();
            list.Add(new TeleportAnchorConfig($"tp-{index:D2}", x, y));
        }
        return [.. list];
    }

    public static (ChestMapPlanConfig Config, ChestPlannerOptions Options) ParseMapPlanConfigJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new DataError("dailyChests.invalidCatalog");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string mapId = NormalizeMapId(root.GetProperty("map_id").GetString() ?? "");
        if (string.IsNullOrWhiteSpace(mapId)) throw new DataError("dailyChests.invalidCatalog");
        string displayName = root.TryGetProperty("display_name", out var dn) ? (dn.GetString() ?? mapId) : mapId;

        var options = new ChestPlannerOptions();
        if (root.TryGetProperty("planner_defaults", out var pd) && pd.ValueKind == JsonValueKind.Object)
        {
            options = options with
            {
                ViewpointLeadMeters = pd.TryGetProperty("viewpoint_lead_meters", out var v1) ? v1.GetDouble() : options.ViewpointLeadMeters,
                DefaultViewpointAltitudeAboveChestMeters = pd.TryGetProperty("default_viewpoint_altitude_above_chest_meters", out var v2) ? v2.GetDouble() : options.DefaultViewpointAltitudeAboveChestMeters,
                SafeObstacleClearanceMeters = pd.TryGetProperty("safe_obstacle_clearance_meters", out var v3) ? v3.GetDouble() : options.SafeObstacleClearanceMeters,
                HorizontalCruiseMetersPerSecond = pd.TryGetProperty("horizontal_cruise_meters_per_second", out var v3b) ? v3b.GetDouble() : options.HorizontalCruiseMetersPerSecond,
                AscendMetersPerSecond = pd.TryGetProperty("ascend_meters_per_second", out var v4) ? v4.GetDouble() : options.AscendMetersPerSecond,
                DescendMetersPerSecond = pd.TryGetProperty("descend_meters_per_second", out var v5) ? v5.GetDouble() : options.DescendMetersPerSecond,
                TeleportOverheadSeconds = pd.TryGetProperty("teleport_overhead_seconds", out var v5b) ? v5b.GetDouble() : options.TeleportOverheadSeconds,
                ClimbTimePenaltyMultiplier = pd.TryGetProperty("climb_time_penalty_multiplier", out var v5c) ? v5c.GetDouble() : options.ClimbTimePenaltyMultiplier,
                DescendTimePenaltyMultiplier = pd.TryGetProperty("descend_time_penalty_multiplier", out var v5d) ? v5d.GetDouble() : options.DescendTimePenaltyMultiplier,
                MaxChestsPerSegment = pd.TryGetProperty("max_chests_per_segment", out var v6) ? v6.GetInt32() : options.MaxChestsPerSegment,
                MaxSegmentFlightMeters = pd.TryGetProperty("max_segment_flight_meters", out var v7) ? v7.GetDouble() : options.MaxSegmentFlightMeters,
                MaxDirectLegMeters = pd.TryGetProperty("max_direct_leg_meters", out var v8) ? v8.GetDouble() : options.MaxDirectLegMeters,
            };
            options.Validate();
        }

        List<TeleportAnchorConfig> teleports = [];
        foreach (var tp in root.GetProperty("teleports").EnumerateArray())
        {
            string name = tp.GetProperty("name").GetString() ?? $"tp-{teleports.Count + 1:D2}";
            double mx = tp.GetProperty("map_unit_x").GetDouble();
            double my = tp.GetProperty("map_unit_y").GetDouble();
            double? elev = tp.TryGetProperty("elevation_meters", out var ev) && ev.ValueKind == JsonValueKind.Number ? ev.GetDouble() : null;
            teleports.Add(new TeleportAnchorConfig(name, mx, my, elev));
        }

        List<ChestCatalogEntry> chests = [];
        foreach (var ch in root.GetProperty("chests").EnumerateArray())
        {
            chests.Add(new ChestCatalogEntry(
                ch.GetProperty("id").GetString() ?? "",
                ch.GetProperty("source_id").GetInt32(),
                NormalizeMapId(ch.TryGetProperty("map_id", out var cm) ? (cm.GetString() ?? mapId) : mapId),
                ch.GetProperty("world_x").GetDouble(),
                ch.GetProperty("height_y").GetDouble(),
                ch.GetProperty("world_z").GetDouble(),
                ch.GetProperty("map_unit_x").GetDouble(),
                ch.GetProperty("map_unit_y").GetDouble()));
        }

        List<string> mustEnd = [];
        if (root.TryGetProperty("must_end_segment_chest_ids", out var me) && me.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in me.EnumerateArray())
            {
                string s = item.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(s)) mustEnd.Add(s);
            }
        }

        List<ChestWaypointOverride> overrides = [];
        if (root.TryGetProperty("overrides", out var ovs) && ovs.ValueKind == JsonValueKind.Array)
        {
            foreach (var ov in ovs.EnumerateArray())
            {
                string cid = ov.GetProperty("chest_id").GetString() ?? "";
                double[]? vp = null;
                if (ov.TryGetProperty("viewpoint_override_map_xy", out var vpEl) && vpEl.ValueKind == JsonValueKind.Array && vpEl.GetArrayLength() >= 2)
                    vp = [vpEl[0].GetDouble(), vpEl[1].GetDouble()];
                double? alt = ov.TryGetProperty("viewpoint_altitude_above_chest_meters", out var altEl) && altEl.ValueKind == JsonValueKind.Number ? altEl.GetDouble() : null;
                bool force = ov.TryGetProperty("force_approach", out var fEl) && fEl.ValueKind == JsonValueKind.True;
                ChestExitPolicy? exitPolicy = null;
                if (ov.TryGetProperty("exit_policy", out var epEl) && epEl.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<ChestExitPolicy>(epEl.GetString(), ignoreCase: true, out var parsedPolicy))
                    exitPolicy = parsedPolicy;

                List<double[]> transits = [];
                if (ov.TryGetProperty("before_transit_map_xy", out var btEl) && btEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var pt in btEl.EnumerateArray())
                    {
                        if (pt.ValueKind == JsonValueKind.Array && pt.GetArrayLength() >= 2)
                            transits.Add([pt[0].GetDouble(), pt[1].GetDouble()]);
                    }
                }
                bool flagged = ov.TryGetProperty("is_review_flagged", out var flEl) && flEl.ValueKind == JsonValueKind.True;
                string reason = ov.TryGetProperty("review_reason", out var rrEl) ? (rrEl.GetString() ?? "") : "";
                overrides.Add(new ChestWaypointOverride(cid, vp, alt, force, exitPolicy, [.. transits], flagged, reason));
            }
        }

        var cfg = new ChestMapPlanConfig(mapId, displayName, [.. teleports], [.. chests], [.. mustEnd], [.. overrides]);
        return (cfg, options);
    }
}
