using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void BossStart()
    {
        AtlasInfo atlas = new("felis", "1", 800, 800, .25, true, "v1");
        WorldPoint pin = new(100, 100), actual = new(92, 170);
        BossDeparture known = new("测试首领", pin, actual, 3);
        BossDepartures data = new("felis", "v1", .25, [known]);
        Waypoint first = new(100, 100, WaypointKind.Takeoff, 16, Interaction: "TP 起点 · 测试首领",
            AltitudeSeconds: 2.65, AltitudeMode: AltitudeMode.Smooth);
        Route original = new("apap-felis-test", "test", "felis", "1", 1, [first,
            new(121, 160, WaypointKind.Pass, Travel: Travel.Air)], Flight: true);
        var derived = data.Resolve(original, atlas).Checked(atlas);
        Check(derived.Points[0] == (first with { Teleport = pin, X = actual.X, Y = actual.Y, BossName = known.Name }),
            "auto departure separates pin and measured takeoff without changing climb");
        Check(original.ClientLocale == "common" && derived.ClientLocale == "zh-CN", "separate named OCR route from common geometry");
        Check((data with { Locale = "ja-JP" }).Resolve(original, atlas).ClientLocale == "ja-JP", "calibration language follows the route");
        Check((derived with { Points = [derived.Points[0] with { BossLocale = null }] }).ClientLocale == "zh-CN",
            "untagged existing names retain their original language");
        Check(original.Points[0] == first && derived.Points[1] == original.Points[1], "source and next leg unchanged");
        foreach (var other in new[] {
            original with { Id = "custom" }, original with { Revision = 2 }, original with { PreviewOnly = true },
            original with { MapId = "sprout-valley" }, original with { Points = [first with { Teleport = pin }] },
            original with { Points = [first with { Interaction = "another" }] },
            original with { Points = [first with { X = 95 }] }
        }) Check(ReferenceEquals(other, data.Resolve(other, atlas)), "keep manual or unrelated start");
        foreach (var other in new[] { data with { Revision = "other" }, data with { MetersPerPixel = .4 },
            data with { Sites = [known, known] }, data with { Sites = [known with { Samples = 2 }] } })
            Check(ReferenceEquals(original, other.Resolve(original, atlas)), "no unverified origin");
    }
}
