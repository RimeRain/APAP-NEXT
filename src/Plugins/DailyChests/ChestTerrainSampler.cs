using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

internal sealed record ResolvedBossZone(
    string Name,
    WorldPoint Position,
    double ElevationMeters,
    double RadiusMeters,
    double ClearanceAboveMeters,
    double ClearanceBelowMeters);

/// <summary>
/// Terrain, viewpoint clearance, and boss-territory avoidance helpers built on NavMeshPack 2.5D heightfields.
/// </summary>
internal static class ChestTerrainSampler
{
    private static readonly double[] WideArcAngles = [25, -25, 50, -50, 75, -75, 105, -105, 135, -135, 180];
    private static readonly double[] FineArcAngles = [0, 20, -20, 40, -40, 60, -60, 80, -80, 100, -100, 120, -120, 140, -140, 160, -160, 180];

    public static bool IsInsideBossZone(WorldPoint point, double altitude, ResolvedBossZone boss)
    {
        if (boss.RadiusMeters <= 0) return false;
        if (altitude < boss.ElevationMeters - boss.ClearanceBelowMeters ||
            altitude > boss.ElevationMeters + boss.ClearanceAboveMeters)
            return false;
        return point.DistanceTo(boss.Position) < boss.RadiusMeters;
    }

    public static bool IsPointSafeFromBosses(
        WorldPoint candidate,
        double candidateAlt,
        WorldPoint chest,
        double chestAlt,
        IReadOnlyList<ResolvedBossZone>? bossZones)
    {
        if (bossZones == null || bossZones.Count == 0) return true;
        foreach (var boss in bossZones)
        {
            if (IsInsideBossZone(candidate, candidateAlt, boss)) return false;

            // If the chest sits near a boss territory boundary on the same vertical band,
            // force the viewpoint strictly further away from the boss than the chest itself.
            bool sameBand = chestAlt >= boss.ElevationMeters - boss.ClearanceBelowMeters &&
                chestAlt <= boss.ElevationMeters + boss.ClearanceAboveMeters;
            if (sameBand)
            {
                double chestDist = chest.DistanceTo(boss.Position);
                if (chestDist < boss.RadiusMeters + 2.0)
                {
                    double candDist = candidate.DistanceTo(boss.Position);
                    if (candDist < chestDist + 2.0) return false;
                }
            }
        }
        return true;
    }

    public static bool HasOverheadCanopy(
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint chest,
        double chestAltitude,
        double viewpointAltOffset = 2.2,
        double leadMeters = 7.5,
        IReadOnlyList<ResolvedBossZone>? bossZones = null,
        double minOverhangMeters = 10.0)
    {
        if (navMesh == null || !navMesh.TryWorldToCell(atlas, chest, out _, out _)) return false;
        bool groundRoof = navMesh.TryGroundHeight(atlas, chest, out float gh) &&
            float.IsFinite(gh) &&
            gh - chestAltitude >= minOverhangMeters;
        if (!groundRoof) return false;

        // Cliff-edge platform chests (e.g. chest-100-101005) can have a single overhead cliff cell
        // while still offering open-sky, LOS-clear same-level viewpoints right outside the ledge.
        double vpEyeAlt = chestAltitude + Math.Max(0.5, viewpointAltOffset);
        double maxW = atlas.Width * atlas.MetersPerPixel - 1.0;
        double maxH = atlas.Height * atlas.MetersPerPixel - 1.0;
        foreach (double radius in new[] { leadMeters, Math.Min(leadMeters + 2.0, 9.5), 11.0 })
        {
            foreach (double deg in FineArcAngles)
            {
                double rad = deg * Math.PI / 180.0;
                var cand = new WorldPoint(
                    Math.Clamp(chest.X + Math.Cos(rad) * radius, 1.0, maxW),
                    Math.Clamp(chest.Y + Math.Sin(rad) * radius, 1.0, maxH));
                if (CheckPointClear(atlas, navMesh, cand, chestAltitude, requireOpenSky: true) &&
                    HasClearLineOfSight(atlas, navMesh, cand, vpEyeAlt, chest, chestAltitude) &&
                    IsPointSafeFromBosses(cand, vpEyeAlt, chest, chestAltitude, bossZones))
                    return false;
            }
        }
        return true;
    }

