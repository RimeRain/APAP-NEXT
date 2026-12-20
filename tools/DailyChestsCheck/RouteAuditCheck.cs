using System.Text.Json;
using System.Text.Json.Nodes;
using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;
using static Apap.Plugins.DailyChests.ChestCoordinateTransform;

internal static class CheckInput
{
    public static bool IsInputError(Exception e) => e is ArgumentException or IOException or InvalidDataException
        or UnauthorizedAccessException or JsonException or DataError or KeyNotFoundException or InvalidOperationException
        or FormatException or OverflowException or OpenCvSharp.OpenCVException or DllNotFoundException;

    public static Dictionary<string, string> Options(string[] args, params string[] extra)
    {
        if (args.Length < 2 || args[1].StartsWith("--") || args.Length % 2 != 0)
            throw new ArgumentException("Expected an input followed by option/value pairs.");
        Dictionary<string, string> result = [];
        for (int i = 2; i < args.Length; i += 2)
        {
            string key = args[i];
            if (key is not ("--config" or "--data-root") && !extra.Contains(key) ||
                args[i + 1].StartsWith("--") || !result.TryAdd(key, args[i + 1]))
                throw new ArgumentException($"Invalid or duplicate option: {key}");
        }
        result.TryAdd("--data-root", Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "APAP-NEXT"));
        return result;
    }

    public static string? Content(params string[] parts)
    {
        foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string path = Path.Combine(dir.FullName, "content", "games", "azur-promilia", Path.Combine(parts));
                if (Directory.Exists(path) || File.Exists(path)) return path;
            }
        return null;
    }

    public static string? ConfigPath(Dictionary<string, string> options, string? mapId)
    {
        if (options.TryGetValue("--config", out var path)) return path;
        if (mapId == null) return null;
        string name = $"{mapId}.chests.json";
        string local = Path.Combine(options["--data-root"], "daily-chests", name);
        return File.Exists(local) ? local : Content("daily-chests", name);
    }

    public static (AtlasInfo Atlas, string? Image) ActiveMap(string root, string mapId)
    {
        string directory = Path.Combine(root, "maps", mapId);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "active.json")));
        var data = doc.RootElement.GetProperty("data");
        if (NormalizeMapId(data.GetProperty("id").GetString() ?? "") != mapId ||
            data.GetProperty("width").GetInt32() <= 0 || data.GetProperty("height").GetInt32() <= 0 ||
            !(data.GetProperty("metersPerPixel").GetDouble() > 0))
            throw new InvalidDataException("Invalid atlas metadata or map ID mismatch.");
        var atlas = data.Deserialize<AtlasInfo>(JsonSerializerOptions.Web)!;
        string? image = doc.RootElement.TryGetProperty("image", out var file) ? file.GetString() : null;
        return (atlas, image == null ? null : Path.Combine(directory, image));
    }

    public static string ChestText(ChestCatalogEntry? chest) => chest == null
        ? "chest_id=n/a world=(n/a,n/a,n/a)"
        : $"chest_id={chest.Id} world=({chest.WorldX},{chest.HeightY},{chest.WorldZ})";
}

internal static class RouteAuditCheck
{
    public const string Usage = "DailyChestsCheck --audit-routes <mapId> [--config <chests.json>] [--data-root <root>] [--no-nav] [--baked <baked.json>] [--json <out.json>]";

    private sealed record Finding(string Severity, string Message, string? SegmentId, string? ChestId,
        double? WorldX, double? HeightY, double? WorldZ);

