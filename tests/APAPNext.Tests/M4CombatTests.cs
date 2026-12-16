using System.Text.Json;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Tasks;
using static APAPNext.Games.AzurPromilia.Combat.CombatRotation;
using static APAPNext.Games.AzurPromilia.Combat.LockDecision;

internal static class M4CombatTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        void Reject(Action parse, string name)
        {
            try { parse(); }
            catch (JsonException) { check(true, name); return; }
            throw new Exception($"Accepted {name}");
        }

        const string json = """
            {"id":"burst","name":"team","reLockIntervalMs":1200,"steps":[
              {"op":"Switch","slot":1,"postDelayMs":220},{"key":"E","op":"Skill"},
              {"op":"Attack","count":4,"intervalMs":180},{"op":"HeavyAttack","holdMs":600},
              {"op":"Dodge"},{"op":"Wait","ms":400},{"op":"ReLock"}]}
            """;
        var rotation = Parse(json);
        check(rotation.Steps is [Switch { PostDelayMs: 220 }, Skill, Attack, HeavyAttack, Dodge, Wait, ReLock], "rotation primitives");
        foreach (var (before, after) in new[]
        {
            ("Switch", "Unknown"), ("slot\":1", "slot\":4"), ("\"E\"", "\"W\""), ("count\":4", "count\":0"),
            ("180", "-1"), ("600", "0"), ("400", "-2"), ("1200", "-3"), ("220", "-4"),
            ("\"ReLock\"", "\"ReLock\",\"button\":\"LeftClick\""), ("\"Dodge\"", "\"Dodge\",\"slot\":1")
        }) Reject(() => Parse(json.Replace(before, after)), $"rotation rejects {after}");

        using var stop = new CancellationTokenSource();
        var actions = new List<Step>();
        var burst = rotation with { ReLockIntervalMs = 0, Steps = [new Attack(2, 1), new ReLock(), new Dodge()] };
        try
        {
            await burst.RunAsync((step, token) =>
            {
                actions.Add(step);
                if (step is ReLock) stop.Cancel();
                return Task.CompletedTask;
            }, stop.Token);
            throw new Exception("Rotation ignored cancellation");
        }
        catch (OperationCanceledException)
        {
            check(actions is [Attack { Count: 1 }, Attack { Count: 1 }, ReLock], "cancel before next combat action");
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var waiting = rotation with { ReLockIntervalMs = 20, Steps = [new Wait(10000)] };
        actions.Clear();
        try
        {
            await waiting.RunAsync((step, token) =>
            {
                actions.Add(step);
                deadline.Cancel();
                return Task.CompletedTask;
            }, deadline.Token);
            throw new Exception("Wait ignored cancellation");
        }
        catch (OperationCanceledException)
        {
            check(actions is [ReLock { Button: "MiddleClick" }], "periodic re-lock interrupts long wait");
        }

        var exit = new LockOnReticleDetector.ExitCheck();
        check(exit.Observe(0, false) == AdjustViewAndMiddleClick, "request review");
        exit.ConfirmReviewInput(50);
        foreach (int ms in new[] { 400, 900, 1400, 1799 })
            check(exit.Observe(ms, false) == AwaitReview, $"no early exit at {ms}");
        check(exit.Observe(1800, false) == Ended, "confirmed absence");
        check(exit.Observe(1850, true) == Fighting && exit.Observe(1900, false) == AdjustViewAndMiddleClick,
            "reticle resets absence");
        check(exit.Observe(2000, false, true) == Fighting, "combat UI veto");
        foreach (int ms in new[] { 2100, 2600, 3100, 3600, 4100 })
            check(exit.Observe(ms, false) != Ended, $"no exit without review at {ms}");
        exit.ConfirmReviewInput(4100);
        check(exit.Observe(4200, false) == AwaitReview && exit.Observe(6000, false) == AdjustViewAndMiddleClick,
            "review needs fresh evidence after gaps");

        var tracker = new DungeonChestTracker();
        check(tracker.Observe(0, -400, 1000).TurnDeg == -18 && tracker.Observe(250, 100, 1000).TurnDeg == 6, "signed capped turn");
        check(tracker.Observe(500, 30, 1000, 10).ForwardMs == 1200, "center tolerance and far pulse");
        check(tracker.Observe(1949, 0, 1000) == default && tracker.Observe(1950, 0, 1000).ForwardMs == 400, "settle then conservative pulse");
        check(tracker.Observe(2000, 0, 1000, interactionVisible: true).Stop, "interaction interrupts pulse");
        check(tracker.Observe(2300, 0, 1000, 1).Stop, "avoid overshoot");

        const string manifest = """
            {"points":[{"pointId":"spot_1","region":"valley","tpId":"north","targetYawDeg":135,
             "pitchResetAction":"level","settleMs":450,"note":"崖边"}]}
            """;
        var points = DailyChestManifest.Parse(manifest);
        check(DailyChestManifest.Parse(points.ToJson()).Points.Single() == points.Points.Single(), "manifest round trip");
        check(DailyChestManifest.CapturePath("data", new(2026, 1, 2), "spot_1") ==
            Path.Combine("data", "captures", "daily_chest", "2026-01-02", "spot_1.jpg"), "daily archive");
        Reject(() => DailyChestManifest.Parse(manifest.Replace("450", "-1")), "negative settle");
        Reject(() => DailyChestManifest.Parse(manifest.Replace("spot_1", "../bad")), "path traversal");
        Reject(() => DailyChestManifest.CapturePath("data", default, "CON"), "reserved filename");
        Reject(() => new DailyChestManifest([points.Points[0], points.Points[0]]).ToJson(), "duplicate capture");
    }
}