    public static WorldPoint ComputeLeadViewpoint(
        WorldPoint from,
        WorldPoint chest,
        double chestAltitude,
        double viewpointAltOffset,
        double leadMeters,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        IReadOnlyList<ResolvedBossZone>? bossZones = null)
    {
        double dx = from.X - chest.X;
        double dy = from.Y - chest.Y;
        double dist = double.Hypot(dx, dy);
        if (dist < 0.5) return chest;
        double back = Math.Max(6.0, Math.Min(leadMeters, dist * 0.45));
        double baseAngle = Math.Atan2(dy, dx);
        double maxW = atlas.Width * atlas.MetersPerPixel - 1.0;
        double maxH = atlas.Height * atlas.MetersPerPixel - 1.0;
        double vpEyeAltitude = chestAltitude + Math.Max(0.5, viewpointAltOffset);

        // When a chest sits close to a boss on the same vertical band, bias search away from the boss first.
        if (bossZones is { Count: > 0 })
        {
            ResolvedBossZone? closestBoss = null;
            double closestDist = double.PositiveInfinity;
            foreach (var boss in bossZones)
            {
                if (chestAltitude < boss.ElevationMeters - boss.ClearanceBelowMeters ||
                    chestAltitude > boss.ElevationMeters + boss.ClearanceAboveMeters)
                    continue;
                double d = chest.DistanceTo(boss.Position);
                if (d < boss.RadiusMeters + 4.0 && d < closestDist)
                {
                    closestDist = d;
                    closestBoss = boss;
                }
            }
            if (closestBoss != null && closestDist > 0.5)
                baseAngle = Math.Atan2(chest.Y - closestBoss.Position.Y, chest.X - closestBoss.Position.X);
        }

        WorldPoint CandidateAt(double angleOffsetDeg, double radius)
        {
            double rad = baseAngle + angleOffsetDeg * Math.PI / 180.0;
            double vx = Math.Clamp(chest.X + Math.Cos(rad) * radius, 1.0, maxW);
            double vy = Math.Clamp(chest.Y + Math.Sin(rad) * radius, 1.0, maxH);
            return new(vx, vy);
        }

        var direct = CandidateAt(0, back);
        if (navMesh == null)
        {
            if (IsPointSafeFromBosses(direct, vpEyeAltitude, chest, chestAltitude, bossZones))
                return direct;
            foreach (double radius in new[] { back, Math.Min(back + 2.0, 9.5), 11.0, 13.0 })
            {
                foreach (double deg in FineArcAngles)
                {
                    var cand = CandidateAt(deg, radius);
                    if (IsPointSafeFromBosses(cand, vpEyeAltitude, chest, chestAltitude, bossZones))
                        return cand;
                }
            }
            return direct;
        }

        bool IsVisuallyOpen(WorldPoint p, double clearanceRadius, bool requireOpenSky) =>
            (clearanceRadius > 0
                ? IsCleanViewpointCell(atlas, navMesh, p, chestAltitude, clearanceRadius, requireOpenSky)
                : CheckPointClear(atlas, navMesh, p, chestAltitude, requireOpenSky)) &&
            HasClearLineOfSight(atlas, navMesh, p, vpEyeAltitude, chest, chestAltitude) &&
            IsPointSafeFromBosses(p, vpEyeAltitude, chest, chestAltitude, bossZones);

        if (IsVisuallyOpen(direct, 3.5, requireOpenSky: true)) return direct;

        double far = Math.Min(back + 2.0, 9.5);

        // Tier 1: strict 3.5m tree-clearance ring + clear 3D LOS + boss safe (prefer open sky, then forest canopy).
        foreach (bool requireOpenSky in new[] { true, false })
        {
            if (!requireOpenSky && IsVisuallyOpen(direct, 3.5, requireOpenSky: false)) return direct;
            foreach (double radius in new[] { back, far })
            {
                foreach (double deg in WideArcAngles)
                {
                    var cand = CandidateAt(deg, radius);
                    if (IsVisuallyOpen(cand, 3.5, requireOpenSky)) return cand;
                }
            }
        }

        // Tier 2: degraded 2.0m same-level clearing + clear 3D LOS + boss safe (prefer open sky, then forest canopy).
        foreach (bool requireOpenSky in new[] { true, false })
        {
            foreach (double radius in new[] { back, far, 11.0, 13.0 })
            {
                foreach (double deg in FineArcAngles)
                {
                    var cand = CandidateAt(deg, radius);
                    if (IsVisuallyOpen(cand, 2.0, requireOpenSky)) return cand;
                }
            }
        }

        // Tier 3: single walkable same-level cell with clear 3D LOS (never drop below 6.0m close-up).
        foreach (bool requireOpenSky in new[] { true, false })
        {
            foreach (double radius in new[] { back, far, 11.0, 6.0 })
            {
                foreach (double deg in FineArcAngles)
                {
                    var cand = CandidateAt(deg, radius);
                    if (IsVisuallyOpen(cand, 0, requireOpenSky)) return cand;
                }
            }
        }

        // Tier 4: fallback for tight overhangs/caves where no LOS-clear cell exists (keep 3.5m -> 2.0m -> 0m & boss safe).
        foreach (double clearance in new[] { 3.5, 2.0, 0.0 })
        {
            foreach (double radius in new[] { back, far, 11.0, 6.0 })
            {
                foreach (double deg in FineArcAngles)
                {
                    var cand = CandidateAt(deg, radius);
                    bool clean = clearance > 0
                        ? IsCleanViewpointCell(atlas, navMesh, cand, chestAltitude, clearance, requireOpenSky: false)
                        : CheckPointClear(atlas, navMesh, cand, chestAltitude, requireOpenSky: false);
                    if (clean && IsPointSafeFromBosses(cand, vpEyeAltitude, chest, chestAltitude, bossZones))
                        return cand;
                }
            }
        }

        return direct;
    }

