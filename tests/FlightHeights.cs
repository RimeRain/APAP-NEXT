using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FlightHeights()
    {
        var speed = new FlightSpeed();
        Check(Altitude.Resolve(153.3, .4, 39, .5, 153.3) == 192.3, "measured flag altitude");
        Check(Altitude.Resolve(198, 0, 12, 1, 165) == null, "reject both possible sides of a raised flag");
        Check(Altitude.Resolve(100, 20, 20, 1, 100) == null, "reject unstable horizontal range");
        Check(Altitude.Consensus([39]) == null && Altitude.Consensus([39, 39, 80]) == 39 &&
            Altitude.Consensus([39, 39, 80, 80]) == null, "require unique multi-frame consensus");
        Check(Altitude.TakeoffHeight == 5.7 && Altitude.HoverCompensation == 6, "shared launch calibration");
        var model = new FlightHeight(speed);
        var air = FlightHeight.Begin(model, 100, true);
        var ground = FlightHeight.Begin(null, 100, false);
        Check(model.Read(0).Z == air.Start && ground.Start == 105.7 && air.Start == 99.7 && air.Start + air.Lift == ground.Start && ground.Lift == 0,
            "shared TP departure preserves the absolute target");
        Check(FlightHeight.Begin(model, null, true).Start == null && !model.Calibrated,
            "missing ground clears stale launch predictions");
        var clearance = new Waypoint(1, 2) { HoldTarget = new(1, AboveGround: 12) };
        var exact = clearance with { AltitudeMode = AltitudeMode.Smooth, HoldTarget = new(1, Z: 112) };
        Check(Altitude.ReferenceIndex(clearance, 2) == 2 && Altitude.ReferenceIndex(exact, 2) == 3 &&
            Altitude.Adjustment(clearance, 100, 100) == 12 && Altitude.Adjustment(exact, 120, null) == -8 &&
            Altitude.Adjustment(clearance, 111, 100) == 0 && Altitude.Adjustment(exact, 112.5, null) == 0,
            "stationary and outgoing height references use signed differences outside tolerance");
        Check(Altitude.Adjustment(exact, null, 0) == null && Altitude.Adjustment(clearance, 100, null) == null &&
            Altitude.Adjustment(new(0, 0) { HoldMeters = -5 }, null, null) == -5,
            "unknown altitude falls back to the file, relative meters do not need terrain");
        var relativePoint = new Waypoint(10, 20, Vertical: new(2, AboveGround: 12));
        Check(relativePoint.Vertical!.Absolute(null) == null && relativePoint.Vertical!.Absolute(-20) == -8,
            "resolve clearance at the waypoint, never assume sea level for missing terrain");
        Check(speed.DurationForDistance(270.1, AltitudeMode.Stop, 0) == null &&
            speed.DurationForDistance(-270, AltitudeMode.Stop, 0) is < 0, "reject holds clipped by the 30s limit");
        Check(VerticalMotion.MovingLimit(100, 120, 98, 1) == 120 &&
            VerticalMotion.MovingLimit(120, 100, 98, 1) == 104, "climb above ridge before moving; finish descent after arrival");
        Check(VerticalMotion.MovingLimit(120, 100, null, 1) == null &&
            VerticalMotion.MovingLimit(100, 120, 114, 1) == null && VerticalMotion.MovingLimit(100, 101, 50, 1) == null,
            "missing terrain, ridge or negligible change cannot start moving input");
        Check(FlightSpeed.MovingBudget(12, 2000, 0) == 0 && FlightSpeed.MovingBudget(12, 2000, 1000) == 12 * 1.06 / 2.06 &&
            FlightSpeed.MovingBudget(-12, 2000, 1000) == -12 * 1.06 / 2.06 && FlightSpeed.MovingBudget(-12, 2190, 3000) == -12,
            "fast mode charges only elapsed moving time, capped at the planned delta");
        foreach (double delta in new[] { 16.89, -18.88 })
        {
            double seconds = speed.DurationForDistance(delta, AltitudeMode.Smooth, 0)!.Value;
            double actual = speed.VerticalDelta(0, 0, (long)Math.Round(Math.Abs(seconds) * 1000),
                delta > 0 ? VerticalDirection.Up : VerticalDirection.Down, AltitudeMode.Smooth);
            Check(Math.Abs(actual - delta) < .01, "smooth duration and precise integration agree in both directions");
        }
        var motion = new VerticalMotion();
        motion.Start(-.3);
        motion.Pulse(1000);
        motion.Interrupt(1020);
        Check(motion.Pulse(8000) == 280 && !motion.Ascending, "resume charges only the elapsed descent before pause");
        motion.Cancel();
        Check(motion.Settling(8280) && motion.Settling(9079) && !motion.Settling(9080),
            "resumed descent delays forward travel until 800 ms after release");
        var descent = new VerticalMotion();
        descent.Start(-.5);
        Check(descent.Pulse(1000) == 300 && descent.Pulse(1300) == 200 && descent.Pulse(1500) == 0 &&
            descent.Settling(2299) && !descent.Settling(2300),
            "stationary descent settles after the last pulse");
        motion.Start(.5);
        Check(motion.Pulse(9000) == 300 && motion.Pulse(9300) == 200 && motion.Pulse(9500) == 0 &&
            motion.Settling(9500) && motion.Settling(10299) && !motion.Settling(10300),
            "settle only after the last ascent pulse, measured from scheduled release");
        var fixedMount = new FlightSpeed(new(800, 800, false, DateTimeOffset.UtcNow));
        foreach (var mode in new[] { AltitudeMode.Stop, AltitudeMode.Smooth })
        foreach (int direction in new[] { -1, 1 })
        foreach (int parts in new[] { 1, 2, 4, 8 })
        {
            double total = 0;
            for (int i = 0; i < parts; i++)
            {
                var lift = new VerticalMotion();
                double meters = direction * (mode == AltitudeMode.Stop ? 128 : 94.4) / parts;
                var action = lift.StartRoute(fixedMount, 0, false, 0, mode, residual: meters);
                Check(Math.Abs(action.Hold - direction * 16d / parts) < 1e-8,
                    "fixed-speed displacement does not reapply reference startup loss");
                int end = 16000 / parts;
                for (int ms = 0; ms < end; ms += 100) lift.Pulse(ms);
                Check(lift.Pulse(end) == 0 && !lift.Pending, "vertical hold completes within the segment");
                total += lift.CountedSeconds * lift.Rate!.Value;
            }
            Check(Math.Abs(total - direction * (mode == AltitudeMode.Stop ? 128 : 94.4)) < 1e-8,
                "fixed-speed rise and descent give the same displacement across segment splits");
        }
        Check(fixedMount.FitsHold(240, AltitudeMode.Stop, 0, false) &&
            !fixedMount.FitsHold(-240.01, AltitudeMode.Stop, 0, false) &&
            speed.FitsHold(FlightSpeed.Meters(-30, AltitudeMode.Smooth), AltitudeMode.Smooth, 0, false) &&
            !speed.FitsHold(FlightSpeed.Meters(30.1, AltitudeMode.Smooth), AltitudeMode.Smooth, 0, false),
            "measured and reference holds respect the local duration limit before clipping");
        var lastLift = new VerticalMotion().StartRoute(fixedMount, 0, false, 0, AltitudeMode.Smooth,
            residual: -8, final: true);
        Check(lastLift is { Mode: AltitudeMode.Stop, Hold: -1, Meters: -8 },
            "a final explicit displacement brakes even when the input is already meters");
        foreach (int panel in new[] { 754, 800, 900, 1050 })
        foreach (int sign in new[] { -1, 1 })
        {
            var mount = new FlightSpeed(new(panel, panel, false, DateTimeOffset.UtcNow));
            var final = new VerticalMotion().StartRoute(mount, 0, false, sign * 2, AltitudeMode.Smooth, final: true);
            double expected = FlightSpeed.Meters(sign * 2, AltitudeMode.Smooth);
            Check(final.Mode == AltitudeMode.Stop && Math.Abs(final.Meters - expected) < .01 &&
                final.Hold == mount.ForMeters(expected, AltitudeMode.Stop, 0, mount.MeasuredRate(AltitudeMode.Stop, 0)),
                "terminal moving command brakes without changing its signed displacement");
            var moving = new VerticalMotion();
            var action = moving.StartRoute(mount, 0, false, sign * 2, AltitudeMode.Smooth);
            Check(action.Hold == mount.SurveyDuration(sign * 2, AltitudeMode.Smooth, 0) &&
                action.Mode == AltitudeMode.Smooth && Math.Sign(action.Meters) == sign,
                "shared moving hold uses the signed route duration and the current panel");
            Check(moving.Pulse(0, 0) == 0 && moving.Pulse(1000, 140) == 140 &&
                moving.Pulse(2000, 500) == 300 && moving.StopPulse(2100) &&
                moving.CountedSeconds == sign * .24 && moving.BlocksParty(7000),
                "only the forward lease and pre-interruption time count, never the pause");
            Check(moving.Pulse(7100, 300) == 300 && moving.StopPulse(7350) &&
                Math.Abs(moving.CountedSeconds - sign * .49) < 1e-9, "resume a partial moving command");
            double left = moving.RemainingMeters(action.Meters, action.Mode);
            moving.Cancel();
            var tail = moving.StartRoute(mount, 7400, false, 0, AltitudeMode.Stop, residual: left);
            Check(Math.Abs(left) < Math.Abs(action.Meters) && Math.Sign(left) == sign &&
                tail.Hold == mount.ForMeters(left, AltitudeMode.Stop, 7400, mount.MeasuredRate(AltitudeMode.Stop, 7400)),
                "a short leg converts just the remaining height to a stationary hold");
        }
        var paused = new VerticalMotion();
        paused.Start(-1);
        paused.Pulse(100, 220);
        Check(paused.StopPulse(190) && !paused.StopPulse(5000) && paused.CountedSeconds == -.09 &&
            paused.Pulse(6000, 100) == 100 && paused.CountedSeconds == -.09,
            "pause charges only to key release, repeated observation cannot debit twice");
        var diagonal = new VerticalMotion();
        diagonal.Start(.15);
        Check(diagonal.Pulse(500, 150) == 150 && diagonal.Pulse(650, 100) == 0 &&
            !diagonal.Settling(650) && diagonal.BlocksParty(1049) && !diagonal.BlocksParty(1050),
            "a completed moving hold keeps forward input available and guards party switching");
        Check(fixedMount.Duration(0, AltitudeMode.Stop, 0, 3) == .375 &&
            Math.Abs(fixedMount.Duration(3, AltitudeMode.Stop, 0, 3) -
                fixedMount.Duration(3, AltitudeMode.Stop, 0) - .375) < .00001,
            "fixed 800 hover correction matches standalone and appended holds");
        foreach (var (mode, rate) in new[] { (AltitudeMode.Stop, 8d), (AltitudeMode.Smooth, 8 / Math.Sqrt(2) * 1.06) })
        {
            Check(fixedMount.DurationForDistance(-rate, mode, 0) is double seconds && Math.Abs(seconds + 1) < 1e-12 &&
                Math.Abs(fixedMount.VerticalDelta(0, 0, 1000, VerticalDirection.Down, mode) + rate) < .00001 &&
                Math.Abs(fixedMount.VerticalDelta(0, 0, 100, VerticalDirection.Up, mode) - rate / 10) < .00001,
                "fixed 800 integrates the entire hold and inverts signed displacement");
        }
        Check(fixedMount.DurationForDistance(8 / Math.Sqrt(2) * 30.06, AltitudeMode.Smooth, 0) is > 29.999999 &&
            fixedMount.DurationForDistance(8 / Math.Sqrt(2) * 30.06 + .01, AltitudeMode.Smooth, 0) == null,
            "900-based scaling accepts the exact 800-panel forward limit without clipping excess");
        Check(FlightSpeed.MovingBudget(5.9, 1000, 500) == 2.95, "measured partial flight budget");
        foreach (var (ms, segments, observed) in new[] { (16004,1,91), (16037,2,92), (16050,4,93),
            (16055,8,94), (16014,1,91), (16073,8,94), (12014,1,69), (12150,12,72) })
        {
            double predicted = 0;
            for (int i = 0; i < segments; i++)
                predicted += fixedMount.VerticalDelta(0, 0, ms / segments + (i < ms % segments ? 1 : 0),
                    VerticalDirection.Up, AltitudeMode.Smooth);
            Check(Math.Abs(predicted - observed) < 1, "normal forward flight stays within integer flag precision");
        }
        fixedMount.Food(.8);
        fixedMount.Food(.8);
        fixedMount.Food(.8);
        Check(Math.Abs(fixedMount.VerticalDelta(0, 0, 1000, VerticalDirection.Up, AltitudeMode.Stop) - 6.4) < 1e-9, "food scales the measured rate once");
        Check(VerticalMotion.Plan(speed, 0, -12, 1, 0, true) == 0 &&
            VerticalMotion.Plan(speed, 0, -12, 1, 0, false) < 0, "defer descent until inside the measured circle");
        Check(VerticalMotion.Plan(speed, 0, 2, 2, 3, false) == 0 &&
            VerticalMotion.Plan(speed, 0, 3, 2, 3, false) == null, "accept tolerance after the final correction, never schedule a fourth");
        motion.Start(2);
        motion.Pulse(1000);
        motion.Cancel();
        Check(!motion.Pending && motion.Pulse(1100) == 0 && motion.BlocksParty(1100),
            "early height stop cancels renewal but keeps the party switch guard");
        var height = new FlightHeight(new FlightSpeed());
        height.Launch(100, FlightHeight.GroundRise);
        height.Hold(0, 1000, VerticalDirection.Up, AltitudeMode.Stop);
        Check(height.Read(0).Z == 105.7, "ground launch includes the initial rise");
        height.Reset();
        Check(height.Read(400) is { Mode: "fast", Z: null, VerticalSpeed: 0 },
            "short blind recovery cannot resume the previous climb or its absolute height");
        height.Hold(450, 300, VerticalDirection.Down, AltitudeMode.Stop);
        Check(height.Read(600) is { Mode: "fast", Z: null }, "timed descent after XY recovery stays uncalibrated");
        FlightHeight.Begin(height, 200, true);
        Check(height.Read(1500) is { Z: 199.7, DeltaZ: 0, Mode: "precise", VerticalSpeed: 0 },
            "air teleport alone restores precision and supersedes any pending movement before compensation");
        height.Launch(100, null);
        Check(height.Read(0) is { Z: null, Mode: "fast" }, "unknown launch rise is not zero");
        height.Launch(null, 5);
        Check(!height.Calibrated, "missing floor cannot anchor a flight");
        height.Launch(100, 5);
        Check(height.Read(1000) is { Z: 105, DeltaZ: 5, Mode: "precise" }, "launch offset counted once");
        height.Hold(1000, 300, VerticalDirection.Up, AltitudeMode.Stop);
        Check(Math.Abs(height.Read(1050).Z!.Value - 105.45) < 1e-8 && height.Read(1100).VerticalSpeed > 0, "integrate the first 50 ms once");
        Check(height.Read(1099) == default, "older frames cannot publish future displacement");
        height.Hold(1200, 300, VerticalDirection.Up, AltitudeMode.Stop);
        var first = height.Read(1500);
        Check(Math.Abs(first.Z!.Value - 109.5) < 1e-8 && height.Read(10000) == first,
            "overlapping renewals count only once; no drift after expiry");
        height.Hold(10000, 300, VerticalDirection.Down, AltitudeMode.Stop);
        height.Release(10130);
        Check(Math.Abs(height.Read(10500).Z!.Value - 108.33) < 1e-8, "early release clips descent");
        height.Hold(10600, 300, VerticalDirection.Down, AltitudeMode.Stop);
        height.Reset();
        Check(height.Read(11000) is { Z: null, Mode: "fast", DeltaZ: 0 }, "interruption discards anchor and lease");
        height.Hold(12000, 300, VerticalDirection.Up, AltitudeMode.Smooth);
        var relative = height.Read(13000);
        Check(relative.Z == null && Math.Abs(relative.DeltaZ!.Value - .318 * 9 / Math.Sqrt(2)) < 1e-8,
            "a new relative interval cannot restore the absolute reference");
        height.Launch(-20, 0);
        Check(height.Read(14000) is { Z: -20, Mode: "precise" }, "fresh calibration replaces prior displacement");
    }
}
