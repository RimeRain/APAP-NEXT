using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void ChestPerceptionAndFlightChecks()
    {
        var rewards = new ChestRewardTracker();
        Check(rewards.Observe(1, 100, true, 200, false).ConfirmedAtMs == 100, "initial payout");
        Check(rewards.Observe(2, 200, true, null, false).Kind == RewardKind.None, "icon alone is insufficient");
        Check(rewards.Observe(3, 300, true, 200, true).ConfirmedAtMs == 100, "delayed essence is same popup");
        rewards.Observe(4, 400, false, null, false);
        rewards.Observe(5, 999, false, null, false);
        Check(rewards.Observe(6, 1000, true, 200, false).ConfirmedAtMs == 100, "599ms absence not enough");
        rewards.Observe(7, 1100, false, null, false);
        rewards.Observe(7, 1800, false, null, false);
        Check(rewards.Observe(8, 1850, true, 200, false).ConfirmedAtMs == 100, "duplicate cannot prove absence");
        rewards.Observe(9, 1900, false, null, false);
        rewards.Observe(10, 2500, false, null, false);
        var next = rewards.Observe(11, 2550, true, 200, false);
        Check(next.ConfirmedAtMs == 2550 && next.MeetsThreshold(200), "600ms closes; nearby identical payout valid");
        Check(rewards.Observe(12, 2550, true, 215, false) == next, "frozen timestamp ignored");
        Check(rewards.Observe(13, 8500, true, 200, false).ConfirmedAtMs == 2550, "gap without evidence not absence");
        rewards.ChangeSource();
        Check(rewards.Observe(13, 8500, true, null, false).YuniAmount == null, "source change clears cached amount");
        Check(rewards.Observe(14, 8600, true, 200, false).ConfirmedAtMs == 2550, "source change preserves popup");
        rewards.Reset();
        Check(!rewards.Observe(0, 10, true, 199, false).MeetsThreshold(200), "low amount");
        Check(!rewards.Observe(0, 20, true, 17, false).MeetsThreshold(200), "no addition across reads");
        Check(rewards.Observe(0, 30, false, null, true).MeetsThreshold(200), "essence accepted");
        Check(!new RewardEvidence(RewardKind.Both, 215, 0).MeetsThreshold(200), "incomplete both evidence");
        Check(!new RewardEvidence(RewardKind.None, 215).MeetsThreshold(200), "kind required");

        var cfg = new ChestHandoffOptions
        {
            Flight = new(AscendMetersPerSecond: 8, DescendMetersPerSecond: 6),
            LaunchLiftMeters = 2
        };
        cfg.Validate();
        Waypoint[] path = [new(1, 1, AltitudeSeconds: 2), new(4, 5, AltitudeSeconds: -1)];
        Close(ChestFlightMath.ArrivalZ(100, path, cfg), 112, "signed ascent and descent after launch");
        Check(ChestFlightMath.VerticalMs(-12, cfg) == -300, "limited descent pulse");
        Check(ChestFlightMath.VerticalMs(.1, cfg) == 0, "avoid residual pulse");
        Check(ChestFlightMath.VerticalMs(1, cfg) == 125, "correct vertical calibration");
        Check(ChestFlightMath.StandingZ(12, 22, 21.8, 2) == 22, "raised landing");
        Check(ChestFlightMath.StandingZ(12, 22, 12.2, 2) == 12, "ignore ceiling");
        Check(ChestFlightMath.StandingZ(null, 22, 10, 2) == null, "unknown terrain and unrelated obstacle");
        Check(ChestFlightMath.ForwardMs(2.9, 2.5, cfg) == 0, "reserve dismount lead");
        Check(ChestFlightMath.ForwardMs(12, 2.5, cfg) == cfg.MaxForwardMs, "bounded approach");
        Check(ChestFlightMath.ForwardMs(3.5, 2.5, cfg) is > 0 and < 100, "distance-based short approach");
        Check(ChestFlightMath.Sweep(355, 45, true).SequenceEqual([355, 310, 400]), "forced sector");
        var scan = ChestFlightMath.Sweep(355, 45, false).ToArray();
        Check(Enumerable.Range(0, 360).All(a => scan.Min(b => Math.Abs(Geometry.Turn(a, b))) <= 22.5),
            "wraparound and full sweep");
    }
}
