using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FlightSpeeds()
    {
        var now = DateTimeOffset.UtcNow;
        var mapping = new Altimetry();
        var reference = new FlightSpeed(new(900, 900, false, now));
        foreach (var mode in new[] { AltitudeMode.Stop, AltitudeMode.Smooth })
        {
            double rate900 = mode == AltitudeMode.Stop ? 9 : (9 / Math.Sqrt(2));
            Check(Math.Abs(reference.Duration(4, mode, 0) - 4) < 1e-9 &&
                Math.Abs(reference.Duration(-4, mode, 0) + 4) < 1e-9 &&
                Math.Abs(reference.VerticalDelta(0, 0, 4000, VerticalDirection.Up, mode) - (mode == AltitudeMode.Stop ? 4 : 4.06) * rate900) < 1e-9,
                "900 panel preserves route seconds and anchors the vertical model");
        }
        Check(mapping.VerticalSpeed(929, VerticalDirection.Up) is double climb && Math.Abs(climb - 9.29) < .0001 &&
            mapping.VerticalSpeed(1026, VerticalDirection.Down) is double descent && Math.Abs(descent + 10.26) < .0001,
            "stationary panel calibration yields signed metres per second without an altimeter");
        Check(mapping.VerticalSpeed(900, VerticalDirection.Up, AltitudeMode.Smooth) == (9 / Math.Sqrt(2)) &&
            mapping.VerticalSpeed(900, VerticalDirection.Down, AltitudeMode.Smooth) == -(9 / Math.Sqrt(2)),
            "moving rates use signed scaled forward speed");
        Check(mapping.VerticalSpeed(2501, VerticalDirection.Up) == null &&
            mapping.VerticalSpeed(900, (VerticalDirection)99) == null &&
            mapping.VerticalSpeed(900, VerticalDirection.Up, (AltitudeMode)99) == null,
            "reject invalid panel readings and unknown motion");
        var speed = new FlightSpeed();
        speed.Launch(0);
        Check(!speed.Observe(1000, 900, now) && !speed.Observe(1000, 900, now) &&
            speed.Estimate == null, "repeat frames cannot confirm a speed");
        speed.Observe(4000, 900, now);
        speed.Observe(7000, 1900, now);
        Check(speed.Effective(10100) == 900, "one spike cannot turn a normal mount into a butterfly");
        speed.Observe(10300, 945, now);
        speed.Observe(13300, 945, now);
        Check(speed.Effective(14000) == 945 && speed.Estimate?.Stacking == false, "measured first plateau");
        speed.Observe(21000, 990, now);
        speed.Observe(24000, 990, now);
        Check(speed.Estimate is { Stacking: true, Base: 900 } && speed.Effective(29999) == 990 &&
            speed.Effective(30000) == 1035 && speed.Effective(600000) == 1035, "continuous flight retains capped speed");
        double cross = speed.Duration(4.5, AltitudeMode.Smooth, 28000);
        Check(Math.Abs(cross - (2 + (4.22 - 1.72 * 1.1) / 1.15)) < .001, "one hold spans a layer boundary");
        foreach (var mode in new[] { AltitudeMode.Stop, AltitudeMode.Smooth })
        foreach (var direction in new[] { VerticalDirection.Up, VerticalDirection.Down })
        {
            double Delta(long from, long to) => speed.VerticalDelta(9000, from, to, direction, mode);
            double meters = Delta(9000, 31000);
            double sign = direction == VerticalDirection.Up ? 1 : -1;
            Check(Math.Abs(meters - Delta(9000, 9020) - Delta(9020, 9700) -
                Delta(9700, 20000) - Delta(20000, 31000)) < 1e-9, "split holds integrate all elapsed time");
            Check(Math.Sign(meters) == sign, "signed net displacement across three stages");
        }
        Check(Math.Abs(speed.VerticalDelta(28000, 28000, 32000, VerticalDirection.Up, AltitudeMode.Smooth)
            - (9 / Math.Sqrt(2)) * (2.06 * 1.1 + 2 * 1.15)) < 1e-9, "integrate both sides of the last speed change");
        speed.Observe(32000, 1035, now);
        foreach (var mode in new[] { AltitudeMode.Stop, AltitudeMode.Smooth })
        foreach (double delta in new[] { -38.0, 35.0 })
        {
            double seconds = speed.DurationForDistance(delta, mode, 28000)!.Value;
            long ms = (long)Math.Round(Math.Abs(seconds) * 1000);
            var direction = seconds > 0 ? VerticalDirection.Up : VerticalDirection.Down;
            Check(Math.Abs(speed.VerticalDelta(28000, 28000, 28000 + ms, direction, mode) - delta) < .01,
                "XYZ signed hold inverts displacement across a boost boundary");
        }
        speed.Observe(35000, 1035, now);
        var resumed = new FlightSpeed(speed.Estimate);
        Check(resumed.Effective(120000) == 1035 && speed.Effective(90000) == 1035, "no double boost on reload");
        Check(Math.Abs(resumed.Duration(0, AltitudeMode.Stop, 1, 3) - (3 / (9 * 1.15))) < .0001,
            "hovering launch compensates three metres at effective speed");
        Check(Math.Abs(resumed.Duration(-2, AltitudeMode.Stop, 1) + .03 + 1.97 / 1.15) < .001,
            "descent keeps its own dead time");
        for (int i = 0; i < 3; i++) resumed.Food(1.2);
        double fed = resumed.VerticalDelta(1000, 1000, 2000, VerticalDirection.Down, AltitudeMode.Stop);
        Check(Math.Abs(fed + 10.35 * 1.2) < 1e-9, "confirmed food multiplier applies to displacement");
        foreach (int panel in new[] { 754, 799, 800, 801, 850, 875, 887, 900, 925, 929, 950, 1026 })
        {
            var flight = new FlightSpeed(new(panel, null, false, now));
            double up = flight.Duration(5.06, AltitudeMode.Stop, 1);
            double down = flight.Duration(-5.03, AltitudeMode.Stop, 1);
            double smooth = flight.Duration(-3.19, AltitudeMode.Smooth, 1);
            Check(mapping.VerticalSpeed(panel, VerticalDirection.Down, AltitudeMode.Smooth) is double rate &&
                Math.Abs(rate + panel / 100d * (1 / Math.Sqrt(2))) < 1e-9 &&
                Math.Abs((-smooth - .19) * panel / 900 - 3) < .001,
                "continuous physical rate and preserved legacy authored timing");
            foreach (var mode in new[] { AltitudeMode.Smooth, AltitudeMode.Stop })
            {
                double expected = panel / 100d * (mode == AltitudeMode.Stop ? 1 : (1 / Math.Sqrt(2)));
                Check(Math.Abs(flight.VerticalDelta(0, 0, 2000, VerticalDirection.Up, mode) - (mode == AltitudeMode.Stop ? 2 : 2.06) * expected) < 1e-9 &&
                    Math.Abs(flight.DurationForDistance(-(mode == AltitudeMode.Stop ? 2 : 2.06) * expected, mode, 0)!.Value + 2) < 1e-9,
                    "continuous panel conversion for distance and duration");
            }
            Check(Math.Abs((up - .06) * panel / 100 - 45) < .001 &&
                  Math.Abs((-down - .03) * panel / 100 - 45) < .001,
                "stationary climb and descent preserve the reference distance");
            var cold = new FlightSpeed();
            cold.Launch(0);
            cold.Observe(1000, panel, now);
            Check(cold.Duration(3, AltitudeMode.Stop, 2000) == 3, "one reading keeps the reference hold");
            cold.Observe(4000, panel, now);
            Check(Math.Abs(cold.Duration(5.06, AltitudeMode.Stop, 4100) - up) < .001 &&
                  Math.Abs(cold.Duration(-5.03, AltitudeMode.Stop, 4100) - down) < .001,
                "confirmed speed corrects both holds on the first flight");
        }
        resumed.Launch(130000);
        Check(resumed.Effective(130000) == 900, "relaunch restores base");
        for (int i = 0; i < 13; i++) resumed.Observe(131000 + i * 3000, 800, now);
        Check(resumed.Effective(200000) == 800, "changed mount cannot inherit stacking");
        Check(new FlightSpeed(new(1050, null, false, now.AddDays(-8))).Estimate == null, "expire stale measurement");
    }
}
