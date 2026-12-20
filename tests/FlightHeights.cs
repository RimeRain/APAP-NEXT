using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FlightHeights()
    {
        var height = new FlightHeight(new FlightSpeed());
        height.Launch(100, FlightHeight.GroundRise);
        height.Hold(0, 1000, VerticalDirection.Up, AltitudeMode.Stop);
        Check(height.Read(0).Z == 104.03, "ground launch includes the initial rise");
        height.Launch(200, FlightHeight.AirArrival);
        Check(height.Read(1500) is { Z: 201.03, DeltaZ: 1.03, Mode: "precise" },
            "air teleport replaces ground launch and pending ascent before compensation");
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
