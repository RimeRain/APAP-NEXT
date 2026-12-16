using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PositionContinuityChecks()
    {
        PositionContinuity filter = new();
        WorldPoint node = new(100, 100), landed = new(112, 104);
        PositionCheck Read(long t, WorldPoint? p, double? heading = 357, bool flying = false,
            long? id = null, long source = 1, int epoch = 1, bool grace = false, bool ambiguous = false,
            double score = .72, bool overlay = false)
        {
            Dictionary<string, PixelRect> hits = new();
            if (flying) hits["flying"] = default;
            Scene scene = new(id ?? t, "ap.world", overlay ? "ap.menu" : null, hits, heading, t % 360);
            MiniFix? fix = p.HasValue ? new(p, score, .2, ambiguous) : null;
            return filter.Check(scene, t, source, epoch, fix, 6.5, grace);
        }

        filter.Reset(node);
        Check(Read(0, landed) == PositionCheck.Wait && filter.Position == null, "a landing prior cannot drive");
        Check(Read(40, landed, 1) == PositionCheck.Wait && Read(60, landed, 3) == PositionCheck.Wait,
            "three frames need an 80 ms span");
        Check(Read(80, landed, 4) == PositionCheck.Accept && filter.Position == landed && !filter.Landing,
            "crossing north and turning camera retain the measured landing");
        Check(Read(130, new(111, 104), null, true) == PositionCheck.Accept,
            "ordinary travel has no extra heading gate");

        // Boss landing is deliberately far from its map pin.
        WorldPoint boss = new(98, 172);
        filter.Reset(boss);
        Check(Read(100, node) == PositionCheck.Missing && Read(180, node) == PositionCheck.Missing &&
              Read(260, node) == PositionCheck.Missing && filter.Position == null, "map pin is not boss position");
        Check(Read(350, boss) == PositionCheck.Wait && Read(460, boss) == PositionCheck.Wait &&
              Read(550, boss) == PositionCheck.Accept && filter.Position == boss, "verify the boss landing");
        filter.Reset(node);
        Read(100, landed);
        Read(150, landed);
        Check(Read(200, landed, id: 150) == PositionCheck.Wait &&
              Read(150, landed, id: 190) == PositionCheck.Wait && filter.Position == null,
              "reused capture sequence and stale timestamp cannot vote");
        Read(210, landed, source: 2);
        Check(Read(300, landed, source: 2) == PositionCheck.Wait, "a new capture binding starts a new vote");
        Read(400, landed, source: 2, epoch: 2);
        Check(Read(500, landed, source: 2, epoch: 2) == PositionCheck.Wait, "interruption clears earlier samples");
        Check(Read(1500, landed, source: 2, epoch: 2) == PositionCheck.Wait, "stale pair expires");

        foreach (var bad in new Func<PositionCheck>[]
        {
            () => Read(300, landed, null), () => Read(300, landed, double.NaN),
            () => Read(300, landed, ambiguous: true), () => Read(300, new(double.NaN, 100)),
            () => Read(300, landed, score: double.NaN), () => Read(300, landed, score: .29),
            () => Read(300, landed, overlay: true), () => Read(300, null),
            () => Read(300, landed, 72), () => Read(300, landed, flying: true), () => Read(300, node)
        })
        {
            filter.Reset(node);
            Read(100, landed);
            Read(200, landed);
            Check(bad() != PositionCheck.Accept && filter.Position == null, "reject inconsistent landing");
            Check(Read(400, landed) == PositionCheck.Wait && Read(500, landed) == PositionCheck.Wait &&
                Read(600, landed) == PositionCheck.Accept, "need independent fresh landing frames after a conflict");
        }

        filter.Reset();
        for (int i = 1; i <= 120; i++)
            Check(Read(i * 100, new(100 + i, 100), flying: true) == PositionCheck.Accept &&
                filter.Failures == 0 && !filter.Wide, "uninterrupted flight");
        for (int i = 1; i <= 6; i++)
            Check(Read(12000 + i * 50, null, grace: true) == PositionCheck.Wait && filter.Failures == 0,
                "no brakes or widening during party flash");
        WorldPoint here = new(224, 100);
        Check(Read(12400, here, flying: true) == PositionCheck.Accept, "immediate recovery after party change");
        Check(Read(12500, node) == PositionCheck.Missing && Read(12600, node) == PositionCheck.Missing &&
            filter.Wide && filter.Failures < 2 && filter.Position == here, "brief jumps neither steer nor force map");
        Check(Read(12700, here, flying: true) == PositionCheck.Accept && !filter.Wide, "no stop after brief loss");
        Read(12800, null);
        Read(13000, null);
        Check(Read(13200, null) == PositionCheck.Missing && filter.Failures >= 2, "brake only on sustained loss");
        WorldPoint near = new(228, 103);
        Check(Read(13300, near) == PositionCheck.Wait && filter.Position == here, "hold first recovery sample");
        Check(Read(13400, near, id: 13300) == PositionCheck.Wait, "duplicate cannot recover");
        Read(13500, null);
        Check(Read(13600, near) == PositionCheck.Wait && Read(13700, here) == PositionCheck.Wait,
            "recovery needs consecutive compatible coordinates");
        Check(Read(13800, here) == PositionCheck.Accept && filter.Failures == 0, "confirmed local recovery");
        for (int i = 0; i < 15; i++)
            Check(Read(14000 + i * 100, null) == PositionCheck.Missing, "local retry before map escalation");
        Check(Read(15500, null) == PositionCheck.Relocate, "long loss invokes normal map recovery");
        filter.RecheckAfterMap();
        Check(filter.Position == null && Read(16100, node) == PositionCheck.Wait &&
            Read(16200, node) == PositionCheck.Accept, "confirm new terrain after map recovery");

        filter.Reset(node);
        for (int i = 0; i < 26; i++) Read(100 * i, landed, flying: i % 2 == 0);
        Check(Read(2600, landed, flying: true) == PositionCheck.Relocate, "bounded landing when phase never settles");
        filter.RecheckAfterMap();
        Check(filter.Landing && Read(3000, boss) == PositionCheck.Missing && filter.Position == null,
            "a fallback map does not waive landing verification");
    }
}
