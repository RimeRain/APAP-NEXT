using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

/// <summary>
/// 3D obstacle time-cost chest route planner:
/// - Compares true 3D direct flight time (horizontal + obstacle climb/descend penalties) against
///   teleport overhead + best-teleport 3D flight time (flat +100~120m flies direct; tall obstacles trigger teleport).
/// - Defers SegmentEndTeleport chests until the tail of each segment so indoor/one-way spots exit cleanly via teleport.
/// - Anchors viewpoint altitude to chest elevation (chest_y + 3..5m, never ground + 3..5m).
/// </summary>
public sealed class ChestRoutePlanner : IChestRoutePlanner
{
    private readonly Dictionary<string, ChestMapPlanConfig> _maps;
    private readonly ChestPlannerOptions _options;

    public ChestRoutePlanner(IEnumerable<ChestMapPlanConfig> mapConfigs, ChestPlannerOptions? options = null)
    {
        _options = options ?? new ChestPlannerOptions();
        _options.Validate();
        _maps = new Dictionary<string, ChestMapPlanConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var cfg in mapConfigs)
        {
            string key = ChestCoordinateTransform.NormalizeMapId(cfg.MapId);
            _maps[key] = cfg;
        }
    }

    public IReadOnlyList<PlannedChestSegment> BuildSegments(
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        IReadOnlyCollection<string> completedChestIds)
    {
        string key = ChestCoordinateTransform.NormalizeMapId(mapId);
        if (!_maps.TryGetValue(key, out var config))
            throw new DataError("dailyChests.mapNotConfigured");
        if (config.Teleports.Length == 0)
            throw new DataError("dailyChests.noTeleports");

        var completed = new HashSet<string>(completedChestIds, StringComparer.Ordinal);
        var nodes = ResolveActiveNodes(config, atlas, completed);
        if (nodes.Count == 0) return [];

        var teleports = ResolveTeleports(config.Teleports, atlas, navMesh);
        var buckets = BuildCostDrivenSegments(nodes, teleports, atlas, navMesh);

        List<PlannedChestSegment> segments = [];
        int segNo = 0;
        foreach (var bucket in buckets)
        {
            if (bucket.Chests.Count == 0) continue;
            segNo++;
            var ordered = OrderBucketWithTerminalConstraint(bucket.Teleport.Position, bucket.Chests);
            segments.Add(BuildSegmentFromOrderedChests(
                segmentId: $"{key}-seg-{segNo:D2}",
                mapId: atlas.Id,
                atlas: atlas,
                navMesh: navMesh,
                teleport: bucket.Teleport,
                orderedChests: ordered));
        }
        return segments;
    }

    public PlannedChestSegment? BuildRecoverySegment(
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint teleportAnchor,
        IReadOnlyCollection<string> remainingChestIds)
    {
        string key = ChestCoordinateTransform.NormalizeMapId(mapId);
        if (!_maps.TryGetValue(key, out var config)) return null;

        var remainingSet = new HashSet<string>(remainingChestIds, StringComparer.Ordinal);
        if (remainingSet.Count == 0) return null;

        var overrides = BuildOverrideMap(config);
        var mustEnd = new HashSet<string>(config.MustEndSegmentChestIds ?? [], StringComparer.Ordinal);
        List<ResolvedChestNode> candidates = [];
        foreach (var entry in config.Chests)
        {
            if (!remainingSet.Contains(entry.Id)) continue;
            candidates.Add(ResolveNode(entry, atlas, overrides, mustEnd));
        }
        if (candidates.Count == 0) return null;

        var teleports = ResolveTeleports(config.Teleports, atlas, navMesh);
        var recoveryTp = new ResolvedTeleport(
            "tp-recovery",
            teleportAnchor,
            SampleTerrainAltitude(atlas, navMesh, teleportAnchor, candidates[0].ChestPosition.Z));

        var bestTpTime = ComputeBestTeleportCosts(candidates, teleports.Count > 0 ? teleports : [recoveryTp], atlas, navMesh);
        var selected = GrowSegmentFromTeleport(recoveryTp, candidates, bestTpTime, atlas, navMesh);
        if (selected.Count == 0) return null;

        var ordered = OrderBucketWithTerminalConstraint(recoveryTp.Position, selected);
        return BuildSegmentFromOrderedChests(
            segmentId: $"{key}-recovery-{ordered[0].Entry.SourceId}",
            mapId: atlas.Id,
            atlas: atlas,
            navMesh: navMesh,
            teleport: recoveryTp,
            orderedChests: ordered);
    }

    private sealed record ResolvedTeleport(string Name, WorldPoint Position, double GroundAltitudeMeters);

    private sealed record ResolvedChestNode(
        ChestCatalogEntry Entry,
        ChestPoint3D ChestPosition,
        WorldPoint? ViewpointOverride,
        double ViewpointAltitudeAboveChestMeters,
        bool ForceApproach,
        ChestExitPolicy ExitPolicy,
        WorldPoint[] BeforeTransitPoints,
        bool IsReviewFlagged,
        string ReviewReason)
    {
        public double ViewpointAltitude => ChestPosition.Z + ViewpointAltitudeAboveChestMeters;
        public bool IsTerminal => ExitPolicy == ChestExitPolicy.SegmentEndTeleport;
    }

    private sealed class SegmentBucket(ResolvedTeleport teleport)
    {
        public ResolvedTeleport Teleport { get; } = teleport;
        public List<ResolvedChestNode> Chests { get; } = [];
    }

    private readonly record struct LegCost(double TimeSeconds, double HorizontalMeters, double ClimbMeters, double DescendMeters);

    private Dictionary<string, ChestWaypointOverride> BuildOverrideMap(ChestMapPlanConfig config)
    {
        var map = new Dictionary<string, ChestWaypointOverride>(StringComparer.Ordinal);
        foreach (var ov in config.Overrides ?? [])
            map[ov.ChestId] = ov;
        return map;
    }

    private List<ResolvedChestNode> ResolveActiveNodes(
        ChestMapPlanConfig config,
        AtlasInfo atlas,
        HashSet<string> completed)
    {
        var overrides = BuildOverrideMap(config);
        var mustEnd = new HashSet<string>(config.MustEndSegmentChestIds ?? [], StringComparer.Ordinal);
        List<ResolvedChestNode> nodes = [];
        foreach (var entry in config.Chests)
        {
            if (completed.Contains(entry.Id)) continue;
            nodes.Add(ResolveNode(entry, atlas, overrides, mustEnd));
        }
        return nodes;
    }

    private ResolvedChestNode ResolveNode(
        ChestCatalogEntry entry,
        AtlasInfo atlas,
        Dictionary<string, ChestWaypointOverride> overrides,
        HashSet<string> mustEnd)
    {
        var world2d = ChestCoordinateTransform.MapUnitsToWorld(atlas, entry.MapUnitX, entry.MapUnitY);
        var chest3d = new ChestPoint3D(world2d.X, world2d.Y, entry.HeightY);
        overrides.TryGetValue(entry.Id, out var ov);

        WorldPoint? vpOverride = null;
        if (ov?.ViewpointOverrideMapXY is { Length: >= 2 } rawVp)
            vpOverride = ChestCoordinateTransform.MapUnitsToWorld(atlas, rawVp[0], rawVp[1]);

        WorldPoint[] transits = [];
        if (ov?.BeforeTransitMapXY is { Length: > 0 } rawTransits)
        {
            transits = rawTransits
                .Where(p => p is { Length: >= 2 })
                .Select(p => ChestCoordinateTransform.MapUnitsToWorld(atlas, p[0], p[1]))
                .ToArray();
        }

        var exitPolicy = ov?.ExitPolicy ??
            (mustEnd.Contains(entry.Id) ? ChestExitPolicy.SegmentEndTeleport : ChestExitPolicy.InPlaceTakeoff);

        double vpAltOffset = ov?.ViewpointAltitudeAboveChestMeters ?? _options.DefaultViewpointAltitudeAboveChestMeters;
        return new ResolvedChestNode(
            entry,
            chest3d,
            vpOverride,
            vpAltOffset,
            ov?.ForceApproach ?? false,
            exitPolicy,
            transits,
            ov?.IsReviewFlagged ?? false,
            ov?.ReviewReason ?? "");
    }

    private static List<ResolvedTeleport> ResolveTeleports(
        TeleportAnchorConfig[] configs,
        AtlasInfo atlas,
        NavMeshPack? navMesh)
    {
        List<ResolvedTeleport> result = [];
        foreach (var tp in configs)
        {
            var pos = ChestCoordinateTransform.MapUnitsToWorld(atlas, tp.MapUnitX, tp.MapUnitY);
            double alt = tp.ElevationMeters ?? SampleTerrainAltitude(atlas, navMesh, pos, fallbackAltitude: 0.0);
            result.Add(new ResolvedTeleport(tp.Name, pos, alt));
        }
        return result;
    }

    private Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> ComputeBestTeleportCosts(
        List<ResolvedChestNode> nodes,
        List<ResolvedTeleport> teleports,
        AtlasInfo atlas,
        NavMeshPack? navMesh)
    {
        var best = new Dictionary<string, (ResolvedTeleport, double)>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            ResolvedTeleport bestTp = teleports[0];
            double bestSec = double.PositiveInfinity;
            var anchor = NodeAnchor(node);
            foreach (var tp in teleports)
            {
                var leg = EstimateLeg3DCost(atlas, navMesh, tp.Position, tp.GroundAltitudeMeters, anchor, node.ViewpointAltitude);
                if (leg.TimeSeconds < bestSec)
                {
                    bestSec = leg.TimeSeconds;
                    bestTp = tp;
                }
            }
            best[node.Entry.Id] = (bestTp, bestSec);
        }
        return best;
    }

    /// <summary>
    /// Builds globally cost-efficient segments using real 3D obstacle travel time vs teleport overhead,
    /// deferring SegmentEndTeleport chests to segment tails so they never prematurely fragment regular chains.
    /// </summary>
    private List<SegmentBucket> BuildCostDrivenSegments(
        List<ResolvedChestNode> nodes,
        List<ResolvedTeleport> teleports,
        AtlasInfo atlas,
        NavMeshPack? navMesh)
    {
        var bestTpMap = ComputeBestTeleportCosts(nodes, teleports, atlas, navMesh);
        var unvisited = new List<ResolvedChestNode>(nodes);
        List<SegmentBucket> buckets = [];

        while (unvisited.Count > 0)
        {
            // Group remaining chests by their optimal 3D teleport and seed from the largest remaining cluster.
            var byTp = unvisited
                .GroupBy(n => bestTpMap[n.Entry.Id].Teleport)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key.Name, StringComparer.Ordinal)
                .First();

            var seedTp = byTp.Key;
            var clusterList = byTp.ToList();
            var regularSeeds = clusterList.Where(c => !c.IsTerminal).ToList();
            var seedPool = regularSeeds.Count > 0 ? regularSeeds : clusterList;

            var first = seedPool
                .OrderBy(c => EstimateLeg3DCost(atlas, navMesh, seedTp.Position, seedTp.GroundAltitudeMeters, NodeAnchor(c), c.ViewpointAltitude).TimeSeconds)
                .First();

            var bucket = new SegmentBucket(seedTp);
            bucket.Chests.Add(first);
            unvisited.Remove(first);

            var firstLeg = EstimateLeg3DCost(atlas, navMesh, seedTp.Position, seedTp.GroundAltitudeMeters, NodeAnchor(first), first.ViewpointAltitude);
            double usedDist = firstLeg.HorizontalMeters;
            var curPos = NodeAnchor(first);
            double curAlt = first.ViewpointAltitude;

            // Chain all regular chests where direct 3D flight beats teleport + best-TP 3D flight,
            // reserving the final slot for at most one nearby SegmentEndTeleport chest when finishing.
            while (!bucket.Chests[^1].IsTerminal && unvisited.Count > 0 && bucket.Chests.Count < _options.MaxChestsPerSegment)
            {
                bool onlyLastSlotLeft = bucket.Chests.Count == _options.MaxChestsPerSegment - 1;
                ResolvedChestNode? nextRegular = null;
                double bestRegTime = double.PositiveInfinity;
                double nextRegDist = 0;

                if (!onlyLastSlotLeft)
                {
                    foreach (var cand in unvisited)
                    {
                        if (cand.IsTerminal) continue;
                        var leg = EstimateLeg3DCost(atlas, navMesh, curPos, curAlt, NodeAnchor(cand), cand.ViewpointAltitude);
                        double tpAltTime = _options.TeleportOverheadSeconds + bestTpMap[cand.Entry.Id].TimeSeconds;
                        if (leg.TimeSeconds <= tpAltTime &&
                            leg.HorizontalMeters <= _options.MaxDirectLegMeters &&
                            usedDist + leg.HorizontalMeters <= _options.MaxSegmentFlightMeters &&
                            leg.TimeSeconds < bestRegTime)
                        {
                            bestRegTime = leg.TimeSeconds;
                            nextRegular = cand;
                            nextRegDist = leg.HorizontalMeters;
                        }
                    }
                }

                if (nextRegular != null)
                {
                    bucket.Chests.Add(nextRegular);
                    unvisited.Remove(nextRegular);
                    usedDist += nextRegDist;
                    curPos = NodeAnchor(nextRegular);
                    curAlt = nextRegular.ViewpointAltitude;
                    continue;
                }

                // No more cost-effective regular chests (or on the final slot): try closing with one worthwhile terminal chest.
                ResolvedChestNode? bestTerminal = null;
                double bestTermTime = double.PositiveInfinity;
                double bestTermDist = 0;
                foreach (var cand in unvisited)
                {
                    if (!cand.IsTerminal) continue;
                    var leg = EstimateLeg3DCost(atlas, navMesh, curPos, curAlt, NodeAnchor(cand), cand.ViewpointAltitude);
                    double tpAltTime = _options.TeleportOverheadSeconds + bestTpMap[cand.Entry.Id].TimeSeconds;
                    if (leg.TimeSeconds <= tpAltTime &&
                        leg.HorizontalMeters <= _options.MaxDirectLegMeters &&
                        usedDist + leg.HorizontalMeters <= _options.MaxSegmentFlightMeters &&
                        leg.TimeSeconds < bestTermTime)
                    {
                        bestTermTime = leg.TimeSeconds;
                        bestTerminal = cand;
                        bestTermDist = leg.HorizontalMeters;
                    }
                }

                if (bestTerminal != null)
                {
                    bucket.Chests.Add(bestTerminal);
                    unvisited.Remove(bestTerminal);
                    usedDist += bestTermDist;
                }
                else if (onlyLastSlotLeft)
                {
                    // Last slot had no worthy terminal chest: allow one last worthy regular chest if available.
                    foreach (var cand in unvisited)
                    {
                        if (cand.IsTerminal) continue;
                        var leg = EstimateLeg3DCost(atlas, navMesh, curPos, curAlt, NodeAnchor(cand), cand.ViewpointAltitude);
                        double tpAltTime = _options.TeleportOverheadSeconds + bestTpMap[cand.Entry.Id].TimeSeconds;
                        if (leg.TimeSeconds <= tpAltTime &&
                            leg.HorizontalMeters <= _options.MaxDirectLegMeters &&
                            usedDist + leg.HorizontalMeters <= _options.MaxSegmentFlightMeters &&
                            leg.TimeSeconds < bestRegTime)
                        {
                            bestRegTime = leg.TimeSeconds;
                            nextRegular = cand;
                        }
                    }
                    if (nextRegular != null)
                    {
                        bucket.Chests.Add(nextRegular);
                        unvisited.Remove(nextRegular);
                    }
                }
                break;
            }

            buckets.Add(bucket);
        }

        return buckets;
    }

    private List<ResolvedChestNode> GrowSegmentFromTeleport(
        ResolvedTeleport teleport,
        List<ResolvedChestNode> candidates,
        Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> bestTpMap,
        AtlasInfo atlas,
        NavMeshPack? navMesh)
    {
        var pool = new List<ResolvedChestNode>(candidates);
        var regulars = pool.Where(c => !c.IsTerminal).ToList();
        var firstPool = regulars.Count > 0 ? regulars : pool;
        var first = firstPool
            .OrderBy(c => EstimateLeg3DCost(atlas, navMesh, teleport.Position, teleport.GroundAltitudeMeters, NodeAnchor(c), c.ViewpointAltitude).TimeSeconds)
            .First();

        List<ResolvedChestNode> picked = [first];
        pool.Remove(first);
        double usedDist = teleport.Position.DistanceTo(NodeAnchor(first));
        var curPos = NodeAnchor(first);
        double curAlt = first.ViewpointAltitude;

        while (!picked[^1].IsTerminal && pool.Count > 0 && picked.Count < _options.MaxChestsPerSegment)
        {
            bool lastSlot = picked.Count == _options.MaxChestsPerSegment - 1;
            ResolvedChestNode? nextReg = null;
            double bestSec = double.PositiveInfinity;
            double nextDist = 0;

            if (!lastSlot)
            {
                foreach (var cand in pool)
                {
                    if (cand.IsTerminal) continue;
                    var leg = EstimateLeg3DCost(atlas, navMesh, curPos, curAlt, NodeAnchor(cand), cand.ViewpointAltitude);
                    double tpAlt = _options.TeleportOverheadSeconds + bestTpMap[cand.Entry.Id].TimeSeconds;
                    if (leg.TimeSeconds <= tpAlt && leg.HorizontalMeters <= _options.MaxDirectLegMeters &&
                        usedDist + leg.HorizontalMeters <= _options.MaxSegmentFlightMeters && leg.TimeSeconds < bestSec)
                    {
                        bestSec = leg.TimeSeconds;
                        nextReg = cand;
                        nextDist = leg.HorizontalMeters;
                    }
                }
            }
            if (nextReg != null)
            {
                picked.Add(nextReg);
                pool.Remove(nextReg);
                usedDist += nextDist;
                curPos = NodeAnchor(nextReg);
                curAlt = nextReg.ViewpointAltitude;
                continue;
            }

            ResolvedChestNode? bestTerm = null;
            double termSec = double.PositiveInfinity;
            foreach (var cand in pool)
            {
                if (!cand.IsTerminal) continue;
                var leg = EstimateLeg3DCost(atlas, navMesh, curPos, curAlt, NodeAnchor(cand), cand.ViewpointAltitude);
                double tpAlt = _options.TeleportOverheadSeconds + bestTpMap[cand.Entry.Id].TimeSeconds;
                if (leg.TimeSeconds <= tpAlt && leg.HorizontalMeters <= _options.MaxDirectLegMeters &&
                    usedDist + leg.HorizontalMeters <= _options.MaxSegmentFlightMeters && leg.TimeSeconds < termSec)
                {
                    termSec = leg.TimeSeconds;
                    bestTerm = cand;
                }
            }
            if (bestTerm != null)
            {
                picked.Add(bestTerm);
                pool.Remove(bestTerm);
            }
            break;
        }
        return picked;
    }

    private LegCost EstimateLeg3DCost(
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint fromPos,
        double fromAlt,
        WorldPoint toPos,
        double toTargetAlt)
    {
        double hDist = fromPos.DistanceTo(toPos);
        double maxCeiling = SamplePathMaxObstacleAltitude(atlas, navMesh, fromPos, toPos, Math.Max(fromAlt, toTargetAlt));
        double cruiseAlt = Math.Max(Math.Max(fromAlt, toTargetAlt), maxCeiling + _options.SafeObstacleClearanceMeters);
        double climb = Math.Max(0.0, cruiseAlt - fromAlt);
        double descend = Math.Max(0.0, cruiseAlt - toTargetAlt);
        double timeSec =
            hDist / _options.HorizontalCruiseMetersPerSecond +
            (climb / _options.AscendMetersPerSecond) * _options.ClimbTimePenaltyMultiplier +
            (descend / _options.DescendMetersPerSecond) * _options.DescendTimePenaltyMultiplier;
        return new LegCost(timeSec, hDist, climb, descend);
    }

    private static List<ResolvedChestNode> OrderNearestFrom(WorldPoint start, List<ResolvedChestNode> items)
    {
        var pool = new List<ResolvedChestNode>(items);
        List<ResolvedChestNode> ordered = [];
        var cur = start;
        while (pool.Count > 0)
        {
            int best = 0;
            double bestD = double.PositiveInfinity;
            for (int i = 0; i < pool.Count; i++)
            {
                double d = cur.DistanceTo(NodeAnchor(pool[i]));
                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }
            ordered.Add(pool[best]);
            cur = NodeAnchor(pool[best]);
            pool.RemoveAt(best);
        }
        return ordered;
    }

    /// <summary>
    /// Orders segment chests via nearest-neighbor + 2-opt while locking any SegmentEndTeleport chest to the final slot.
    /// </summary>
    private static List<ResolvedChestNode> OrderBucketWithTerminalConstraint(
        WorldPoint start,
        List<ResolvedChestNode> chests)
    {
        var terminals = chests.Where(c => c.IsTerminal).ToList();
        var regulars = chests.Where(c => !c.IsTerminal).ToList();
        var orderedRegulars = OrderNearestFrom(start, regulars);

        WorldPoint? tailPos = terminals.Count > 0 ? NodeAnchor(terminals[0]) : null;
        if (orderedRegulars.Count >= 3)
        {
            bool improved = true;
            while (improved)
            {
                improved = false;
                for (int i = 0; i < orderedRegulars.Count - 1; i++)
                {
                    for (int j = i + 1; j < orderedRegulars.Count; j++)
                    {
                        var before = i == 0 ? start : NodeAnchor(orderedRegulars[i - 1]);
                        var a = NodeAnchor(orderedRegulars[i]);
                        var b = NodeAnchor(orderedRegulars[j]);
                        WorldPoint? after = j + 1 < orderedRegulars.Count ? NodeAnchor(orderedRegulars[j + 1]) : tailPos;

                        double oldCost = before.DistanceTo(a) + (after.HasValue ? b.DistanceTo(after.Value) : 0);
                        double newCost = before.DistanceTo(b) + (after.HasValue ? a.DistanceTo(after.Value) : 0);
                        if (newCost + 0.05 < oldCost)
                        {
                            orderedRegulars.Reverse(i, j - i + 1);
                            improved = true;
                        }
                    }
                }
            }
        }

        orderedRegulars.AddRange(terminals);
        return orderedRegulars;
    }

    private PlannedChestSegment BuildSegmentFromOrderedChests(
        string segmentId,
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        ResolvedTeleport teleport,
        List<ResolvedChestNode> orderedChests)
    {
        List<Waypoint> waypoints = [];
        var checkpoints = new Dictionary<int, ChestCheckpointSpec>();

        waypoints.Add(new Waypoint(
            teleport.Position.X,
            teleport.Position.Y,
            Kind: WaypointKind.Takeoff,
            Radius: _options.TakeoffWaypointRadiusMeters,
            Travel: Travel.Ground,
            Teleport: teleport.Position,
            AltitudeSeconds: 0,
            AltitudeMode: AltitudeMode.Stop));

        var currentPos = teleport.Position;
        double currentAlt = teleport.GroundAltitudeMeters;
        int departureWaypointIdx = 0;

        for (int cIdx = 0; cIdx < orderedChests.Count; cIdx++)
        {
            var chest = orderedChests[cIdx];
            var chest2d = chest.ChestPosition.ToWorld2D();
            var approachOrigin = chest.BeforeTransitPoints.Length > 0 ? chest.BeforeTransitPoints[^1] : currentPos;
            var viewpoint = chest.ViewpointOverride ?? ComputeLeadViewpoint(approachOrigin, chest2d, _options.ViewpointLeadMeters, atlas);
            double targetViewpointAlt = chest.ViewpointAltitude;

            List<WorldPoint> legTargets = [.. chest.BeforeTransitPoints, viewpoint];
            for (int t = 0; t < legTargets.Count; t++)
            {
                bool isFinalViewpoint = t == legTargets.Count - 1;
                var legGoal = legTargets[t];

                double maxCeiling = SamplePathMaxObstacleAltitude(
                    atlas, navMesh, currentPos, legGoal,
                    fallbackAltitude: Math.Max(currentAlt, targetViewpointAlt));
                double safeCruiseAlt = Math.Max(Math.Max(currentAlt, targetViewpointAlt), maxCeiling + _options.SafeObstacleClearanceMeters);

                double climbDelta = safeCruiseAlt - currentAlt;
                double climbSec = ComputeAltitudeSeconds(climbDelta);
                if (climbSec > 0)
                {
                    var dep = waypoints[departureWaypointIdx];
                    bool canMergeIntoDeparture = !checkpoints.ContainsKey(departureWaypointIdx) && dep.AltitudeSeconds >= 0;
                    if (canMergeIntoDeparture)
                    {
                        double mergedSec = Math.Clamp(dep.AltitudeSeconds + climbSec, -_options.MaxAltitudeCommandSeconds, _options.MaxAltitudeCommandSeconds);
                        waypoints[departureWaypointIdx] = dep with { AltitudeSeconds = mergedSec, AltitudeMode = AltitudeMode.Stop };
                    }
                    else
                    {
                        // Never mix post-chest departure climb into a chest viewpoint's arrival descent.
                        // Emit a dedicated post-handoff climb waypoint at the current position instead.
                        waypoints.Add(new Waypoint(
                            currentPos.X,
                            currentPos.Y,
                            Kind: WaypointKind.Stop,
                            Radius: _options.TransitWaypointRadiusMeters,
                            Travel: Travel.Air,
                            AltitudeSeconds: climbSec,
                            AltitudeMode: AltitudeMode.Stop));
                        departureWaypointIdx = waypoints.Count - 1;
                    }
                    currentAlt = safeCruiseAlt;
                }

                double descendSec = 0;
                if (isFinalViewpoint)
                {
                    double descendDelta = targetViewpointAlt - currentAlt;
                    descendSec = ComputeAltitudeSeconds(descendDelta);
                    if (descendSec < 0) currentAlt = targetViewpointAlt;
                }

                waypoints.Add(new Waypoint(
                    legGoal.X,
                    legGoal.Y,
                    Kind: isFinalViewpoint ? WaypointKind.Stop : WaypointKind.Pass,
                    Radius: isFinalViewpoint ? _options.ViewpointWaypointRadiusMeters : _options.TransitWaypointRadiusMeters,
                    Travel: Travel.Air,
                    AltitudeSeconds: descendSec,
                    AltitudeMode: AltitudeMode.Stop));

                departureWaypointIdx = waypoints.Count - 1;
                currentPos = legGoal;

                if (isFinalViewpoint)
                {
                    checkpoints[departureWaypointIdx] = new ChestCheckpointSpec(
                        WaypointIndex: departureWaypointIdx,
                        WaypointId: $"{segmentId}-vp-{chest.Entry.SourceId}",
                        ChestId: chest.Entry.Id,
                        SourceId: chest.Entry.SourceId,
                        MapId: mapId,
                        ChestPosition: chest.ChestPosition,
                        ViewpointPosition: viewpoint,
                        ViewpointAltitudeAboveChestMeters: chest.ViewpointAltitudeAboveChestMeters,
                        ApproachRadiusMeters: _options.ApproachRadiusMeters,
                        MaxStaySeconds: _options.MaxStaySeconds,
                        ForceApproach: chest.ForceApproach,
                        ExitPolicy: chest.ExitPolicy,
                        IsReviewFlagged: chest.IsReviewFlagged,
                        ReviewReason: chest.ReviewReason);
                }
            }
        }

        var route = new Route(
            Id: segmentId,
            Name: segmentId,
            MapId: atlas.Id,
            MapVersion: atlas.Version,
            Revision: 1,
            Points: [.. waypoints],
            Flight: true).Checked(atlas);

        return new PlannedChestSegment(segmentId, route, checkpoints);
    }

    private double ComputeAltitudeSeconds(double deltaMeters)
    {
        if (Math.Abs(deltaMeters) < 0.05) return 0;
        double rate = deltaMeters > 0 ? _options.AscendMetersPerSecond : _options.DescendMetersPerSecond;
        double raw = deltaMeters / rate;
        if (Math.Abs(raw) < _options.MinAltitudeCommandSeconds) return 0;
        return Math.Round(Math.Clamp(raw, -_options.MaxAltitudeCommandSeconds, _options.MaxAltitudeCommandSeconds), 2);
    }

    private static WorldPoint ComputeLeadViewpoint(WorldPoint from, WorldPoint chest, double leadMeters, AtlasInfo atlas)
    {
        double dx = from.X - chest.X;
        double dy = from.Y - chest.Y;
        double dist = double.Hypot(dx, dy);
        if (dist < 0.5) return chest;
        double back = Math.Min(leadMeters, dist * 0.45);
        double vx = chest.X + dx / dist * back;
        double vy = chest.Y + dy / dist * back;
        double maxW = atlas.Width * atlas.MetersPerPixel - 1.0;
        double maxH = atlas.Height * atlas.MetersPerPixel - 1.0;
        return new(Math.Clamp(vx, 1.0, maxW), Math.Clamp(vy, 1.0, maxH));
    }

    private static double SampleTerrainAltitude(AtlasInfo atlas, NavMeshPack? navMesh, WorldPoint p, double fallbackAltitude)
    {
        if (navMesh != null && navMesh.TryGroundHeight(atlas, p, out float g) && float.IsFinite(g))
            return g;
        return fallbackAltitude;
    }

    private double SamplePathMaxObstacleAltitude(
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint a,
        WorldPoint b,
        double fallbackAltitude)
    {
        if (navMesh == null) return fallbackAltitude;
        double dist = a.DistanceTo(b);
        int steps = Math.Max(1, (int)Math.Ceiling(dist / _options.SampleStepMeters));
        double maxAlt = double.NegativeInfinity;
        bool sampledAny = false;

        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            var p = new WorldPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            if (!navMesh.TryWorldToCell(atlas, p, out _, out _)) continue;
            if (navMesh.TryGroundHeight(atlas, p, out float gh) && float.IsFinite(gh))
            {
                maxAlt = Math.Max(maxAlt, gh);
                sampledAny = true;
            }
            if (navMesh.TryObstacleHeight(atlas, p, out float oh) && float.IsFinite(oh))
            {
                maxAlt = Math.Max(maxAlt, oh);
                sampledAny = true;
            }
        }
        return sampledAny ? maxAlt : fallbackAltitude;
    }

    private static WorldPoint NodeAnchor(ResolvedChestNode node) =>
        node.ViewpointOverride ?? node.ChestPosition.ToWorld2D();
}
