using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PartyRotation()
    {
        Check(PatrolRotation.NormalizeKeys(" 4，1, 1\u30002 0,X") == "4,1,2", "ordered valid party slots");
        Check(PatrolRotation.NormalizeKeys("1,1") == "1,2,3", "single slot cannot rotate");
        Check(PatrolRotation.NormalizeSeconds(.1) == 1.8 && PatrolRotation.NormalizeSeconds(20) == 12,
            "rotation interval limits");

        var world = new Scene(1, "ap.world", null, new Dictionary<string, PixelRect> { ["flying"] = default });
        var air = new Waypoint(10, 20, WaypointKind.Pass, Radius: 4, Travel: Travel.Air);
        var climb = air with { AltitudeSeconds = .25 };
        var rotate = new PatrolRotation(true, 3, "4，1,1,3");
        Check(!rotate.LightEffect(0) && !rotate.MapGrace(0) && !rotate.Settling(0), "no initial suppression");
        Check(new PatrolRotation(false, 3, "1,2").Plan(0, world, air, 50, 10, true, false) is null,
            "rotation disabled");
        foreach (var excluded in new[]
        {
            world with { Page = "ap.map" }, world with { Overlay = "ap.rewards" },
            world with { Hits = new Dictionary<string, PixelRect>() },
            world with { Hits = new Dictionary<string, PixelRect> { ["flying"] = default, ["combat"] = default } }
        })
            Check(rotate.Plan(0, excluded, air, 50, 10, true, false) is null, "non-flight or blocked screen");
        foreach (var target in new[] { air with { Travel = Travel.Ground }, air with { Kind = WaypointKind.Takeoff },
            climb, climb with { AltitudeSeconds = -2 } })
            Check(rotate.Plan(0, world, target, 16, 10, true, false) is null, "approach or takeoff blocks switching");
        Check(rotate.Plan(0, world, air, 50, 10, false, false) is null, "brake, recovery or turn");
        Check(rotate.Plan(0, world, air, 4, 10, true, false) is null, "already at waypoint");
        Check(rotate.Plan(1000, world, climb, 16.01, 10, true, false)
            is { Kind: InputKind.Tap, Key: "4", DurationMs: 35 }, "horizontal cruise before climb");
        Check(!rotate.LightEffect(999) && rotate.MapGrace(1350) && !rotate.MapGrace(1351),
            "short map grace only after a switch");
        Check(rotate.LightEffect(1750) && !rotate.LightEffect(1751), "scan ripple duration");
        Check(rotate.Settling(1850) && !rotate.Settling(1851), "flight HUD debounce");
        Check(rotate.Plan(3999, world with { FrameId = 2 }, air, 50, 10, true, false) is null, "switch cooldown");
        Check(rotate.Plan(4000, world, air, 50, 10, true, false) is null, "repeated capture");
        world = world with { FrameId = 2 };
        Check(rotate.Plan(4000, world, air, 50, 10, true, true) is null, "vertical in progress");
        Check(rotate.Plan(10100, world, air, 50, 10, true, false) is { Key: "1" }, "one deferred switch");
        world = world with { FrameId = 3 };
        Check(rotate.Plan(10150, world, air, 50, 10, true, false) is null, "no burst after climb");
        Check(rotate.Plan(13100, world, air, 50, 10, true, false) is { Key: "3" }, "resume cadence");
        Check(rotate.Plan(16100, world with { FrameId = 4 }, air, 50, 10, true, false) is { Key: "4" },
            "wrap across waypoints");
        var quick = new PatrolRotation(true, .01, "3,4");
        Check(quick.Plan(0, world, air, 50, 10, true, false) is { Key: "3" }, "first horizontal frame");
        world = world with { FrameId = 4 };
        Check(quick.Plan(1799, world, air, 50, 10, true, false) is null, "minimum switch cooldown");
        Check(quick.Plan(1800, world, air, 50, 10, true, false) is { Key: "4" }, "minimum cadence");
    }
}
