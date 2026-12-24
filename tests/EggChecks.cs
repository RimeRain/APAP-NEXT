using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.EggThief;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void EggChecks()
    {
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
