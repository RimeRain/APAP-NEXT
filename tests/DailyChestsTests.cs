using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void DailyChestsLogic()
    {
        DailyChestsLedgerChecks();
        DailyChestsPolicyChecks();
        DailyChestsPlannerChecks();
    }

    private static void DailyChestsLedgerChecks()
    {
        var ledger = new DailyChestLedger();
        var beforeReset = new DateTimeOffset(2026, 12, 19, 3, 59, 59, TimeSpan.FromHours(8));
        var atReset = new DateTimeOffset(2026, 12, 19, 4, 0, 0, TimeSpan.FromHours(8));
        var cyclePrev = ledger.ResolveCycleDate(beforeReset);
        var cycleCurr = ledger.ResolveCycleDate(atReset);
        Check(cyclePrev == new DateOnly(2026, 12, 18), "beijing 03:59:59 belongs to previous game day");
        Check(cycleCurr == new DateOnly(2026, 12, 19), "beijing 04:00:00 starts new game day");

        // Sub-threshold (< 200) Yuni MUST be rejected from recording as collected.
        bool rejectedLowYuni = false;
        try
        {
            var bad = new ChestOutcome(
                ChestOutcomeStatus.CollectedNormal,
                RecoveryHint.InPlaceMounted,
                Reward: new RewardEvidence(RewardKind.Yuni, YuniAmount: 199, ConfirmedAtMs: 1000),
                MinSingleYuniChecked: 200);
            ledger.RecordOutcome("chest-100-100701", cycleCurr, bad, atReset);
        }
        catch (DataError)
        {
            rejectedLowYuni = true;
        }
        Check(rejectedLowYuni, "sub-200 yuni cannot be recorded as collected");

        // Review and Cancelled are NOT completed; CollectedNormal and Empty ARE completed.
        ledger.RecordOutcome("chest-100-100701", cycleCurr,
            new ChestOutcome(ChestOutcomeStatus.Review, RecoveryHint.NearPointMounted, "timeout"), atReset);
        Check(!ledger.IsCompletedForCycle("chest-100-100701", cycleCurr), "review outcome remains resumable");

        var validReward = new RewardEvidence(RewardKind.Yuni, YuniAmount: 240, ConfirmedAtMs: 2000, EvidenceSource: "4k");
        ledger.RecordOutcome("chest-100-100701", cycleCurr,
            new ChestOutcome(ChestOutcomeStatus.CollectedNormal, RecoveryHint.InPlaceMounted, "ok", validReward, 4.2, false, 200),
            atReset.AddSeconds(10));
        Check(ledger.IsCompletedForCycle("chest-100-100701", cycleCurr), "collected normal marks chest completed");
        Check(!ledger.IsCompletedForCycle("chest-100-100701", cyclePrev), "completion isolated per daily cycle");

        // Collected status cannot be downgraded to Empty/Review in the same cycle.
        ledger.RecordOutcome("chest-100-100701", cycleCurr,
            new ChestOutcome(ChestOutcomeStatus.Empty, RecoveryHint.InPlaceMounted, "revisit"), atReset.AddSeconds(30));
        var entry = ledger.GetEntry("chest-100-100701", cycleCurr);
        Check(entry is { Status: ChestOutcomeStatus.CollectedNormal, Attempts: 3 }, "collected entry resists downgrade");

        // Round-trip JSON export/import and corrupt JSON rejection.
        string json = ledger.ExportJson(cycleCurr);
        var restored = new DailyChestLedger();
        restored.ImportJson(json);
        Check(restored.IsCompletedForCycle("chest-100-100701", cycleCurr), "ledger snapshot round-trips");

        bool rejectedCorrupt = false;
        try { restored.ImportJson("{corrupt"); }
        catch (DataError) { rejectedCorrupt = true; }
        Check(rejectedCorrupt, "corrupt ledger JSON throws DataError");
    }

    private static void DailyChestsPolicyChecks()
    {
        var spec = new ChestCheckpointSpec(
            WaypointIndex: 1,
            WaypointId: "seg1-vp-100701",
            ChestId: "chest-100-100701",
            SourceId: 100701,
            MapId: "sprout-valley",
            ChestPosition: new ChestPoint3D(500, 500, 100),
            ViewpointPosition: new WorldPoint(494, 500));

        // 1) Frozen frames never confirm EMPTY.
        var policy = new ChestCheckpointPolicy();
        policy.Begin(spec, 1000);
        var ctx0 = new ChestCheckpointContext("sprout-valley", "seg1", "seg1", 1, spec.WaypointId, spec.ChestId, spec.ViewpointPosition, 0.2);
        var snap1 = new ChestPerceptionSnapshot(10, 1200, 3840, 2160, false, true, true, null, null, [], new RewardEvidence());
        Check(policy.Step(ctx0, snap1).Intent == ChestIntent.WaitNextFrame, "first scan frame waits");

        var ctxLate = ctx0 with { ElapsedSeconds = 3.0 };
        var frozen = snap1 with { FrameSequence = 10, CapturedMs = 4000 };
        var frozenDecision = policy.Step(ctxLate, frozen);
        Check(frozenDecision.Intent == ChestIntent.WaitNextFrame && frozenDecision.Note == "duplicate_frame_ignored",
            "duplicate frame sequence ignored and does not confirm empty");

        var freshLate = snap1 with { FrameSequence = 11, CapturedMs = 4000 };
        var emptyDecision = policy.Step(ctxLate, freshLate);
        Check(emptyDecision.Intent == ChestIntent.Finish && emptyDecision.Outcome?.Status == ChestOutcomeStatus.Empty,
            "fresh scan frames past window confirm empty");

        // 2) Residual pre-F reward is rejected; new post-F >= 200 reward confirms CollectedNormal.
        policy.Begin(spec, 5000);
        var residual = new RewardEvidence(RewardKind.Yuni, YuniAmount: 300, ConfirmedAtMs: 4900, EvidenceSource: "prev");
        var snapPreF = new ChestPerceptionSnapshot(20, 5100, 3840, 2160, true, true, false, null, null, [], residual);
        var pressF = policy.Step(ctx0 with { ElapsedSeconds = 0.1 }, snapPreF);
        Check(pressF.Intent == ChestIntent.PressF, "f prompt visible triggers press F");

        var snapStillResidual = snapPreF with { FrameSequence = 21, CapturedMs = 5400, InteractPromptVisible = false };
        var stillWait = policy.Step(ctx0 with { ElapsedSeconds = 0.4 }, snapStillResidual);
        Check(stillWait.Intent == ChestIntent.WaitNextFrame, "residual pre-F reward rejected");

        var freshReward = new RewardEvidence(RewardKind.Yuni, YuniAmount: 250, ConfirmedAtMs: 5800, EvidenceSource: "curr");
        var snapPaid = snapStillResidual with { FrameSequence = 22, CapturedMs = 5900, Reward = freshReward };
        var collected = policy.Step(ctx0 with { ElapsedSeconds = 0.9 }, snapPaid);
        Check(collected.Intent == ChestIntent.Finish && collected.Outcome?.Status == ChestOutcomeStatus.CollectedNormal,
            "post-F valid >=200 yuni reward confirms normal collection");

        // 3) G06 causal mimic trigger + M3 dismount visual confirmation gate + G09 front-zone attack.
        policy.Begin(spec, 10000);
        var snapAtF = new ChestPerceptionSnapshot(30, 10100, 3840, 2160, true, true, false, null, null, [], new RewardEvidence());
        Check(policy.Step(ctx0 with { ElapsedSeconds = 0.1 }, snapAtF).Intent == ChestIntent.PressF, "mimic flow presses F");

        var hpBar = new ChestDetectionBox(0.5, 0.35, 0.1, 0.02, 0.9);
        var mimicBox = new ChestDetectionBox(0.5, 0.38, 0.12, 0.15, 0.88);
        var snapMimicMounted = new ChestPerceptionSnapshot(31, 10600, 3840, 2160, false, true, false, null, mimicBox, [hpBar], new RewardEvidence());
        var dismount = policy.Step(ctx0 with { ElapsedSeconds = 0.6 }, snapMimicMounted);
        Check(dismount.Intent == ChestIntent.DismountT, "new enemy HP post-F triggers mimic combat and dismount T");

        // Next frame still shows mounted=true within confirm timeout -> MUST wait, NOT double-press T.
        var snapStillMounted = snapMimicMounted with { FrameSequence = 32, CapturedMs = 10900 };
        var waitOffMount = policy.Step(ctx0 with { ElapsedSeconds = 0.9 }, snapStillMounted);
        Check(waitOffMount.Intent == ChestIntent.WaitNextFrame && waitOffMount.Note == "awaiting_dismount_visual_confirm",
            "waits for off-mount visual confirmation instead of double toggling T");

        // Visual off-mount confirmed -> front-zone attack LMB.
        var snapOffMount = snapStillMounted with { FrameSequence = 33, CapturedMs = 11200, MountHudVisible = false };
        var attack = policy.Step(ctx0 with { ElapsedSeconds = 1.2 }, snapOffMount);
        Check(attack.Intent == ChestIntent.AttackLmb, "front-zone mimic attacked after off-mount confirmation");

        // Essence payout finishes mimic chest.
        var essence = new RewardEvidence(RewardKind.Essence, EssenceCount: 1, ConfirmedAtMs: 12000, EvidenceSource: "4k");
        var snapMimicDone = snapOffMount with { FrameSequence = 34, CapturedMs = 12100, Reward = essence };
        var mimicWin = policy.Step(ctx0 with { ElapsedSeconds = 2.1 }, snapMimicDone);
        Check(mimicWin.Intent == ChestIntent.Finish && mimicWin.Outcome is { Status: ChestOutcomeStatus.CollectedMimic, MimicTriggered: true },
            "essence reward finishes mimic chest");
    }

    private static void DailyChestsPlannerChecks()
    {
        // Build a synthetic NavMesh with flat 10m ground and a tall 28m obstacle strip between x=100..160.
        const int gw = 40;
        const float cell = 2f;
        const float xmin = -40f;
        const float zmin = -40f;
        const double scale = 2.0;
        var atlas = new AtlasInfo("sprout-valley", "1", 400, 400, 0.5, HasImage: true);

        byte[] tags = new byte[gw * gw];
        ushort[] gq = new ushort[gw * gw];
        ushort[] oq = new ushort[gw * gw];
        Array.Fill(gq, (ushort)100); // ground = 10.0m
        Array.Fill(oq, (ushort)65535);
        for (int r = 0; r < gw; r++) oq[r * gw + 20] = 280; // 28.0m tall tree canopy barrier along col 20

        byte[] apnv = BuildSyntheticApnv(100, gw, cell, xmin, zmin, 0f, 0.1f, 0f, 0.1f, tags, gq, oq, []);
        var mesh = NavMeshPack.Parse("sprout-valley", apnv, scale, 0, 0);

        // Teleport at (-30, 0) map units -> world X=(200-30)*0.5=85, Y=100.
        // Chest A (regular, perched on a 30m-high platform above 10m ground -> HeightY = 40.0m!)
        // Chest B (regular, at ground 10m)
        // Chest C (SegmentEndTeleport indoor/one-way chest at ground 10m, placed closer to teleport to verify lock-to-tail)
        var tp = new TeleportAnchorConfig("tp-01", -30, 0, ElevationMeters: 10.0);
        var chestA = new ChestCatalogEntry("chest-elevated", 1, "sprout-valley", 0, 40.0, 0, 20, 0);
        var chestB = new ChestCatalogEntry("chest-ground", 2, "sprout-valley", 0, 10.0, 0, 30, 10);
        var chestC = new ChestCatalogEntry("chest-indoor-end", 3, "sprout-valley", 0, 10.0, 0, -10, 0);

        var mapCfg = new ChestMapPlanConfig(
            MapId: "sprout_valley",
            DisplayName: "sprout-valley",
            Teleports: [tp],
            Chests: [chestC, chestA, chestB],
            MustEndSegmentChestIds: ["chest-indoor-end"]);

        var planner = new ChestRoutePlanner([mapCfg]);
        var segments = planner.BuildSegments("sprout-valley", atlas, mesh, []);
        Check(segments.Count == 1, "single teleport with one terminal chest packs into one segment");

        var seg = segments[0];
        var orderedSpecs = seg.CheckpointsByWaypointIndex.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToArray();
        Check(orderedSpecs.Length == 3, "all three chests bound to explicit viewpoint waypoints");
        Check(orderedSpecs[^1].ChestId == "chest-indoor-end" && orderedSpecs[^1].ExitPolicy == ChestExitPolicy.SegmentEndTeleport,
            "SegmentEndTeleport chest locked strictly at segment tail despite being closest to teleport");

        // Elevated chest on 40m shelf MUST keep viewpoint target altitude at 40+4=44m (NOT ground 10+4=14m).
        var elevatedSpec = orderedSpecs.First(s => s.ChestId == "chest-elevated");
        Check(Math.Abs(elevatedSpec.ChestPosition.Z + elevatedSpec.ViewpointAltitudeAboveChestMeters - 44.0) < 0.01,
            "elevated chest viewpoint altitude anchored to chest height + 4m");

        // Takeoff waypoint climbs BEFORE flying over 28m obstacle + 4.5m clearance (climb > 0 at index 0).
        Check(seg.Route.Points[0].Kind == WaypointKind.Takeoff && seg.Route.Points[0].AltitudeSeconds > 2.0,
            "climb-before-fly applied on takeoff waypoint over 3D obstacle canopy");

        // Multiple SegmentEndTeleport chests under the same teleport MUST split into separate segments.
        var chestD = new ChestCatalogEntry("chest-cave-end", 4, "sprout-valley", 0, 10.0, 0, 0, -20);
        var multiTermCfg = mapCfg with
        {
            Chests = [chestA, chestB, chestC, chestD],
            MustEndSegmentChestIds = ["chest-indoor-end", "chest-cave-end"]
        };
        var multiSegs = new ChestRoutePlanner([multiTermCfg]).BuildSegments("sprout-valley", atlas, mesh, []);
        Check(multiSegs.Count >= 2, "two SegmentEndTeleport chests split into distinct segments");
        foreach (var ms in multiSegs)
        {
            var cps = ms.CheckpointsByWaypointIndex.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToArray();
            int termCount = cps.Count(c => c.ExitPolicy == ChestExitPolicy.SegmentEndTeleport);
            Check(termCount <= 1, "at most one terminal chest per segment");
            if (termCount == 1) Check(cps[^1].ExitPolicy == ChestExitPolicy.SegmentEndTeleport, "terminal chest always last in segment");
        }

        // Dynamic recovery segment from an arbitrary teleport anchor builds valid route for remaining chests.
        var recovery = planner.BuildRecoverySegment("sprout-valley", atlas, mesh, new WorldPoint(85, 100), ["chest-ground", "chest-indoor-end"]);
        Check(recovery != null && recovery.CheckpointsByWaypointIndex.Count == 2, "recovery segment built on the fly");

        // Full map config JSON parser preserves overrides, must-end list, and planner defaults.
        const string sampleMapJson = """
        {
          "schema_version": 1,
          "map_id": "sprout_valley",
          "display_name": "sprout-valley",
          "planner_defaults": { "viewpoint_lead_meters": 6.0, "default_viewpoint_altitude_above_chest_meters": 4.0, "max_chests_per_segment": 6 },
          "must_end_segment_chest_ids": ["chest-100-101007"],
          "overrides": [
            { "chest_id": "chest-100-101007", "viewpoint_override_map_xy": [2313.3, -429.1], "viewpoint_altitude_above_chest_meters": 1.5, "force_approach": true, "exit_policy": "SegmentEndTeleport" }
          ],
          "teleports": [{ "name": "tp-01", "map_unit_x": 1686.9, "map_unit_y": -245.2 }],
          "chests": [{ "id": "chest-100-101007", "source_id": 101007, "map_id": "sprout-valley", "world_x": 604.677, "height_y": 106.876, "world_z": -143.37, "map_unit_x": 2315.9, "map_unit_y": -387.6 }]
        }
        """;
        var (parsedCfg, parsedOpts) = ChestCoordinateTransform.ParseMapPlanConfigJson(sampleMapJson);
        Check(parsedCfg.MapId == "sprout-valley" && parsedCfg.Chests.Length == 1 && parsedCfg.MustEndSegmentChestIds?.Length == 1,
            "map plan JSON parsed with normalized map id and terminal chest");
        Check(parsedCfg.Overrides?[0] is { ForceApproach: true, ExitPolicy: ChestExitPolicy.SegmentEndTeleport, ViewpointAltitudeAboveChestMeters: 1.5 },
            "chest override parsed cleanly");
        Check(Math.Abs(parsedOpts.ViewpointLeadMeters - 6.0) < 1e-6, "planner defaults parsed");

        // User physical heuristic: flat +120m direct flight (200m vs TP+80m) stays in 1 segment,
        // while a tall 60m mountain barrier between chests triggers splitting to the second teleport.
        var wideAtlas = new AtlasInfo("sprout-valley", "1", 1000, 1000, 1.0, HasImage: true);
        var tpLeft = new TeleportAnchorConfig("tp-left", -150, 0, ElevationMeters: 10.0);
        var tpRight = new TeleportAnchorConfig("tp-right", 150, 0, ElevationMeters: 10.0);
        var cLeft = new ChestCatalogEntry("c-left", 10, "sprout-valley", 0, 10.0, 0, -130, 0);
        var cRight = new ChestCatalogEntry("c-right", 11, "sprout-valley", 0, 10.0, 0, 70, 0); // 200m direct from cLeft vs 80m from tpRight
        var pairCfg = new ChestMapPlanConfig("sprout-valley", "sprout-valley", [tpLeft, tpRight], [cLeft, cRight]);

        // Flat terrain (no tall obstacle): 200m direct (~16s) beats 10.5s TP + 80m (~6.4s) = 16.9s -> 1 segment!
        var flatSegs = new ChestRoutePlanner([pairCfg]).BuildSegments("sprout-valley", wideAtlas, null, []);
        Check(flatSegs.Count == 1 && flatSegs[0].CheckpointsByWaypointIndex.Count == 2,
            "flat 200m direct flight beats teleport+80m and chains into one segment");

        // Tall 70m obstacle barrier sitting between cLeft and cRight (around mx=0 -> col=20 on a 40-cell mesh):
        // Direct flight must climb +64.5m and descend -64.5m (~18s extra!) -> switches to tpRight -> 2 segments!
        ushort[] tallOq = new ushort[gw * gw];
        Array.Fill(tallOq, (ushort)65535);
        for (int r = 0; r < gw; r++) tallOq[r * gw + 20] = 800; // 80.0m barrier along wx=0 (mx=0)
        byte[] wallApnv = BuildSyntheticApnv(100, gw, 10f, -200f, -200f, 0f, 0.1f, 0f, 0.1f, tags, gq, tallOq, []);
        var barrierMesh = NavMeshPack.Parse("sprout-valley", wallApnv, 1.0, 0, 0);
        var barrierSegs = new ChestRoutePlanner([pairCfg]).BuildSegments("sprout-valley", wideAtlas, barrierMesh, []);
        Check(barrierSegs.Count == 2, "tall 3D obstacle barrier makes teleport faster and splits into two segments");

        // Arrival descent at a low chest MUST NOT be cancelled out by subsequent departure climb toward a high chest.
        var tpValley = new TeleportAnchorConfig("tp-valley", -100, 0, ElevationMeters: 10.0);
        var chestLow = new ChestCatalogEntry("c-low", 21, "sprout-valley", 0, 10.0, 0, -40, 0);
        var chestHigh = new ChestCatalogEntry("c-high", 22, "sprout-valley", 0, 45.0, 0, 10, 0);
        var lowToHighCfg = new ChestMapPlanConfig("sprout-valley", "sprout-valley", [tpValley], [chestLow, chestHigh]);
        var lowToHighSegs = new ChestRoutePlanner([lowToHighCfg]).BuildSegments("sprout-valley", wideAtlas, null, []);
        Check(lowToHighSegs.Count == 1, "low-to-high pair stays in one segment");
        var lhSeg = lowToHighSegs[0];
        var lowEntry = lhSeg.CheckpointsByWaypointIndex.Single(kv => kv.Value.ChestId == "c-low");
        var highEntry = lhSeg.CheckpointsByWaypointIndex.Single(kv => kv.Value.ChestId == "c-high");
        Check(lhSeg.Route.Points[lowEntry.Key].AltitudeSeconds <= 0,
            "low chest viewpoint never mixes positive next-leg climb into its arrival altitude command");
        Check(highEntry.Key == lowEntry.Key + 2 && lhSeg.Route.Points[lowEntry.Key + 1].AltitudeSeconds > 2.0,
            "dedicated unbound climb waypoint inserted after low chest viewpoint before flying to high chest");
        double arrivedLowZ = ChestFlightMath.ArrivalZ(10.0, lhSeg.Route.Points.AsSpan(0, lowEntry.Key + 1), new ChestHandoffOptions());
        double arrivedHighZ = ChestFlightMath.ArrivalZ(10.0, lhSeg.Route.Points.AsSpan(0, highEntry.Key + 1), new ChestHandoffOptions());
        Check(Math.Abs(arrivedLowZ - 14.0) < 1.0 && Math.Abs(arrivedHighZ - 49.0) < 1.5,
            "ChestFlightMath.ArrivalZ matches both low chest (+4m) and high chest (+4m) viewpoints");
    }
}
