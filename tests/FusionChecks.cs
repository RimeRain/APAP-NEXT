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

        // Stage 4: Scheme D (high-precision) vs Scheme F (high-speed) routing policy.
        Check(MiniLocatePolicy.SelectMode(true, Travel.Air, WaypointKind.Pass, 50, 14, true) == MiniLocateMode.Fast,
            "flight defaults to Scheme F");
        Check(MiniLocatePolicy.SelectMode(false, Travel.Ground, WaypointKind.Pass, 40, 12, true) == MiniLocateMode.Fast,
            "high-speed mounted ground cruising defaults to Scheme F");
        Check(MiniLocatePolicy.SelectMode(false, Travel.Ground, WaypointKind.Stop, 30, 5.5, false) == MiniLocateMode.Precision,
            "on-foot ground travel defaults to Scheme D");
        Check(MiniLocatePolicy.SelectMode(false, Travel.Ground, WaypointKind.Stop, 10, 12, true) == MiniLocateMode.Precision,
            "precise arrival within 16m switches to Scheme D");
        Check(MiniLocatePolicy.SelectMode(false, Travel.Ground, WaypointKind.Interact, 25, 11, true) == MiniLocateMode.Precision,
            "interact waypoint defaults to Scheme D");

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
    }
}
