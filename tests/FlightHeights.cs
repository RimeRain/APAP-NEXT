using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FlightHeights()
    {
        var speed = new FlightSpeed();
        var relativePoint = new Waypoint(10, 20, Vertical: new(2, AboveGround: 12));
        Check(relativePoint.Vertical!.Absolute(null) == null && relativePoint.Vertical!.Absolute(-20) == -8,
            "resolve clearance at the waypoint, never assume sea level for missing terrain");
        Check(speed.DurationForDistance(270, AltitudeMode.Stop, 0) == null &&
            speed.DurationForDistance(-269, AltitudeMode.Stop, 0) is < 0, "reject holds clipped by the 30s limit");
        Check(VerticalMotion.MovingLimit(100, 120, 98, 1) == 120 &&
            VerticalMotion.MovingLimit(120, 100, 98, 1) == 104, "climb above ridge before moving; finish descent after arrival");
        Check(VerticalMotion.MovingLimit(120, 100, null, 1) == null &&
            VerticalMotion.MovingLimit(100, 120, 114, 1) == null && VerticalMotion.MovingLimit(100, 101, 50, 1) == null,
            "missing terrain, ridge or negligible change cannot start moving input");
        Check(FlightSpeed.MovingBudget(12, 2280, 280) == 0 && FlightSpeed.MovingBudget(12, 2280, 1280) == 6 &&
            FlightSpeed.MovingBudget(-12, 2190, 1190) == -6 && FlightSpeed.MovingBudget(-12, 2190, 3000) == -12,
            "fast mode charges only elapsed moving time after startup, capped at the planned delta");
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
        Check(VerticalMotion.Plan(speed, 0, -12, 1, 0, true) == 0 &&
            VerticalMotion.Plan(speed, 0, -12, 1, 0, false) < 0, "defer descent until inside the measured circle");
        Check(VerticalMotion.Plan(speed, 0, 2, 2, 3, false) == 0 &&
            VerticalMotion.Plan(speed, 0, 3, 2, 3, false) == null, "accept tolerance after the final correction, never schedule a fourth");
        motion.Start(2);
        motion.Pulse(1000);
        motion.Cancel();
        Check(!motion.Pending && motion.Pulse(1100) == 0 && motion.BlocksParty(1100),
            "early height stop cancels renewal but keeps the party switch guard");
        motion.Start(.5);
        Check(motion.Pulse(2000) == 300 && motion.Pulse(2250) == 250 &&
            motion.Pulse(2499) == 1 && !motion.Settling(2499), "renewal does not settle an active ascent");
        Check(motion.Pulse(2500) == 0 && !motion.Pending && motion.Settling(2500) &&
            motion.Settling(3249) && !motion.Settling(3250), "stationary ascent settles for exactly 750 ms after release");
        Check(motion.BlocksParty(2899) && !motion.BlocksParty(2900), "ascent settling does not extend the party guard");
        motion.Start(.2);
        motion.Pulse(4000);
        Check(motion.Pulse(4700) == 0 && motion.Pulse(4800) == 0 && motion.Settling(4949) &&
            !motion.Settling(4950), "late and repeated observations retain the original pulse expiry");
        motion.Start(-.2);
        motion.Pulse(5000);
        Check(motion.Pulse(5200) == 0 && !motion.Settling(5200), "descent returns control immediately");
        motion.Start(.3);
        motion.Pulse(6000);
        motion.Pulse(6300);
        motion.Interrupt(6400);
        Check(!motion.Settling(6400), "interruption clears settling even without a pending pulse");
        motion.Start(.3);
        motion.Pulse(7000);
        motion.Pulse(7300);
        motion.ResetSettling();
        Check(!motion.Settling(7300), "a navigation reset clears the ascent deadline");
        motion.Start(.3);
        motion.Pulse(8000);
        motion.Complete(8100);
        Check(!motion.Pending && motion.Settling(8849) && !motion.Settling(8850),
            "precise arrival settles from early key release");
        motion.Cancel();
        Check(!motion.Settling(8200), "cancellation clears the remaining wait");
        motion.Start(.3);
        motion.Complete(motion.PulseEnd);
        Check(!motion.Settling(9000), "reaching the goal before the first pulse does not delay departure");
        var height = new FlightHeight(new FlightSpeed());
        height.Launch(100, FlightHeight.GroundRise);
        height.Hold(0, 1000, VerticalDirection.Up, AltitudeMode.Stop);
        Check(height.Read(0).Z == 104.03, "ground launch includes the initial rise");
        height.Reset();
        Check(height.Read(400) is { Mode: "fast", Z: null, VerticalSpeed: 0 },
            "short blind recovery cannot resume the previous climb or its absolute height");
        height.Hold(450, 300, VerticalDirection.Down, AltitudeMode.Stop);
        Check(height.Read(600) is { Mode: "fast", Z: null }, "timed descent after XY recovery stays uncalibrated");
        height.Launch(200, FlightHeight.AirArrival);
        Check(height.Read(1500) is { Z: 201.03, DeltaZ: 1.03, Mode: "precise", VerticalSpeed: 0 },
            "air teleport alone restores precision and supersedes any pending movement before compensation");
        height.Launch(100, null);
        Check(height.Read(0) is { Z: null, Mode: "fast" }, "unknown launch rise is not zero");
        height.Launch(null, 5);
        Check(!height.Calibrated, "missing floor cannot anchor a flight");
        height.Launch(100, 5);
        Check(height.Read(1000) is { Z: 105, DeltaZ: 5, Mode: "precise" }, "launch offset counted once");
        height.Hold(1000, 300, VerticalDirection.Up, AltitudeMode.Stop);
        Check(height.Read(1050).VerticalSpeed == 0 && height.Read(1100).VerticalSpeed > 0, "startup and active velocity");
        Check(height.Read(1099) == default, "older frames cannot publish future displacement");
        height.Hold(1200, 300, VerticalDirection.Up, AltitudeMode.Stop);
        var first = height.Read(1500);
        Check(Math.Abs(first.Z!.Value - 108.96) < 1e-8 && height.Read(10000) == first,
            "overlapping renewals count only once; no drift after expiry");
        height.Hold(10000, 300, VerticalDirection.Down, AltitudeMode.Stop);
        height.Release(10130);
        Check(Math.Abs(height.Read(10500).Z!.Value - 108.06) < 1e-8, "early release clips descent");
        height.Hold(10600, 300, VerticalDirection.Down, AltitudeMode.Stop);
        height.Reset();
        Check(height.Read(11000) is { Z: null, Mode: "fast", DeltaZ: 0 }, "interruption discards anchor and lease");
        height.Hold(12000, 300, VerticalDirection.Up, AltitudeMode.Smooth);
        var relative = height.Read(13000);
        Check(relative.Z == null && Math.Abs(relative.DeltaZ!.Value - .1242) < 1e-8,
            "a new relative interval cannot restore the absolute reference");
        height.Launch(-20, 0);
        Check(height.Read(14000) is { Z: -20, Mode: "precise" }, "fresh calibration replaces prior displacement");
    }
}