    // The production parser rejects overlaps. Keep exclusions authoritative in the audit copy only.
    private static string ReadCatalog(JsonObject source, HashSet<string> overlaps)
    {
        if (source["excluded_chest_ids"] is not JsonArray excluded || source["cave_chains"] is not JsonArray caves)
            return source.ToJsonString();
        var ids = excluded.Select(id => id?.GetValue<string>()).ToHashSet();
        foreach (var cave in caves.ToArray())
        {
            if (cave?["steps"] is not JsonArray steps || steps.Count == 0) continue;
            foreach (var step in steps.ToArray())
            {
                if (step?["chest_id"]?.GetValue<string>() is not { } id || !ids.Contains(id)) continue;
                overlaps.Add(id);
                steps.Remove(step);
            }
            if (steps.Count == 0) caves.Remove(cave);
        }
        return source.ToJsonString();
    }

    public static int Run(string[] args)
    {
        var tokens = args.ToList();
        bool noNav = tokens.Remove("--no-nav");
        var options = CheckInput.Options([.. tokens], "--json", "--baked");
        string mapId = NormalizeMapId(args[1]);
        string root = options["--data-root"];
        string path = CheckInput.ConfigPath(options, mapId) ?? throw new FileNotFoundException($"No config for {mapId}.");
        var (atlas, _) = CheckInput.ActiveMap(root, mapId);
        var mesh = noNav ? null : NavMeshPack.TryLoadForMap(root, mapId);
        string local = Path.Combine(root, "daily-chests", $"{mapId}.baked.json");
        string bakedPath = options.GetValueOrDefault("--baked") ??
            (options.ContainsKey("--config") ? StaticBakeCheck.DefaultPath(path, mapId) :
                File.Exists(local) ? local : CheckInput.Content("daily-chests", $"{mapId}.baked.json") ??
                    StaticBakeCheck.DefaultPath(path, mapId));
        ChestBakedStaticNav? baked = null;
        if (noNav || options.ContainsKey("--baked") || File.Exists(bakedPath))
            baked = ChestBakedStaticNav.ParseJson(File.ReadAllText(bakedPath), mapId);
        var source = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new InvalidDataException(path);
        HashSet<string> overlaps = [];
        var (config, settings) = ParseMapPlanConfigJson(ReadCatalog(source, overlaps));
        if (config.MapId != mapId) throw new InvalidDataException("Config map ID mismatch.");
        var catalog = config.Chests.ToDictionary(c => c.Id);
        var excluded = catalog.Keys.Intersect(config.ExcludedChestIds ?? []).Count();
        List<Finding> findings = [];
        void Report(string severity, string message, string? segment = null, string? id = null)
        {
            var c = id == null ? null : catalog.GetValueOrDefault(id);
            findings.Add(new(severity, message, segment, id, c?.WorldX, c?.HeightY, c?.WorldZ));
        }

        foreach (var id in overlaps) Report("WARN", "Excluded chest in cave chain, omitted from audit.", id: id);
        if (baked != null)
            StaticBakeCheck.CheckSource(baked, atlas, File.ReadAllBytes(path), message => Report("WARN", message));
        if (mesh == null && baked != null)
        {
            foreach (var tp in config.Teleports)
                if (!baked.TryGetTeleportElevation(tp.Name, out _)) Report("WARN", $"Missing baked teleport {tp.Name}.");
            foreach (var chest in catalog.Values.Where(c => !(config.ExcludedChestIds ?? []).Contains(c.Id)))
                if (!baked.TryGetChest(chest.Id, out var row) || row.StandingZ == null)
                    Report("WARN", "Missing baked chest or standing elevation.", id: chest.Id);
        }
        if (mesh == null && baked == null) Report("WARN", "NavMeshPack unavailable. Terrain checks degraded.");

        // Without an entry height the planner cannot construct a cave. Do not route its chests outdoors.
        foreach (var cave in config.CaveChains ?? [])
        {
            var entry = MapUnitsToWorld(atlas, cave.EntryMapXY[0], cave.EntryMapXY[1]);
            if (cave.EntryElevationMeters != null || mesh == null && baked?.TryGetCaveEntryElevation(cave.Id, out _) == true ||
                mesh?.TryGroundHeight(atlas, entry, out float ground) == true && float.IsFinite(ground)) continue;
            foreach (var step in cave.Steps)
                Report("WARN", "Cave entry height unavailable. Chest not audited.", cave.Id, step.ChestId);
            config = config with
            {
                CaveChains = config.CaveChains!.Except([cave]).ToArray(),
                ExcludedChestIds = [.. config.ExcludedChestIds ?? [], .. cave.Steps.Select(s => s.ChestId)]
            };
        }

        var planner = new ChestRoutePlanner([config], settings, baked == null ? null :
            new Dictionary<string, ChestBakedStaticNav> { [mapId] = baked })
        {
            MissingTerrain = (a, b) => Report("ERROR", $"Missing baked leg {a} -> {b}.")
        };
        var segments = planner.BuildSegments(mapId, atlas, mesh, []);
        var zones = config.BossAvoidZones ?? [];
        bool Inside(WorldPoint position, BossAvoidZoneConfig zone) =>
            position.DistanceTo(MapUnitsToWorld(atlas, zone.MapUnitX, zone.MapUnitY)) <
                (zone.RadiusMeters ?? settings.DefaultBossAvoidRadiusMeters);

        var starts = new Dictionary<WorldPoint, (string Name, string Label)>();
        for (int i = 0; i < config.Teleports.Length; i++)
        {
            var tp = config.Teleports[i];
            var landing = MapUnitsToWorld(atlas, tp.EffectiveLandingMapUnitX, tp.EffectiveLandingMapUnitY);
            string? label = source["teleports"]![i]!["label"]?.GetValue<string>();
            starts[landing] = (tp.Name, string.IsNullOrWhiteSpace(label) ? tp.Name : label);
            if (tp.BossName == null) continue;
            var first = segments.FirstOrDefault(s => s.Route.Points[0].Position == landing);
            string? id = first?.CheckpointsByWaypointIndex.MinBy(p => p.Key).Value.ChestId;
            if (tp.ElevationMeters == null && !(mesh == null && baked?.TryGetTeleportElevation(tp.Name, out _) == true) &&
                !(mesh?.TryGroundHeight(atlas, landing, out float g) == true && float.IsFinite(g)))
                Report("ERROR", $"{tp.Name} landing has no elevation or ground.", first?.SegmentId, id);
            foreach (var zone in zones.Where(z => Inside(landing, z)))
                Report("ERROR", $"{tp.Name} landing inside {zone.Name}.", first?.SegmentId, id);
        }

        var rows = segments.Select(segment =>
        {
            var points = segment.Route.Points;
            string sid = segment.SegmentId;
            var start = starts[points[0].Position];
            var checkpoints = segment.CheckpointsByWaypointIndex.Values.OrderBy(c => c.WaypointIndex).ToArray();
            int? entry = segment.TouchdownResetsByWaypointIndex?.Keys.Min();
            bool cave = entry.HasValue, climbed = false;
            double distance = 0, up = 0, down = 0;
            for (int i = 0; i < points.Length; i++)
            {
                if (i > 0) distance += points[i - 1].Position.DistanceTo(points[i].Position);
                double seconds = points[i].AltitudeSeconds;
                up += Math.Max(0, seconds);
                down += Math.Max(0, -seconds);
                if (Math.Abs(seconds) < 20 && !(i > entry && seconds > 0)) continue;
                var next = checkpoints.FirstOrDefault(c => c.WaypointIndex >= i) ?? checkpoints[^1];
                if (Math.Abs(seconds) >= 20)
                    Report("WARN", $"Waypoint {i} altitude command {seconds:F2}s.", sid, next.ChestId);
                if (i > entry && seconds > 0)
                {
                    climbed = true;
                    Report("ERROR", $"Waypoint {i} cave climb {seconds:F2}s.", sid, next.ChestId);
                }
            }
            var views = checkpoints.Select(cp =>
            {
                var c = catalog[cp.ChestId];
                double meters = cp.ViewpointPosition.DistanceTo(cp.ChestPosition.ToWorld2D());
                double altitude = c.HeightY + cp.ViewpointAltitudeAboveChestMeters;
                if (meters is < 5.5 or > 22)
                    Report("WARN", $"Viewpoint too {(meters < 5.5 ? "close" : "far")} ({meters:F2}m).", sid, c.Id);
                foreach (var zone in zones)
                    if (Inside(cp.ViewpointPosition, zone) &&
                        altitude >= zone.ElevationMeters - (zone.ClearanceBelowMeters ?? settings.DefaultBossAvoidClearanceBelowMeters) &&
                        altitude <= zone.ElevationMeters + (zone.ClearanceAboveMeters ?? settings.DefaultBossAvoidClearanceAboveMeters))
                        Report("ERROR", $"Viewpoint inside {zone.Name} at {altitude:F2}m.", sid, c.Id);
                return new { chestId = c.Id, c.WorldX, c.HeightY, c.WorldZ, cp.WaypointIndex,
                    cp.ViewpointPosition, distanceMeters = meters, altitude, exitPolicy = cp.ExitPolicy.ToString() };
            }).ToArray();
            return new { segmentId = sid, start.Name, start.Label, type = points[0].BossName == null ? "NODE" : "BOSS",
                chests = views.Length, waypoints = points.Length, distanceMeters = distance,
                ascentSeconds = up, descentSeconds = down, cave, noClimbAfterEntry = cave ? !climbed : (bool?)null, views };
        }).ToArray();

        double total = rows.Sum(r => r.distanceMeters);
        var summary = new
        {
            mapId, totalChests = catalog.Count, excluded, active = catalog.Count - excluded,
            planned = rows.Sum(r => r.chests), segments = rows.Length,
            nodeSegments = rows.Count(r => !r.cave && r.type == "NODE"),
            bossSegments = rows.Count(r => !r.cave && r.type == "BOSS"),
            caveSegments = rows.Count(r => r.cave), bossAnchors = config.Teleports.Count(t => t.BossName != null),
            distanceMeters = total, distanceKm = total / 1000, navMesh = mesh != null,
            errors = findings.Count(f => f.Severity == "ERROR"), warnings = findings.Count(f => f.Severity == "WARN")
        };
        Console.WriteLine($"mapId={mapId} total={catalog.Count} excluded={excluded} active={summary.active} " +
            $"planned={summary.planned} segments={rows.Length} node={summary.nodeSegments} boss={summary.bossSegments} " +
            $"cave={summary.caveSegments} bossAnchors={summary.bossAnchors} distance={total:F2}m ({total / 1000:F3}km)");
        Console.WriteLine("Segment                  Start          Type  Boxes  WP   Meters    Up(s)  Down(s) Cave NoClimb Label");
        foreach (var r in rows)
            Console.WriteLine($"{r.segmentId,-24} {r.Name,-14} {r.type,-5} {r.chests,5} {r.waypoints,3} " +
                $"{r.distanceMeters,8:F2} {r.ascentSeconds,7:F2} {r.descentSeconds,8:F2} " +
                $"{(r.cave ? "yes" : "no"),4} {(r.cave ? r.noClimbAfterEntry == true ? "yes" : "NO" : "-"),7} {r.Label}");
        foreach (var f in findings)
            Console.WriteLine($"{f.Severity} {f.SegmentId ?? "-"} {f.Message} " +
                CheckInput.ChestText(f.ChestId == null ? null : catalog.GetValueOrDefault(f.ChestId)));
        Console.WriteLine($"warnings={summary.warnings} errors={summary.errors}");
        if (options.TryGetValue("--json", out var output))
        {
            if (new[] { path, bakedPath }.Any(input => Path.GetFullPath(output).Equals(Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Output must differ from the catalog.");
            File.WriteAllText(output, JsonSerializer.Serialize(new { summary, segments = rows, findings },
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        }
        return summary.errors == 0 ? 0 : 1;
    }
}