    /// <summary>
    /// Verifies that intervening terrain ridges/mounds do not rise above the 3D sightline from viewpoint to chest.
    /// </summary>
    public static bool HasClearLineOfSight(
        AtlasInfo atlas,
        NavMeshPack navMesh,
        WorldPoint viewpoint,
        double vpEyeAltitude,
        WorldPoint chest,
        double chestAltitude)
    {
        double dist = viewpoint.DistanceTo(chest);
        if (dist < 1.5) return true;
        double chestTargetAlt = chestAltitude + 0.35;
        int steps = Math.Max(3, (int)Math.Ceiling(dist / 1.5));
        for (int i = 1; i < steps; i++)
        {
            double t = (double)i / steps;
            if (t < 0.12 || t > 0.85) continue;
            var p = new WorldPoint(viewpoint.X + (chest.X - viewpoint.X) * t, viewpoint.Y + (chest.Y - viewpoint.Y) * t);
            if (!navMesh.TryWorldToCell(atlas, p, out _, out _)) continue;
            double rayAlt = vpEyeAltitude + (chestTargetAlt - vpEyeAltitude) * t;
            bool hasGround = navMesh.TryGroundHeight(atlas, p, out float gh) && float.IsFinite(gh);
            if (hasGround && gh > rayAlt + 0.25)
                return false;
            if (!navMesh.IsWalkable(atlas, p))
            {
                bool wallObs = navMesh.TryObstacleHeight(atlas, p, out float oh) && float.IsFinite(oh) && oh > rayAlt + 0.25;
                if (wallObs || !hasGround || gh <= 0.1f)
                    return false;
            }
        }
        return true;
    }

    private static bool IsCleanViewpointCell(
        AtlasInfo atlas,
        NavMeshPack navMesh,
        WorldPoint p,
        double chestAltitude,
        double clearanceRadius,
        bool requireOpenSky)
    {
        if (!navMesh.TryWorldToCell(atlas, p, out _, out _)) return true;
        if (!CheckPointClear(atlas, navMesh, p, chestAltitude, requireOpenSky)) return false;

        for (int i = 0; i < 8; i++)
        {
            double rad = i * Math.PI / 4.0;
            var ring = new WorldPoint(p.X + Math.Cos(rad) * clearanceRadius, p.Y + Math.Sin(rad) * clearanceRadius);
            if (!CheckPointClear(atlas, navMesh, ring, chestAltitude, requireOpenSky)) return false;
        }
        return true;
    }

