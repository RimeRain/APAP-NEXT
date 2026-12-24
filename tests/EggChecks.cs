using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.EggThief;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void EggChecks()
    {
        var vocabulary = new EggWords(["Egg"], ["Found", "x1"], ["Sell"]);
        Check(vocabulary.Name("Found: [Blue Egg] x1") == "BlueEgg", "egg.lootName");
        Check(vocabulary.Name("Egg") == null && vocabulary.Name("Sell Blue Egg") == null &&
            vocabulary.Name("Rare Egg") == "RareEgg", "egg.noInventedName");
        Check(vocabulary.Name("Rare Blue Egg", "BlueEgg") == "RareBlueEgg" &&
            vocabulary.Name("Blue Egg", "RareBlueEgg") == "RareBlueEgg" &&
            vocabulary.Name("Egg", "BlueEgg") == "BlueEgg" &&
            vocabulary.Name("Blue Egg", "BiueEgg") == "BlueEgg", "egg.rewardReread");
        var before = new EggReceipt("", "", new(5, 5, 16, 16), new(0, 5, 4, 2));
        var loot = before with { Loot = "Found Blue Egg" };
        var both = loot with { Card = "Blue Egg" };
        Check(loot.ChangedFrom(before) == before.Side && both.ChangedFrom(before) == before.Center &&
            both.ChangedFrom(loot) == before.Center && both.ChangedFrom(both) == null, "egg.newRewardOnly");
        // Pure corridor geometry. The centreline, steering margin and both end caps must clear.
        WorldPoint start = new(0, 0), goal = new(230, 0);
        var straight = FlightPlanner.LowerCruise(start, goal, 164, 325, _ => 140);
        Check(straight is (164, null), "egg.lowStraight");
        Check(FlightPlanner.LowerCruise(start, goal, 167, 179, _ => 195, surveyed: false)
            is (207, null), "egg.unsurveyedTreetops");
        var detour = FlightPlanner.LowerCruise(start, goal, 164, 325,
            c => c.X is >= 163 and <= 180 && Math.Abs(c.Z) <= 8 ? 305 : 179);
        Check(detour.Bend is { } bend && Route.GentleBend(start, bend, goal) &&
            detour.Height == 191 && Math.Abs(bend.Y) <= 30, "egg.oneBend");
        Check(FlightPlanner.LowerCruise(start, goal, 164, 325, c => c.X == 100 ? 305 : 140)
            is (317, null), "egg.doNotCrossUnknownUnderside");
        Check(FlightPlanner.LowerCruise(start, goal, 164, 325, c => c.X == 150 ? null : 140)
            is (325, null), "egg.missingCorridor");
        Check(FlightPlanner.LowerCruise(new(0, 60), start, 151, 199,
            c => c is { X: 6, Z: 33 } ? 170 : 125) is (182, null), "egg.sideClearance");
        Check(FlightPlanner.LowerCruise(start, goal, 164, 325, c => c.X == 234 ? 277 : 140)
            is (289, null), "egg.approachEndCap");
        Check(FlightPlanner.LowerCruise(start, goal, 164, 196, c => c is { X: 120, Z: 0 } ? 182 : 170)
            is (194, null), "egg.noSmallDetour");
        var order = EggOrder.Order(new double[,] {
            { 0, 82, 30 }, { 12, 0, 30 }, { 25, 100, 0 }, { 10, 80, 10 }
        }, [10, 80, 10]);
        Check(order.Length == 3 && order[0].From == 3 && order[1].From == order[0].To &&
            order[2].From == order[1].To && order.Select(o => o.To).Distinct().Count() == 3, "egg.planOnce");
        Check(Math.Abs(Array.FindIndex(order, o => o.To == 0) - Array.FindIndex(order, o => o.To == 1)) == 1,
            "egg.nearbyBeforeDistant");
        Check(EggOrder.Order(new double[,] { { 0, 13 }, { 13, 0 }, { 29, 10 } }, [10, 10])[0].To == 1,
            "egg.recentOrigin");
        Check(EggOrder.Order(new double[,] { { 0, 40 }, { 12, 0 }, { 11, 22 } }, [10, 10], true)[0].To == 0,
            "egg.startNearby");
        var reset = new DateTimeOffset(2026, 12, 24, 4, 0, 0, TimeSpan.FromHours(8));
        var day = DiscoverySnapshot.ScanDay(reset);
        foreach (string id in new[] { "sprout-valley", "felis" })
        {
            var atlas = new AtlasInfo(id);
            double u = atlas.UnitsPerMeter;
            WorldPoint At(double dx) => new(250 + dx * u, 500);
            KiboSite Site(string key, double dx) => new(key, "egg", "", key, At(dx).X, 500, 1, false, 105, []);
            var catalog = new KiboMap(id, "1", [Site("a", 0), Site("b", 3), Site("c", 25)]);
            Discovery Row(int key, double dx, string kind = "discovery.egg") =>
                new(key, reset, kind, At(dx), id, "patrol", "");
            Nest[] Eligible(params Discovery[] rows) => EggTargets.Today(catalog, atlas, new(rows,
                new Dictionary<long, DiscoveryMeasurement>()), day);
            Check(Eligible(Row(1, 0) with { Time = reset.AddMilliseconds(-1) }).Length == 0, "egg.scanDay");
            Check(Eligible(Row(2, .2, "discovery.suspectEgg"), Row(3, 0), Row(4, .1))
                is [{ Id: "a", Suspect: false }], "egg.distinct");
            Check(Eligible(Row(5, 1.5), Row(6, 25) with { Review = "caught" }, Row(7, 40),
                Row(8, 0) with { MapId = "other" }).Length == 0, "egg.exclusions");
            Check(Eligible(Row(9, 3.1, "discovery.suspectEgg")) is [{ Id: "b", Suspect: true }], "egg.suspect");
            var fine = new FineApproach(atlas, true);
            Check(fine.AlignedLanding(.74, 168, 163, 160, true) &&
                fine.AlignedLanding(.77, 3, 355, 358, true), "egg.forwardShift");
            Check(!fine.AlignedLanding(.75, 100, 100, 10, true) &&
                !fine.AlignedLanding(.74, 90, 90, null, true) &&
                !fine.AlignedLanding(.74, 90, 180, 90, true) &&
                !fine.AlignedLanding(.9, 90, 90, 90, true), "egg.noBlindDismount");
            Close(EggOrder.TransferCost(atlas, At(0), At(95), At(180)), 2, "egg.transferUnits");
            Check(fine.AlignedLanding(.74, 168, 163, 160, true) &&
                fine.AlignedLanding(.77, 3, 355, 358, true), "egg.forwardShift");
            Check(!fine.AlignedLanding(.75, 100, 100, 10, true) &&
                !fine.AlignedLanding(.74, 90, 90, null, true) &&
                !fine.AlignedLanding(.74, 90, 180, 90, true) &&
                !fine.AlignedLanding(.9, 90, 90, 90, true), "egg.noBlindDismount");
            Close(EggOrder.TransferCost(atlas, At(0), null, At(180)), 0, "egg.continuation");
            Close(atlas.DistanceMeters(fine.Approach(At(-.9), At(0), true), At(0)), .18, "egg.narrowGap");
            Close(atlas.DistanceMeters(fine.Approach(At(.9), At(0), false), At(0)), .34, "egg.openGap");
            Check(fine.Approach(At(.1), At(0), true) == At(0), "egg.neverMoveOutward");
            Check(new FineApproach(atlas, false).Step(At(0), At(-.3), 90, 0, true)
                is { Keys: ["backward"], Ms: <= 30 }, "egg.behind");
            Check(new FineApproach(atlas, false).Step(At(0), At(.3), 90, 0, true)
                is { Keys: ["backward"], Ms: <= 30 }, "egg.noBlindForward");
            Check(new FineApproach(atlas, false).Step(At(0), At(.7), 90, 0, false)
                is { Keys: ["forward"], Ms: <= 40 }, "egg.approachRim");
            Check(fine.Stable(At(1), 0, .22) == null && fine.Stable(At(.05), 90, .22) == null &&
                fine.Stable(At(.04), 180, .22) == null && fine.Stable(At(0), 270, .22) == At(.04), "egg.steady");
            Check(fine.Step(At(0), At(1), 0, 0, true) is { Keys: ["right"], Ms: 96 }, "egg.east");
            Check(fine.Stable(At(0), 420, .22) == null, "egg.release");
            Check(new FineApproach(atlas, true).Step(At(0), At(2), 90, 0, false).Keys is ["forward"], "egg.camera");
            Check(new FineApproach(atlas, false).Step(At(0), At(-2), 0, 0, true)
                is { Keys: ["left"], Ms: <= 90 }, "egg.ground");
        }
    }
}
