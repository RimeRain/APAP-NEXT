using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;
using static Apap.Plugins.DailyChests.ChestCoordinateTransform;
using static Apap.Plugins.DailyChests.ChestBakedStaticNav;

internal static class StaticBakeCheck
{
    public const string Usage = "DailyChestsCheck --bake-static <mapId> [--config <chests.json>] [--out <baked.json>] [--data-root <root>]";

    public static string DefaultPath(string config, string mapId) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(config))!, $"{mapId}.baked.json");

    public static void CheckSource(ChestBakedStaticNav baked, AtlasInfo atlas, byte[] source, Action<string> warn)
    {
        if (!baked.MatchesConfig(source)) warn("Baked source_config_sha256 differs from the current catalog.");
        if (baked.Atlas.Revision != Revision(atlas)) warn("Baked atlas.revision differs from the active map.");
        if (baked.Atlas.Width != atlas.Width || baked.Atlas.Height != atlas.Height ||
            baked.Atlas.MetersPerPixel != atlas.MetersPerPixel) warn("Baked atlas geometry differs from the active map.");
    }

    private static ChestCheckpointSpec[] Stops(PlannedChestSegment segment) =>
        [.. segment.CheckpointsByWaypointIndex.Values.OrderBy(c => c.WaypointIndex)];

    public static int Run(string[] args)
    {
        var options = CheckInput.Options(args, "--out");
        string map = NormalizeMapId(args[1]);
        string root = options["--data-root"];
        string path = CheckInput.ConfigPath(options, map) ?? throw new FileNotFoundException($"No config for {map}.");
        string output = Path.GetFullPath(options.GetValueOrDefault("--out") ?? DefaultPath(path, map));
        if (output.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
            !output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || output.EndsWith(".chests.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a separate JSON output, never a catalog.");
        var (atlas, _) = CheckInput.ActiveMap(root, map);
        var mesh = NavMeshPack.TryLoadForMap(root, map) ?? throw new InvalidDataException($"Missing NavMeshPack for {map}.");
        byte[] source = File.ReadAllBytes(path);
        var (config, settings) = ParseMapPlanConfigJson(Encoding.UTF8.GetString(source).TrimStart('\uFEFF'));
        if (config.MapId != map) throw new InvalidDataException("Config map ID mismatch.");
        if (File.Exists(output))
        {
            var existing = ParseJson(File.ReadAllText(output), map);
            CheckSource(existing, atlas, source, message => Console.WriteLine($"WARN {message}"));
        }

        var indices = new Dictionary<(double X, double Y), int>();
        List<double[]> nodes = [];
        var ceilings = new Dictionary<(int A, int B), double>();
        var canopy = new Dictionary<string, bool>();
        int queries = 0;
        int Node(WorldPoint point)
        {
            var key = MapKey(atlas, point);
            if (indices.TryGetValue(key, out int index)) return index;
            index = nodes.Count;
            indices.Add(key, index);
            nodes.Add([key.X, key.Y]);
            return index;
        }
        WorldPoint World(double[] xy) => MapUnitsToWorld(atlas, xy[0], xy[1]);
        double Ground(WorldPoint point) =>
            mesh.TryGroundHeight(atlas, point, out float g) && float.IsFinite(g) ? g :
                throw new InvalidDataException($"Missing ground at {point}.");

        var live = new ChestRoutePlanner([config], settings)
        {
            TerrainSampled = (a, b, z) =>
            {
                queries++;
                int i = Node(a), j = Node(b);
                if (i == j || !double.IsFinite(z)) throw new InvalidDataException($"Unrecordable terrain {a} -> {b}.");
                var key = i < j ? (i, j) : (j, i);
                double value = Math.Round(z, 2);
                if (ceilings.TryGetValue(key, out double prior) && prior != value)
                    throw new InvalidDataException($"Conflicting terrain for {key}: {prior}, {value}.");
                ceilings[key] = value;
            },
            CanopyResolved = (id, covered) => canopy[id] = covered
        };
        var baseline = live.BuildSegments(map, atlas, mesh, []);
        int mainLegs = ceilings.Count;
        var stops = baseline.SelectMany(Stops).ToDictionary(c => c.ChestId);
        var active = config.Chests.Where(c => !(config.ExcludedChestIds ?? []).Contains(c.Id)).ToArray();
        if (!stops.Keys.ToHashSet().SetEquals(active.Select(c => c.Id)))
            throw new InvalidDataException("Baseline does not cover every active chest.");

        // Use the same baseline anchors and suffixes in both runs. A recovery can split again.
        var recoveries = new List<(WorldPoint Anchor, string[] Ids, PlannedChestSegment Segment)>();
        int suffixes = 0;
        foreach (var segment in baseline.Where(s => s.WalkApproach == null))
        {
            var anchor = segment.Route.Points[0].Teleport ?? throw new InvalidDataException(segment.SegmentId);
            var ids = Stops(segment).Select(c => c.ChestId).ToArray();
            for (int k = 1; k < ids.Length; k++)
            {
                suffixes++;
                var pending = ids[k..];
                while (pending.Length > 0)
                {
                    var leg = live.BuildRecoverySegment(map, atlas, mesh, anchor, pending)
                        ?? throw new InvalidDataException($"No recovery for {segment.SegmentId} suffix {k}.");
                    recoveries.Add((anchor, pending, leg));
                    var picked = Stops(leg).Select(c => c.ChestId).ToHashSet();
                    if (picked.Count == 0 || !picked.IsSubsetOf(pending)) throw new InvalidDataException("Invalid recovery.");
                    pending = pending.Where(id => !picked.Contains(id)).ToArray();
                }
            }
        }
        int recoveryLegs = ceilings.Count - mainLegs;
        var skipped = baseline.Select(s => Stops(s).First().ChestId).ToArray();
        var resume = live.BuildSegments(map, atlas, mesh, skipped);
        int resumeLegs = ceilings.Count - mainLegs - recoveryLegs;

        var teleports = config.Teleports.Select(tp =>
        {
            var landing = MapUnitsToWorld(atlas, tp.EffectiveLandingMapUnitX, tp.EffectiveLandingMapUnitY);
            Node(landing);
            foreach (var xy in tp.DepartureClearMapXY ?? []) Node(World(xy));
            return new { name = tp.Name, ground_altitude_meters = tp.ElevationMeters ?? Ground(landing) };
        }).ToArray();
        var caves = (config.CaveChains ?? []).Select(cave =>
        {
            var entry = World(cave.EntryMapXY);
            Node(entry);
            foreach (var step in cave.Steps)
                foreach (var xy in step.BeforeTransitMapXY ?? []) Node(World(xy));
            return new { id = cave.Id, entry_elevation_meters = cave.EntryElevationMeters ?? Ground(entry) };
        }).ToArray();
        // Record only deviations from the full route. Prefixes contain node indices, never terrain samples.
        var alternatives = new Dictionary<string, List<int[]>>();
        foreach (var segment in recoveries.Select(r => r.Segment).Concat(resume))
        {
            if (segment.WalkApproach != null || segment.TouchdownResetsByWaypointIndex != null) continue;
            List<int> prefix = [Node(segment.Route.Points[0].Position)];
            foreach (var cp in Stops(segment))
            {
                int dest = Node(cp.ViewpointPosition);
                if (dest != Node(stops[cp.ChestId].ViewpointPosition))
                {
                    if (!alternatives.TryGetValue(cp.ChestId, out var paths))
                        alternatives[cp.ChestId] = paths = [];
                    int[] pathIndices = [.. prefix, dest];
                    if (!paths.Any(p => p.SequenceEqual(pathIndices))) paths.Add(pathIndices);
                }
                prefix.Add(dest);
            }
        }
        var handoff = new ChestHandoffOptions();
        int alternateCount = 0;
        int touchdownEligible = 0;
        var caveAndWalkIds = new HashSet<string>(
            (config.CaveChains ?? []).SelectMany(cc => cc.Steps.Select(s => s.ChestId))
            .Concat((config.WalkChains ?? []).Select(wc => wc.ChestId)),
            StringComparer.Ordinal);
        var chests = active.Select(c =>
        {
            var cp = stops[c.Id];
            var point = cp.ChestPosition.ToWorld2D();
            Node(point);
            int view = Node(cp.ViewpointPosition);
            var ov = config.Overrides?.LastOrDefault(o => o.ChestId == c.Id);
            foreach (var xy in ov?.BeforeTransitMapXY ?? []) Node(World(xy));
            var manual = ov?.ViewpointOverrideMapXY;
            double[] xyView = manual is [var x, var y] && World(manual) == cp.ViewpointPosition ? [x, y] : nodes[view];
            double? g = mesh.TryGroundHeight(atlas, point, out float ground) ? ground : null;
            double? o = mesh.TryObstacleHeight(atlas, point, out float obstacle) ? obstacle : null;
            double standing = ChestFlightMath.ResolveStandingZ(g, o, c.HeightY, 0, handoff);
            double? touchdownFloor = !caveAndWalkIds.Contains(c.Id) && cp.ViewpointAltitudeAboveChestMeters >= 0
                ? ChestFlightMath.ResolveSafeTouchdownFloorZ(atlas, mesh, cp.ViewpointPosition,
                    c.HeightY + cp.ViewpointAltitudeAboveChestMeters, handoff)
                : null;
            if (touchdownFloor.HasValue) touchdownEligible++;
            double[]? safeDismountRadii = !caveAndWalkIds.Contains(c.Id)
                ? ChestFlightMath.ResolveSafeDismountRadii(atlas, mesh, point, c.HeightY, handoff)
                : null;
            var variants = alternatives.GetValueOrDefault(c.Id);
            alternateCount += variants?.Count ?? 0;
            return new
            {
                chest_id = c.Id, world_xyz = new[] { c.WorldX, c.HeightY, c.WorldZ },
                viewpoint_map_xy = xyView, viewpoint_altitude_above_chest_meters = cp.ViewpointAltitudeAboveChestMeters,
                under_canopy = canopy.GetValueOrDefault(c.Id, ov?.UnderCanopy == true),
                exit_policy = cp.ExitPolicy.ToString(), standing_z_meters = Math.Round(standing, 2),
                touchdown_floor_z = touchdownFloor,
                safe_dismount_radii = safeDismountRadii,
                approach_viewpoints = variants
            };
        }).ToArray();
        var payload = new
        {
            schema_version = 1, map_id = map, source_config_sha256 = ConfigHash(source),
            atlas = new { revision = Revision(atlas), width = atlas.Width, height = atlas.Height, meters_per_pixel = atlas.MetersPerPixel },
            teleports, caves, chests, leg_nodes = nodes,
            leg_ceilings = ceilings.OrderBy(p => p.Key).Select(p => new object[] { p.Key.A, p.Key.B, p.Value })
        };
        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
        var baked = ParseJson(json, map);
        var offline = new ChestRoutePlanner([config], settings, new Dictionary<string, ChestBakedStaticNav> { [map] = baked })
        {
            MissingTerrain = (a, b) => throw new InvalidDataException($"Missing terrain {a} -> {b}.")
        };
        Console.WriteLine($"queries={queries} main={mainLegs} recoveryAdded={recoveryLegs} resumeAdded={resumeLegs} " +
            $"nodes={nodes.Count} ceilings={ceilings.Count} alternateViews={alternateCount} touchdownSafe={touchdownEligible}/{chests.Length}");
        Compare("baseline", baseline, offline.BuildSegments(map, atlas, null, []));
        Compare("recovery", recoveries.Select(r => r.Segment).ToArray(),
            recoveries.Select(r => offline.BuildRecoverySegment(map, atlas, null, r.Anchor, r.Ids)
                ?? throw new InvalidDataException("Missing static recovery.")).ToArray());
        Compare("resume", resume, offline.BuildSegments(map, atlas, null, skipped));
        if (!baked.MatchesConfig(File.ReadAllBytes(path))) throw new InvalidDataException("Catalog changed during baking.");
        File.WriteAllText(output, json);
        Console.WriteLine($"PASS map={map} suffixes={suffixes} skipped={skipped.Length} missing=0 output={output}");
        return 0;
    }

    private static void Compare(string scenario, IReadOnlyList<PlannedChestSegment> live,
        IReadOnlyList<PlannedChestSegment> offline)
    {
        if (live.Count != offline.Count) throw new InvalidDataException($"{scenario}: {live.Count} vs {offline.Count} segments.");
        double maxMeters = 0, maxSeconds = 0;
        int count = 0;
        for (int i = 0; i < live.Count; i++)
        {
            var a = live[i];
            var b = offline[i];
            string label = $"{scenario} {a.SegmentId}";
            var p = a.Route.Points;
            var q = b.Route.Points;
            var left = Stops(a);
            var right = Stops(b);
            if (a.SegmentId != b.SegmentId || p[0].Teleport != q[0].Teleport || p[0].Position != q[0].Position ||
                p[0].BossName != q[0].BossName || p.Length != q.Length || left.Length != right.Length ||
                a.DepartureLaunchLiftMeters != b.DepartureLaunchLiftMeters)
                throw new InvalidDataException($"{label}: different segment, takeoff or lengths ({p.Length}/{q.Length}).");
            double meters = 0, up = 0, down = 0;
            for (int k = 0; k < left.Length; k++)
            {
                var x = left[k];
                var y = right[k];
                double diff = x.ViewpointPosition.DistanceTo(y.ViewpointPosition);
                if (x.ChestId != y.ChestId || x.WaypointIndex != y.WaypointIndex || x.ExitPolicy != y.ExitPolicy ||
                    x.ViewpointAltitudeAboveChestMeters != y.ViewpointAltitudeAboveChestMeters || !(diff <= 0.15))
                    throw new InvalidDataException($"{label}: stop {k}, {x.ChestId}/{y.ChestId}, {diff:F4}m.");
                meters = Math.Max(meters, diff);
            }
            for (int k = 0; k < p.Length; k++)
            {
                double x = p[k].AltitudeSeconds, y = q[k].AltitudeSeconds;
                if (p[k].Travel != q[k].Travel || p[k].Kind != q[k].Kind ||
                    !(p[k].Position.DistanceTo(q[k].Position) <= 0.15) || !(Math.Abs(x - y) <= 0.05 + 1e-9))
                    throw new InvalidDataException($"{label}: waypoint {k}, {x}/{y}s.");
                up = Math.Max(up, Math.Abs(Math.Max(0, x) - Math.Max(0, y)));
                down = Math.Max(down, Math.Abs(Math.Min(0, x) - Math.Min(0, y)));
            }
            count += left.Length;
            maxMeters = Math.Max(maxMeters, meters);
            maxSeconds = Math.Max(maxSeconds, Math.Max(up, down));
            if (scenario == "baseline")
                Console.WriteLine($"{label} stops={left.Length} vp={meters:F6}m up={up:F2}s down={down:F2}s");
        }
        Console.WriteLine($"PASS {scenario} segments={live.Count} stops={count} maxVP={maxMeters:F6}m maxTime={maxSeconds:F2}s");
    }
}
