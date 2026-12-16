using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FusionStage1Checks()
    {
        // Wide-range online yaw sensitivity learner converges in 2 turns and rejects wrong-sign noise.
        var learner = new YawSensitivityLearner(initialPixelsPerDegree: 3.2);
        Check(!learner.IsCalibrated, "uncalibrated before samples");

        // Opposite-sign turn rejected.
        learner.RecordTurn(120, 10, 1000);
        Check(!learner.ObserveBearing(5, 1300), "opposite-sign delta rejected");

        // Too-small pixel turn rejected.
        learner.RecordTurn(10, 10, 2000);
        Check(!learner.ObserveBearing(20, 2300), "too-small pixel turn rejected");
        learner.ResetAnchor();

        // High-DPI true sensitivity = 24 px/deg (7.5x above initial 3.2).
        learner.RecordTurn(240, 10, 3000);
        Check(learner.ObserveBearing(20, 3300), "first high-dpi sample accepted (24 px/deg)");
        Check(!learner.IsCalibrated, "needs at least 2 samples to be calibrated");

        learner.RecordTurn(240, 20, 4000);
        Check(learner.ObserveBearing(30, 4300), "second high-dpi sample accepted");
        Check(learner.IsCalibrated, "calibrated after 2 consistent turns");
        Check(Math.Abs(learner.PixelsPerDegree - 24.0) < 2.0, $"converged across 7.5x sensitivity gap (got {learner.PixelsPerDegree:F2})");

        // Wrap-around across 350 -> 5 degrees (+15 deg) with 360 px => 24 px/deg.
        learner.ResetAnchor();
        learner.RecordTurn(360, 350, 5000);
        Check(learner.ObserveBearing(5, 5300), "wrap-around heading delta handled");
        Check(Math.Abs(learner.PixelsPerDegree - 24.0) < 1.5, $"wrap-around preserves calibration (got {learner.PixelsPerDegree:F2})");

        // Outlier rejection: single 2x glitch should not destabilize robust median.
        learner.RecordTurn(480, 5, 6000);
        learner.ObserveBearing(15, 6300);
        Check(Math.Abs(learner.PixelsPerDegree - 24.0) < 1.5, $"median resists single outlier (got {learner.PixelsPerDegree:F2})");

        // Out-of-bounds initial prior falls back to safe default prior.
        var fallback = new YawSensitivityLearner(initialPixelsPerDegree: 0.2);
        Check(Math.Abs(fallback.PixelsPerDegree - YawSensitivityLearner.DefaultPrior) < 1e-6, "invalid prior falls back to default");

        // Stage 2: Space / Ctrl dual-keycap flight posture detection (pure pixel span, zero OpenCV).
        Check(!FlightKeycapDetector.IsAirborne(ReadOnlySpan<byte>.Empty, 1920, 1080, 1920 * 4, 4), "empty buffer rejected");
        const int w = 1920, h = 1080, stride = w * 4;
        var bgra = new byte[h * stride];
        Check(!FlightKeycapDetector.IsAirborne(bgra, w, h, stride, 4), "blank ground frame is not airborne");

        static void PaintPill(byte[] buf, int s, int x0, int y0, int x1, int y1)
        {
            int mx = Math.Max(1, (x1 - x0) / 4);
            int my = Math.Max(1, (y1 - y0) / 4);
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int idx = y * s + x * 4;
                // ~75% bright white pill background, ~25% dark glyph interior
                bool glyph = x >= x0 + mx && x < x1 - mx && y >= y0 + my && y < y1 - my;
                byte v = glyph ? (byte)60 : (byte)238;
                buf[idx] = v; buf[idx + 1] = v; buf[idx + 2] = v; buf[idx + 3] = 255;
            }
        }

        // Only top pill (Space) present -> not airborne (requires both Space and Ctrl pills).
        PaintPill(bgra, stride, 1792, 603, 1859, 624);
        Check(!FlightKeycapDetector.IsAirborne(bgra, w, h, stride, 4), "single pill alone is not airborne");

        // Both Space and Ctrl pills present -> airborne detected.
        PaintPill(bgra, stride, 1836, 639, 1861, 662);
        Check(FlightKeycapDetector.IsAirborne(bgra, w, h, stride, 4), "dual Space/Ctrl pills detected as airborne");

        // Stage 3: Proportional 1920x1080 baseline scaling across 720p, 1440p, and 4K.
        foreach (var (rw, rh, label) in new[] { (1280, 720, "720p"), (2560, 1440, "1440p"), (3840, 2160, "4K") })
        {
            double sc = rh / 1080.0;
            int rs = rw * 4;
            var buf = new byte[rh * rs];
            Check(!FlightKeycapDetector.IsAirborne(buf, rw, rh, rs, 4), $"{label} blank frame is ground");
            PaintPill(buf, rs, rw - (int)Math.Round((1920 - 1792) * sc), (int)Math.Round(603 * sc),
                rw - (int)Math.Round((1920 - 1859) * sc), (int)Math.Round(624 * sc));
            PaintPill(buf, rs, rw - (int)Math.Round((1920 - 1836) * sc), (int)Math.Round(639 * sc),
                rw - (int)Math.Round((1920 - 1861) * sc), (int)Math.Round(662 * sc));
            Check(FlightKeycapDetector.IsAirborne(buf, rw, rh, rs, 4), $"{label} scaled Space/Ctrl pills detected");
        }

        // Stage 4: Default minimap mode is Fast (Scheme F); Precision (Scheme D) is opt-in only.
        Check(default(MiniLocateMode) == MiniLocateMode.Fast, "default minimap locate mode is Fast (Scheme F)");

        // Stage 4: World buoy 1080p-anchored inscribed ellipse (720p-4K), soft rank, and Stage-2 margin gate.
        foreach (var (rw, rh, label) in new[] { (1280, 720, "720p"), (1920, 1080, "1080p"), (2560, 1440, "1440p"), (3840, 2160, "4K") })
        {
            Check(WorldBuoyMath.InWorldBuoyEllipse(rw * 0.5, rh * (555.0 / 1080.0), rw, rh),
                $"{label} ellipse center is inside");
            Check(!WorldBuoyMath.InWorldBuoyEllipse(rw * 0.05, rh * 0.05, rw, rh),
                $"{label} minimap corner is excluded from world buoy ellipse");
            Check(!WorldBuoyMath.InWorldBuoyEllipse(rw * 0.5, rh * 0.96, rw, rh),
                $"{label} bottom HUD bar is excluded from world buoy ellipse");
        }
        double goodRank = WorldBuoyMath.RankPurpleCandidate(65, 10, 10, 50, 110);
        double badRank = WorldBuoyMath.RankPurpleCandidate(420, 40, 12, 8, 20);
        Check(goodRank < badRank, "compact sharp purple buoy outranks large blurry blob");

        Check(WorldBuoyMath.PassesStage2Gate(0.02f, 0.92f, 0.04f, 0.02f, expectEgg: false,
            out float sc1, out float mg1) && sc1 >= 0.9f && mg1 >= 0.85f,
            "high-confidence high-margin special Kibo passes Stage-2 gate");
        Check(!WorldBuoyMath.PassesStage2Gate(0.35f, 0.60f, 0.03f, 0.02f, expectEgg: false,
            out _, out _),
            "low-margin ambiguous cross-class candidate rejected by Stage-2 gate");
        Check(!WorldBuoyMath.PassesStage2Gate(0.91f, 0.04f, 0.03f, 0.02f, expectEgg: false,
            out _, out _),
            "wrong argmax class rejected by Stage-2 mutual-exclusion gate");

        // P0-1: Versioned map scale & teleport anchor contract.
        Check(MapIdCatalog.Normalize("sprout_valley") == "sprout-valley", "legacy sprout_valley normalizes to sprout-valley");
        Check(MapIdCatalog.Normalize("felis") == "felis", "felis normalizes to felis");
        Check(MapIdCatalog.Normalize("unknown-map") is null, "unknown map ID is rejected");

        const string sampleMapJson = """
            {
              "maps": {
                "sprout_valley": {
                  "city_id": 100,
                  "area_id": 100000,
                  "map_size_px": [8192.0, 8192.0],
                  "map_offset_world": [11.0, -44.0],
                  "scene_size_m": [2100.0, 2100.0],
                  "px_per_meter_x": 3.900952,
                  "px_per_meter_z": 3.900952,
                  "north_angle_deg": 0,
                  "teleports": [
                    { "mark_id": 1, "name": "CenterTP", "kind": "teleport", "mark_type": 1, "cross_map": false, "target_city_id": 100, "icon_map_x": 0.0, "icon_map_y": 0.0, "icon_world_y_alt": 120.5 },
                    { "mark_id": 2, "name": "CrossTP", "kind": "teleport", "mark_type": 2, "cross_map": true, "target_city_id": 101, "icon_map_x": 100.0, "icon_map_y": -100.0, "icon_world_y_alt": 90.0 }
                  ]
                }
              }
            }
            """;
        Check(MapScaleContract.TryParseV91Json(sampleMapJson, "sprout-valley", "1", out var mapContract, out _) &&
              mapContract != null, "valid sprout_valley map scale contract parses");
        var sproutAtlas = new AtlasInfo("sprout-valley", "1", 8192, 8192, 0.256348);
        Check(mapContract!.MatchesAtlas(sproutAtlas), "sprout-valley contract matches AtlasInfo");
        Check(!mapContract.MatchesAtlas(sproutAtlas with { Id = "felis" }), "cross-map AtlasInfo rejected");
        Check(!mapContract.MatchesAtlas(sproutAtlas with { Version = "2" }), "mismatched atlas version rejected");
        Check(!mapContract.MatchesAtlas(sproutAtlas with { MetersPerPixel = 0.5 }), "mismatched atlas scale rejected");
        Check(mapContract.SameMapTeleports.Count() == 1 && mapContract.SameMapTeleports.First().MarkId == 1,
            "SameMapTeleports filters out cross-map anchors");

        var centerWorld = mapContract.ToWorldPoint(new CenteredMapPixel(0, 0));
        var backCentered = mapContract.ToCenteredPixel(centerWorld);
        Check(Math.Abs(backCentered.X) < 1e-6 && Math.Abs(backCentered.Y) < 1e-6,
            "centered pixel <-> atlas world meters round-trip is lossless");
        var gameOrigin = mapContract.ToGameWorld(new CenteredMapPixel(0, 0));
        Check(Math.Abs(gameOrigin.X - 11.0) < 1e-6 && Math.Abs(gameOrigin.Z - (-44.0)) < 1e-6,
            "centered origin maps to exact map_offset_world");
        var roundTripWorld = mapContract.ToWorldPoint(mapContract.ToGameWorld(centerWorld));
        Check(centerWorld.DistanceTo(roundTripWorld) < 1e-6, "world <-> game-world round-trip is lossless");
        Check(!MapScaleContract.TryParseV91Json(sampleMapJson, "felis", "1", out _, out var missingErr) &&
              missingErr == "map.entryMissing", "missing requested map entry rejected");

        // P0-2: 2D walkable nav mask validation, SHA-256 check, GroundPlanner integration & flight separation.
        var navAtlas = new AtlasInfo("sprout-valley", "1", 100, 100, 1.0);
        var cells = new byte[100 * 100];
        Array.Fill(cells, (byte)NavCellKind.Ground);
        // Carve a vertical unwalkable barrier at col 50 from row 20..80 (leaving a gap around row 10).
        for (int r = 20; r <= 80; r++) cells[r * 100 + 50] = (byte)NavCellKind.Unwalkable;
        // Mark a road corridor along row 10.
        for (int c = 10; c <= 90; c++) cells[10 * 100 + c] = (byte)NavCellKind.Road;

        string expectedHash = NavMask.ComputeSha256(cells);
        var navMeta = new NavMaskMeta("sprout_valley", 100, 100, 1.0, -50.0, -50.0, 1.0, 0.0, 0.0, expectedHash);
        Check(NavMask.TryCreate(navMeta, cells, out var navMask, out _) && navMask != null,
            "valid 2D nav mask with matching SHA-256 creates cleanly");
        Check(!NavMask.TryCreate(navMeta with { ExpectedSha256 = new string('0', 64) }, cells, out _, out var hashErr) &&
              hashErr == "nav.sha256Mismatch", "tampered SHA-256 rejected");
        Check(!NavMask.TryCreate(navMeta with { Width = 50 }, cells, out _, out var sizeErr) &&
              sizeErr == "nav.sizeMismatch", "dimension/payload size mismatch rejected");

        var groundRoute = new Route("r1", "GroundTest", "sprout-valley", "1", 1,
            [new Waypoint(30, 50), new Waypoint(70, 50)]);
        var groundPlanner = new GroundPlanner(navAtlas, groundRoute, navMask);
        var groundPath = groundPlanner.Connect(groundRoute.Points[0], groundRoute.Points[1]);
        Check(groundPath.Length >= 3, "GroundPlanner detours around unwalkable nav2d barrier");
        bool crossesBarrier = false;
        for (int i = 1; i < groundPath.Length; i++)
            if (!navMask!.SegmentWalkable(groundPath[i - 1], groundPath[i], navAtlas)) crossesBarrier = true;
        Check(!crossesBarrier, "GroundPlanner detour path stays 100% inside walkable nav2d cells");

        // Flight legs must NOT be gated by ground walkability mask.
        var flightRoute = new Route("r2", "FlightTest", "sprout-valley", "1", 1,
            [new Waypoint(30, 50, WaypointKind.Takeoff, Travel: Travel.Ground),
             new Waypoint(70, 50, WaypointKind.Stop, Travel: Travel.Air)],
            Flight: true);
        var flightPlanner = new GroundPlanner(navAtlas, flightRoute, navMask);
        var flightPath = flightPlanner.Connect(flightRoute.Points[0], flightRoute.Points[1]);
        Check(flightPath.Length == 2, "flight leg flies straight over ground unwalkable barrier");

        // P0-3: Read-only elevation reference bilinear sampling & Z-calibration pin lookup.
        const string elevJson = """
            {
              "schema": 2,
              "map_id": "sprout_valley",
              "units_per_meter": 3.900952,
              "climb_speed_mps": 7.6923,
              "descent_speed_mps": 7.6923,
              "fast_drop_speed_mps": 49.11,
              "bounds": [-100.0, -100.0, 100.0, 100.0],
              "cols": 2,
              "rows": 2,
              "alt_min": 100.0,
              "alt_max": 300.0,
              "grid": [[100.0, 200.0], [200.0, 300.0]]
            }
            """;
        Check(ElevationReference.TryParseV91Json(elevJson, "sprout-valley", out var elevRef, out _) && elevRef != null,
            "valid schema-2 elevation reference parses");
        double? centerAlt = elevRef!.SampleAtCenteredPixel(new CenteredMapPixel(0, 0));
        Check(centerAlt.HasValue && Math.Abs(centerAlt.Value - 200.0) < 1e-4,
            "bilinear interpolation at elevation grid center returns exact midpoint");
        double? nwAlt = elevRef.SampleAtCenteredPixel(new CenteredMapPixel(-100, 100));
        Check(nwAlt.HasValue && Math.Abs(nwAlt.Value - 100.0) < 1e-4,
            "top-left elevation corner (+MaxY, MinX) maps to row 0 col 0");
        Check(!ElevationReference.TryParseV91Json(elevJson, "felis", out _, out var elevMapErr) &&
              elevMapErr == "elevation.mapMismatch", "cross-map elevation grid rejected");

        const string zcalJson = """
            {
              "schema": "z_cal_pins_v1",
              "map_id": "sprout_valley",
              "units_per_meter": 3.900952,
              "spacing_m": 35.0,
              "max_local_span_m": 0.6,
              "points": [[0.0, 0.0, 150.5], [390.0952, 0.0, 185.0]]
            }
            """;
        Check(ZCalPinTable.TryParseV91Json(zcalJson, "sprout-valley", sproutAtlas, out var pinTable, out _) &&
              pinTable != null && pinTable.Pins.Length == 2, "z_cal_pins_v1 reference table parses");
        var nearest = pinTable!.FindNearest(centerWorld, maxDistanceMeters: 10.0);
        Check(nearest.HasValue && Math.Abs(nearest.Value.Pin.AltitudeMeters - 150.5) < 1e-6 &&
              nearest.Value.DistanceMeters < 0.01, "nearest Z-calibration pin resolves accurately");

        // P1-1: PackFiles whitelist & SHA-256 contract for reference packs and optional map nav/elevation attachments.
        string validHash = new('a', 64);
        var hostVer = new Version(1, 0, 0);
        var refSpec = new PackManifest("ref-pack", "1.0.0", "Ref", "Team", "reference", "azur-promilia", "1.0.0", "sprout-valley",
            new() { ["tables/collectibles.json"] = validHash, ["tables/kibo_eggs.json"] = validHash });
        PackFiles.Validate(refSpec, "azur-promilia", hostVer, "zh-CN");
        Check(PackFiles.Supports("reference"), "reference pack type is supported");

        var mapWithNav = new PackManifest("map-pack", "1.0.0", "Map", "Team", "map", "azur-promilia", "1.0.0", "sprout-valley",
            new() { ["atlas.json"] = validHash, ["atlas.png"] = validHash, ["nav2d.json"] = validHash, ["nav2d.png"] = validHash });
        bool rejectedWithoutGameRule = false;
        try { PackFiles.Validate(mapWithNav, "azur-promilia", hostVer, "zh-CN"); }
        catch (DataError) { rejectedWithoutGameRule = true; }
        Check(rejectedWithoutGameRule, "Core PackFiles rejects game-specific map files without game policy");
        PackFiles.Validate(mapWithNav, "azur-promilia", hostVer, "zh-CN", MapScaleContract.AllowsPackFile);

        bool rejectedTraversal = false;
        try
        {
            var badSpec = refSpec with { Files = new() { ["../escape.json"] = validHash } };
            PackFiles.Validate(badSpec, "azur-promilia", hostVer, "zh-CN");
        }
        catch (DataError) { rejectedTraversal = true; }
        Check(rejectedTraversal, "pack path traversal is strictly rejected");

        bool rejectedOutsideTables = false;
        try
        {
            var badType = refSpec with { Files = new() { ["routes/other.json"] = validHash } };
            PackFiles.Validate(badType, "azur-promilia", hostVer, "zh-CN");
        }
        catch (DataError) { rejectedOutsideTables = true; }
        Check(rejectedOutsideTables, "reference pack rejects files outside tables/");

        // P1-2: Multi-pass greedy longest-match ScriptConverter & TextMatch integration.
        const string sampleDictJson = """
            {
              "schema": 1,
              "name": "test_conv",
              "game_phrases": { "AB": "X", "ABC": "LONG" },
              "passes": [
                { "name": "chars", "map": { "D": "d" } }
              ]
            }
            """;
        Check(ScriptConverter.TryParseJson(sampleDictJson, out var sampleConv, out _) &&
              sampleConv.Convert("ABCD") == "LONGd" && sampleConv.Convert("ABD") == "Xd",
            "ScriptConverter applies greedy longest-match across game_phrases and passes");
        Check(ScriptConverter.Identity.Convert("unchanged") == "unchanged",
            "ScriptConverter.Identity is a no-op");
        Check(!ScriptConverter.TryParseJson("""{"schema":99}""", out _, out var badSchema) &&
              badSchema == "lang.unsupportedSchema", "unsupported script dictionary schema rejected");

        const string twSampleJson = """
            {
              "schema": 1,
              "name": "tw_sample",
              "game_phrases": { "\u522A\u9664\u6A19\u8A18": "\u5220\u9664\u6807\u8BB0" },
              "passes": [
                { "name": "chars", "map": { "\u50B3": "\u4F20", "\u6A19": "\u6807" } }
              ]
            }
            """;
        Check(ScriptConverter.TryParseJson(twSampleJson, out var twConv, out _) && twConv.EntryCount == 3,
            "Traditional-to-Simplified dictionary parses in memory");
        Check(twConv.Convert("\u522A\u9664\u6A19\u8A18") == "\u5220\u9664\u6807\u8BB0",
            "game_phrases converts Traditional UI label to Simplified");
        Check(TextMatch.Accepts("\u522A\u9664\u6A19\u8A18", ["\u5220\u9664\u6807\u8BB0"], converter: twConv),
            "TextMatch.Accepts matches Traditional text via ScriptConverter");

        // P1-3: External reference tables (collectibles, exploration points, Kibo eggs) & track anchor selector.
        const string collectiblesJson = """
            {
              "items": [
                { "id": 10, "name": "OreA", "map_x": 0.0, "map_y": 0.0, "world_y_alt": 120.0 },
                { "id": 11, "name": "OutOfBounds", "map_x": 99999.0, "map_y": 0.0 }
              ]
            }
            """;
        Check(ReferenceTables.TryParseCollectiblesJson(collectiblesJson, sproutAtlas, out var collPts, out _) &&
              collPts.Length == 1 && collPts[0].Category == ReferencePointCategory.Collectible,
            "collectibles table parses and filters out-of-bounds entries");

        const string explorationJson = """
            {
              "maps": {
                "sprout_valley": {
                  "chest": [{ "id": 20, "name": "Chest1", "map_x": 39.00952, "map_y": 0.0 }],
                  "kiboPuzzle": [{ "id": 21, "label": "Puzzle1", "map_x": -39.00952, "map_y": 0.0 }]
                }
              }
            }
            """;
        Check(ReferenceTables.TryParseExplorationJson(explorationJson, sproutAtlas, out var expPts, out _) &&
              expPts.Length == 2 && expPts[0].Category == ReferencePointCategory.Chest &&
              expPts[1].Category == ReferencePointCategory.KiboPuzzle,
            "exploration_points table parses multiple categories for normalized map ID");

        const string eggsJson = """
            {
              "maps": {
                "sprout_valley": {
                  "fixed_kibo_eggs": [{ "id": 30, "name": "Egg1", "map_x": 1950.476, "map_y": 0.0, "world_y_alt": 95.0 }]
                }
              }
            }
            """;
        Check(ReferenceTables.TryParseKiboEggsJson(eggsJson, sproutAtlas, out var eggPts, out _) &&
              eggPts.Length == 1 && eggPts[0].Category == ReferencePointCategory.Egg,
            "kibo_eggs table parses fixed_kibo_eggs entries");

        var allRef = collPts.Concat(expPts).Concat(eggPts).ToArray();
        WorldPoint[] sampleRoute = [centerWorld, new(centerWorld.X + 5, centerWorld.Y), new(centerWorld.X + 10, centerWorld.Y)];
        var chosen = ReferenceTables.SelectTrackAnchor(allRef, sampleRoute, maxRangeMeters: 250.0);
        Check(chosen != null && chosen.Point.Id == 10 && Math.Abs(chosen.CoverageRatio - 1.0) < 1e-6 &&
              chosen.MeanDistanceMeters < 10.0,
            "SelectTrackAnchor chooses highest-coverage lowest-mean-distance reference point");

        // P2: External ONNX model manifest validation, SHA-256 verification, graceful missing degradation, and 1080p ROI scaling.
        Check(ModelCatalog.ValidModelPath("special_kibo_cnn.onnx"), "valid .onnx model path accepted");
        Check(ModelCatalog.ValidModelPath("discovery/world_buoy_cnn_int8.onnx"), "nested .onnx path accepted");
        Check(!ModelCatalog.ValidModelPath("../escape.onnx"), "traversal .onnx path rejected");
        Check(!ModelCatalog.ValidModelPath("model.bin"), "non-onnx model extension rejected");

        byte[] payload = [0x08, 0x01, 0x12, 0x04, 0x41, 0x50, 0x41, 0x50];
        string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));

        string manifestJson = $$"""
            {
              "schema": 1,
              "models": [
                { "id": "special_kibo_cnn", "path": "special_kibo_cnn.onnx", "sha256": "{{sha}}", "size_bytes": {{payload.Length}}, "precision": "fp32", "baseline_height": 1080, "optional": true },
                { "id": "world_buoy_cnn", "path": "world_buoy_cnn.onnx", "sha256": "{{sha}}", "size_bytes": {{payload.Length}}, "precision": "int8", "baseline_height": 1080, "optional": true }
              ]
            }
            """;
        Check(ModelCatalog.TryParseJson(manifestJson, out var modelManifest, out _) && modelManifest != null,
            "valid external ONNX model manifest parses");
        var modelEntry = modelManifest!.Models[0];
        Check(ModelCatalog.VerifyBytes(payload, modelEntry) == ModelVerificationStatus.Verified,
            "listed ONNX model with matching size and SHA-256 verifies in memory");
        Check(ModelCatalog.VerifyBytes([0x08, 0x01, 0x12, 0x04, 0x41, 0x50, 0x41, 0x51], modelEntry) ==
              ModelVerificationStatus.HashMismatch,
            "tampered ONNX model rejected with HashMismatch");
        Check(ModelCatalog.VerifyBytes([0x01, 0x02], modelEntry) == ModelVerificationStatus.SizeMismatch,
            "truncated ONNX model rejected with SizeMismatch");
        Check(ModelCatalog.VerifyBytes(payload, modelEntry with { RelativePath = "../escape.onnx" }) ==
              ModelVerificationStatus.InvalidPath,
            "path-traversal entry rejected with InvalidPath");

        var roi1080 = ModelCatalog.ScaleRoiFrom1080p(1792, 603, 67, 21, 1920, 1080, rightAnchored: true);
        var roi4k = ModelCatalog.ScaleRoiFrom1080p(1792, 603, 67, 21, 3840, 2160, rightAnchored: true);
        Check(roi1080 == new ScaledRoi(1792, 603, 67, 21), "1080p baseline ROI is identity");
        Check(roi4k == new ScaledRoi(3584, 1206, 134, 42), "4K right-anchored ROI scales exactly 2x from 1080p");

        // TP landing yaw parsing and lookup for default post-TP heading.
        string tpYawJson = """
            {
              "maps": {
                "sprout_valley": {
                  "city_id": 100,
                  "area_id": 100000,
                  "map_size_px": [8192.0, 8192.0],
                  "map_offset_world": [11.0, -44.0],
                  "scene_size_m": [2100.0, 2100.0],
                  "px_per_meter_x": 3.900952,
                  "px_per_meter_z": 3.900952,
                  "north_angle_deg": 0,
                  "teleports": [
                    {
                      "mark_id": 1000002,
                      "name": "倚风林地·星脉节点",
                      "kind": "星脉节点",
                      "mark_type": 2,
                      "cross_map": false,
                      "target_city_id": 100,
                      "icon_map_x": 1106.86,
                      "icon_map_y": -1185.73,
                      "landing_map_x": 1102.18,
                      "landing_map_y": -1147.19,
                      "landing_yaw_deg": 125.1
                    }
                  ]
                }
              }
            }
            """;
        Check(MapScaleContract.TryParseV91Json(tpYawJson, "sprout-valley", "1", out var yawContract, out _) && yawContract != null,
            "MapScaleContract parses TP landing coordinates and yaw");
        var tpAnchor = yawContract!.Teleports[0];
        Check(tpAnchor.LandingPosition.HasValue && tpAnchor.LandingYawDeg is { } parsedYaw && Math.Abs(parsedYaw - 125.1) < 1e-6,
            "TeleportAnchor retains landing position and landing yaw");
        Check(yawContract.FindLandingHeading(tpAnchor.Position) is { } byIcon && Math.Abs(byIcon - 125.1) < 1e-6,
            "FindLandingHeading resolves default yaw by TP icon anchor");
        Check(yawContract.FindLandingHeading(null, tpAnchor.LandingPosition) is { } byLanding && Math.Abs(byLanding - 125.1) < 1e-6,
            "FindLandingHeading resolves default yaw by TP landing point");
        Check(yawContract.FindLandingHeading(new WorldPoint(0, 0), new WorldPoint(0, 0)) is null,
            "FindLandingHeading returns null for distant non-TP positions");

        // Airborne pathfinding in Find() (used by Movement.NewPath) must bypass 2D ground NavMask barriers
        var airFindCells = new byte[100 * 100];
        Array.Fill(airFindCells, (byte)NavCellKind.Road);
        for (int r = 0; r < 100; r++)
            for (int c = 45; c <= 55; c++)
                airFindCells[r * 100 + c] = (byte)NavCellKind.Unwalkable;
        var airFindMeta = new NavMaskMeta("sprout_valley", 100, 100, 1.0, -50.0, -50.0, 1.0, 0.0, 0.0, NavMask.ComputeSha256(airFindCells));
        Check(NavMask.TryCreate(airFindMeta, airFindCells, out var airFindMask, out _) && airFindMask != null,
            "airborne Find test NavMask creates cleanly");
        var airFindPlanner = new GroundPlanner(navAtlas, flightRoute, airFindMask);
        Check(airFindPlanner.Find(new(20, 50), new(80, 50), airborne: false).Length == 0,
            "GroundPlanner ground Find respects impassable NavMask barrier");
        var airDirectPath = airFindPlanner.Find(new(20, 50), new(80, 50), airborne: true);
        Check(airDirectPath.Length == 2 && airDirectPath[0] == new WorldPoint(20, 50) && airDirectPath[1] == new WorldPoint(80, 50),
            "GroundPlanner airborne Find flies directly over ground NavMask barriers");
    }
}
