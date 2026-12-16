using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

internal static class SurveyChecks
{
    public static void Run()
    {
        const double scale = .5845;
        var survey = new DiscoverySurvey(new AtlasInfo(), scale);
        WorldPoint origin = new(100, 200);
        var egg = new IconHit(DiscoveryVision.Egg, 20, -16, .94, true);
        var special = egg with { Kind = DiscoveryVision.Special };
        IconLocation[] Seen(long ms, params IconHit[] hits) => survey.Add(ms, origin, hits).ToArray();
        static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
        Check(Seen(100, egg).Length == 0 && Seen(100, egg).Length == 0, "Duplicate frame");
        Check(Seen(350, egg with { InWorld = false }).Length == 0, "Missing second world observation");
        Check(Seen(600, egg) is [{ Position: var p }] && p.DistanceTo(new(111.69, 190.648)) < .001, "Direct");
        survey.Reset();
        var adjacent = egg with { Dx = 36 };
        Check(Seen(100, special, egg, adjacent).Length == 0, "Cross-frame reset");
        Check(Seen(350, adjacent, special, egg).Length == 3, "Distinct identities");
        survey.Reset();
        Check(Seen(0, egg).Length == 0 && Seen(3000, egg).Length == 0, "Expired track");
        survey.Reset();
        var unconfirmed = egg with { InWorld = false };
        var distant = egg with { Dx = 53, Dy = -42 };
        Check(Seen(0, unconfirmed).Length == 0 && Seen(250, unconfirmed).Length == 0 &&
            Seen(500, distant).Length == 0 && Seen(750, distant).Length == 0, "Two targets along one ray");
        survey.Reset();
        for (int i = 0; i < 30; i++)
            Check(Seen(i * 250, special with { Dx = 68, Dy = 0 }).Length == 0, "Stationary observer");
        survey.Reset();
        WorldPoint target = new(80, 150);
        List<IconLocation> fixes = [];
        for (int i = 0; i <= 20; i++)
        {
            WorldPoint here = new(55 + i * 2.5, 90);
            double ratio = 68 / here.DistanceTo(target);
            fixes.AddRange(survey.Add(i * 250, here, [special with
                { Dx = (target.X - here.X) * ratio, Dy = (target.Y - here.Y) * ratio }]));
        }
        Check(fixes.Count > 0 && fixes.All(f => f.Position.DistanceTo(target) < .01), "Bearings");
        survey = new DiscoverySurvey(new AtlasInfo(), scale, reviewSpecial: true);
        for (int i = 0; i < 12; i++)
            Check(Seen(250 * i, special).Length == 0 && survey.Reviewing, "Three-second brake");
        Check(Seen(3000, special).Length == 1 && survey.Review == ReviewEvent.Passed &&
              !survey.Reviewing, "First affirmative review");
        foreach (int t in new[] { 6500, 11500, 26000, 37000 })
        {
            Seen(t, special);
            Check(!survey.Reviewing, "One stop for repeated confirmation");
        }
        survey.Reset(true);
        Seen(38500, special);
        Check(!survey.Reviewing, "Retain confirmed anchor on reacquisition");
        Seen(120000, special);
        Check(!survey.Reviewing, "No repeated stop at a confirmed location later in the same patrol");
        Seen(120250, special, special with { Dx = -28 });
        Check(survey.Reviewing, "A nearby new target still triggers review");
        survey.Reset();
        for (int i = 0; i <= 12; i++)
        {
            var suspect = special with { InWorld = i == 0 || i == 5 };
            Check(Seen(250 * i, suspect, egg).All(x => x.Kind == DiscoveryVision.Egg),
                "Pre-brake and egg evidence cannot confirm a suspect");
        }
        Check(survey.Review == ReviewEvent.Rejected && !survey.Reviewing, "Unverified candidate stays off the map");
        survey.Reset();
        Seen(0, special);
        Seen(500, special);
        Seen(750, special);
        Check(Seen(4000, special).Length == 0 && survey.Reviewing, "A capture outage interrupts the review");
        survey.Reset();
        Seen(0, egg);
        Seen(250, egg);
        Check(!survey.Reviewing, "Egg-only frames never trigger a stop");
        survey.Reset();
        survey.Add(0, origin, [egg], "pixels");
        survey.Add(250, new(350, 200), [egg], "pixels");
        Check(survey.ReusedView && survey.Seen.Length == 0, "Refuse reused pixels at an unrelated place");
        survey.Reset();
        for (int i = 0; i <= 12; i++)
        {
            var ordered = i % 2 == 0
                ? new[] { special, special with { Dx = -20 } }
                : new[] { special with { Dx = -20 }, special };
            var result = Seen(i * 250, ordered);
            if (i == 12)
                Check(result.Length == 2 && result[0].Proof!.Peers.Contains(result[1].Proof!.Track),
                    "Simultaneous confirmations retain separate identities");
        }
    }
}
