using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PartyRotation()
    {
        Check(PatrolRotation.NormalizeKeys(" 4，1, 1\u30002 0,X") == "4,1,2", "ordered valid party slots");
        Check(PatrolRotation.NormalizeKeys("1,1") == "1,2,3", "single slot cannot rotate");
        Check(PatrolRotation.NormalizeSeconds(.1) == 1.8 && PatrolRotation.NormalizeSeconds(20) == 12,
            "rotation interval limits");
        var rotation = new PatrolRotation(true, 3, "4,2");
        Check(rotation.Next(100, 4)?.Key == "4" && rotation.Next(3099, 5) == null, "party interval");
        Check(rotation.Next(3200, 4) == null && rotation.Next(20000, 6)?.Key == "2" &&
              rotation.Next(20001, 7) == null && rotation.Next(23000, 8)?.Key == "4", "no duplicate observation or catch-up burst");
        Check(!rotation.Finish(24000, 24000, 9, new(10, 12), true, out var wait) && wait == null,
            "arrival respects rotation cooldown");
        Check(!rotation.Finish(26000, 26000, 10, new(10, 12), true, out var tap) &&
            tap is { Key: "2", ForegroundOnly: true }, "one final foreground-only tap");
        Check(!rotation.Finish(26800, 26500, 11, new(10, 12), true, out var stale) && stale == null &&
              !rotation.Finish(26900, 26900, 12, new(10, 12), false, out _) &&
              rotation.Finish(27000, 26910, 13, new(10, 12), true, out var done) && done == null,
            "final scan needs a fresh frame after the effect");
        Check(rotation.Finish(28000, 28000, 14, new(10, 12), false, out var end) && end == null &&
            new PatrolRotation(false, 3, "1,2").Finish(100, 100, 1, new(10, 12), false, out var off) && off == null,
            "a missing frame cannot hang a route or enable disabled rotation");
    }
}
