using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

/// <summary>
/// Resolves local read-only config, ONNX model, and 4K template assets and assembles
/// a fully isolated DailyChestsActivity without leaking resources on partial initialization failure.
/// </summary>
public static class DailyChestsFactory
{
    public static IActivity Create(
        GameSession game,
        AtlasInfo atlas,
        string contentRoot,
        string userDataRoot,
        IDailyChestLedger ledger,
        DailyChestsCombatBridge combatBridge,
        TurnCalibration? turnCalibration = null,
        DateTimeOffset? utcNow = null)
    {
        string mapId = ChestCoordinateTransform.NormalizeMapId(atlas.Id);
        string? configPath = FirstExisting(
            Path.Combine(userDataRoot, "daily-chests", $"{mapId}.chests.json"),
            Path.Combine(contentRoot, "games", "azur-promilia", "daily-chests", $"{mapId}.chests.json"));
        if (configPath == null)
            throw new DataError("dailyChests.configMissing");

        string? modelPath = FirstExisting(
            Path.Combine(userDataRoot, "daily-chests", "best.onnx"),
            Path.Combine(contentRoot, "games", "azur-promilia", "daily-chests", "best.onnx"));
        if (modelPath == null)
            throw new DataError("dailyChests.modelMissing");

        string? templateDir = FirstExistingDirectory(
            Path.Combine(userDataRoot, "daily-chests", "templates", "zh-CN"),
            Path.Combine(contentRoot, "games", "azur-promilia", "daily-chests", "templates", "zh-CN"));
        if (templateDir == null)
            throw new DataError("dailyChests.templatesMissing");

        string configJson = File.ReadAllText(configPath);
        var (mapConfig, plannerOptions) = ChestCoordinateTransform.ParseMapPlanConfigJson(configJson);

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var cycleDate = ledger.ResolveCycleDate(now);
        var completed = ledger.CompletedChestIds(cycleDate);

        var planner = new ChestRoutePlanner([mapConfig], plannerOptions);
        var planned = planner.BuildSegments(mapId, atlas, game.NavMesh, completed);
        var sharedSegments = new List<PlannedChestSegment>(planned);

        // Provide consistent takeoff ground elevation matching planner teleports (falls back to NavMeshPack).
        var tpElevations = new Dictionary<WorldPoint, double>();
        foreach (var tp in mapConfig.Teleports)
        {
            if (tp.ElevationMeters is { } elev && double.IsFinite(elev))
                tpElevations[ChestCoordinateTransform.MapUnitsToWorld(atlas, tp.MapUnitX, tp.MapUnitY)] = elev;
        }

        ChestPerceptionEngine? vision = null;
        ChestHandoffController? handoff = null;
        try
        {
            if (Environment.GetEnvironmentVariable("APAP_MIMIC_SANDBOX") == "1")
            {
                vision = new ChestPerceptionEngine(new ChestVisionOptions(modelPath, templateDir) { MimicConfidence = 0.45 });
                return new MimicSandboxActivity(game, atlas, vision, new ChestHandoffOptions { Flight = plannerOptions }, turnCalibration, combatBridge);
            }
            vision = new ChestPerceptionEngine(new ChestVisionOptions(modelPath, templateDir));
            var policy = new ChestCheckpointPolicy();
            var handoffOptions = new ChestHandoffOptions
            {
                Flight = plannerOptions,
                LaunchLiftMeters = plannerOptions.TakeoffInitialLiftMeters,
                MinForwardMs = 180,
                TakeoffGroundZ = seg =>
                {
                    if (seg.Route.Points.Length == 0) return null;
                    var p0 = seg.Route.Points[0].Position;
                    foreach (var kv in tpElevations)
                        if (kv.Key.DistanceTo(p0) < 1.0) return kv.Value;
                    return game.NavMesh?.TryGroundHeight(atlas, p0, out float g) == true ? g : null;
                }
            };
            handoff = new ChestHandoffController(game, atlas, sharedSegments, vision, policy, handoffOptions, turnCalibration);
            return new DailyChestsActivity(game, atlas, sharedSegments, handoff, ledger, now, planner, combatBridge);
        }
        catch
        {
            if (handoff != null) handoff.Dispose();
            else vision?.Dispose();
            throw;
        }
    }

    private static string? FirstExisting(params string[] paths)
    {
        foreach (string p in paths)
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
        return null;
    }

    private static string? FirstExistingDirectory(params string[] paths)
    {
        foreach (string p in paths)
            if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p)) return p;
        return null;
    }
}