    private static bool CheckPointClear(
        AtlasInfo atlas,
        NavMeshPack navMesh,
        WorldPoint p,
        double chestAltitude,
        bool requireOpenSky)
    {
        if (!navMesh.TryWorldToCell(atlas, p, out _, out _)) return true;
        if (!navMesh.IsWalkable(atlas, p)) return false;
        if (navMesh.TryGroundHeight(atlas, p, out float gh) && float.IsFinite(gh) && Math.Abs(gh - chestAltitude) > 2.5)
            return false;
        if (requireOpenSky && navMesh.TryObstacleHeight(atlas, p, out float oh) && float.IsFinite(oh) && oh - chestAltitude > 8.0)
            return false;
        return true;
    }

    public static double SampleTerrainAltitude(AtlasInfo atlas, NavMeshPack? navMesh, WorldPoint p, double fallbackAltitude)
    {
        if (navMesh != null && navMesh.TryGroundHeight(atlas, p, out float g) && float.IsFinite(g))
            return g;
        return fallbackAltitude;
    }

    public static double SamplePathMaxObstacleAltitude(
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint a,
        WorldPoint b,
        double sampleStepMeters,
        double fallbackAltitude,
        IReadOnlyList<ResolvedBossZone>? bossZones = null,
        double fromAlt = double.NaN,
        double toAlt = double.NaN,
        ChestBakedStaticNav? baked = null,
        Action<WorldPoint, WorldPoint, double>? terrainSampled = null,
        Action<WorldPoint, WorldPoint>? missingTerrain = null)
    {
        double dist = a.DistanceTo(b);
        int steps = Math.Max(1, (int)Math.Ceiling(dist / sampleStepMeters));
        double maxAlt = double.NegativeInfinity;
        double bossTop = double.NegativeInfinity;
        if (navMesh == null && baked != null)
        {
            if (baked.TryGetLegTerrainCeiling(atlas, a, b, out double ceiling)) maxAlt = ceiling;
            else missingTerrain?.Invoke(a, b);
        }
        double legHighAlt = double.IsFinite(fromAlt) && double.IsFinite(toAlt)
            ? Math.Max(fromAlt, toAlt)
            : fallbackAltitude;

        if (navMesh == null && bossZones is not { Count: > 0 })
            return double.IsFinite(maxAlt) ? maxAlt : fallbackAltitude;

        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            var p = new WorldPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

            if (navMesh != null && navMesh.TryWorldToCell(atlas, p, out _, out _))
            {
                if (navMesh.TryGroundHeight(atlas, p, out float gh) && float.IsFinite(gh))
                {
                    maxAlt = Math.Max(maxAlt, gh);
                }
                if (navMesh.TryObstacleHeight(atlas, p, out float oh) && float.IsFinite(oh))
                {
                    maxAlt = Math.Max(maxAlt, oh);
                }
            }

            if (bossZones is { Count: > 0 })
            {
                foreach (var boss in bossZones)
                {
                    if (boss.RadiusMeters <= 0) continue;
                    // Ignore boss territory only when the entire leg stays deep underground below the cylinder.
                    if (legHighAlt < boss.ElevationMeters - boss.ClearanceBelowMeters) continue;
                    if (p.DistanceTo(boss.Position) < boss.RadiusMeters)
                    {
                        bossTop = Math.Max(bossTop, boss.ElevationMeters + boss.ClearanceAboveMeters);
                    }
                }
            }
        }
        if (navMesh != null) terrainSampled?.Invoke(a, b, maxAlt);
        maxAlt = Math.Max(maxAlt, bossTop);
        return double.IsFinite(maxAlt) ? maxAlt : fallbackAltitude;
    }
}
