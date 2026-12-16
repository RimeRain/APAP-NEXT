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
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int idx = y * s + x * 4;
                // ~75% bright white pill background, ~25% dark glyph interior
                bool glyph = x >= x0 + (x1 - x0) / 3 && x < x1 - (x1 - x0) / 3 && y >= y0 + 5 && y < y1 - 5;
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
    }
}
