using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed partial class ChestRoutePlanner
{
    private PlannedChestSegment? BuildCaveSegment(
        ChestMapPlanConfig config, CaveChainConfig cave, AtlasInfo atlas, NavMeshPack? navMesh,
        List<ResolvedTeleport> teleports, List<ResolvedBossZone> bossZones, Func<string, bool> pending)
    {
        int last = Array.FindLastIndex(cave.Steps, s => pending(s.ChestId));
        if (last < 0) return null;

        WorldPoint World(double[] xy) => ChestCoordinateTransform.MapUnitsToWorld(atlas, xy[0], xy[1]);
        var entry = World(cave.EntryMapXY);
        double ground = cave.EntryElevationMeters ??
            (navMesh?.TryGroundHeight(atlas, entry, out float g) == true && float.IsFinite(g)
                ? g : throw new DataError("dailyChests.invalidCatalog"));
        double currentZ = ground + cave.TouchdownResetLiftMeters;
        var reset = new CaveTouchdownResetSpec(cave.TouchdownResetHoldMs,
            (int)Math.Round(ComputeCaveAltitudeSeconds(cave.TouchdownResetLiftMeters) * 1000), currentZ);

        // Only the outdoor approach uses the terrain and boss-zone ceiling.
        var tp = teleports.MinBy(t => EstimateLeg3DCost(atlas, navMesh, t.Position, t.GroundAltitudeMeters,
            entry, currentZ, bossZones).TimeSeconds)!;
        var leg = EstimateLeg3DCost(atlas, navMesh, tp.Position,
            tp.GroundAltitudeMeters + _options.TakeoffInitialLiftMeters, entry, currentZ, bossZones);
        List<Waypoint> points =
        [
            new(tp.Position.X, tp.Position.Y, Kind: WaypointKind.Takeoff, Radius: _options.TakeoffWaypointRadiusMeters,
                Travel: Travel.Ground, Teleport: tp.Position, AltitudeSeconds: ComputeAltitudeSeconds(leg.ClimbMeters),
                AltitudeMode: AltitudeMode.Stop),
            new(entry.X, entry.Y, Kind: WaypointKind.Stop, Radius: _options.ViewpointWaypointRadiusMeters,
                Travel: Travel.Air, AltitudeSeconds: ComputeAltitudeSeconds(-leg.DescendMeters), AltitudeMode: AltitudeMode.Stop)
        ];
        var resets = new Dictionary<int, CaveTouchdownResetSpec> { [points.Count - 1] = reset };
        var checkpoints = new Dictionary<int, ChestCheckpointSpec>();
        var overrides = BuildOverrideMap(config);
        var catalog = config.Chests.ToDictionary(c => c.Id, StringComparer.Ordinal);

        for (int i = 0; i <= last; i++)
        {
            var step = cave.Steps[i];
            foreach (var xy in step.BeforeTransitMapXY ?? [])
            {
                var transit = World(xy);
                points.Add(new(transit.X, transit.Y, Kind: WaypointKind.Pass, Radius: _options.TransitWaypointRadiusMeters,
                    Travel: Travel.Air, AltitudeSeconds: 0, AltitudeMode: AltitudeMode.Stop));
            }

            // A completed viewpoint still carries its altitude change and protects the next turn.
            var chest = catalog[step.ChestId];
            var vp = World(step.ViewpointMapXY);
            double targetZ = chest.HeightY + step.ViewpointAltitudeAboveChestMeters;
            bool stop = pending(step.ChestId);
            int index = points.Count;
            points.Add(new(vp.X, vp.Y, Kind: stop ? WaypointKind.Stop : WaypointKind.Pass,
                Radius: _options.ViewpointWaypointRadiusMeters, Travel: Travel.Air,
                AltitudeSeconds: ComputeCaveAltitudeSeconds(targetZ - currentZ), AltitudeMode: AltitudeMode.Stop));
            currentZ = targetZ;
            if (!stop) continue;

            var pos = ChestCoordinateTransform.MapUnitsToWorld(atlas, chest.MapUnitX, chest.MapUnitY);
            overrides.TryGetValue(chest.Id, out var ov);
            checkpoints[index] = new ChestCheckpointSpec(index, $"{cave.Id}-vp-{chest.SourceId}",
                chest.Id, chest.SourceId, atlas.Id, new(pos.X, pos.Y, chest.HeightY), vp,
                step.ViewpointAltitudeAboveChestMeters, _options.ApproachRadiusMeters, _options.MaxStaySeconds,
                ov?.ForceApproach ?? false, i == last ? ChestExitPolicy.SegmentEndTeleport : ChestExitPolicy.InPlaceTakeoff,
                ov?.IsReviewFlagged ?? false, ov?.ReviewReason ?? "");
        }

        var route = new Route(cave.Id, cave.Id, atlas.Id, atlas.Version, 1, [.. points], Flight: true).Checked(atlas);
        return new PlannedChestSegment(cave.Id, route, checkpoints, resets);
    }

    // Preserve short calibrated motions inside the cave, including the lift from the entry floor.
    private double ComputeCaveAltitudeSeconds(double deltaMeters)
    {
        if (Math.Abs(deltaMeters) < 0.05) return 0;
        bool up = deltaMeters > 0;
        double rate = up ? _options.AscendMetersPerSecond : _options.DescendMetersPerSecond;
        double dead = up ? _options.AscendDeadSeconds : _options.DescendDeadSeconds;
        double raw = Math.Abs(deltaMeters) / rate;
        double total = Math.CopySign(Math.Clamp(dead + raw, 0, _options.MaxAltitudeCommandSeconds), deltaMeters);
        return Math.Round(total, 2);
    }
}
