using System.Text.Json;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;

internal static class M2FlightRouteTests
{
    public static void Run(Action<bool, string> check)
    {
        void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { check(true, name); return; }
            throw new InvalidOperationException(name);
        }

        const string json = """
            {"schema_version":2,"observed_cruise":800,"samples":4,"spread":2,
             "confirmed_at":"2026-01-02T12:30:00.123456+00:00","policy":"hud-ocr-first-v4"}
            """;
        var speed = FlightSpeedRef.Parse(json);
        check(speed is { ObservedCruise: 800, Samples: 4, Spread: 2 } && speed.ConfirmedAt.Microsecond == 456,
            "legacy speed reference v2");
        Reject<JsonException>(() => FlightSpeedRef.Parse(json.Replace("version\":2", "version\":1")), "reject speed v1");
        Reject<JsonException>(() => FlightSpeedRef.Parse(json.Replace("800", "0")), "reject invalid cruise");

        var ledger = new VerticalLedger();
        ledger.Begin(VerticalDirection.Up, 1000, speed, 1600);
        ledger.Tick(200, FlightPosture.Airborne, true, false, false);
        check(ledger.TargetDurationMs == 500 && ledger.CompletedDurationMs == 200, "scale target only once");
        foreach (var posture in new[] { FlightPosture.Unknown, FlightPosture.Ground, FlightPosture.MountedGround })
            ledger.Tick(500, posture, true, false, false);
        ledger.Tick(500, FlightPosture.Airborne, false, false, false);
        ledger.Tick(500, FlightPosture.Airborne, true, true, false);
        ledger.Tick(500, FlightPosture.Airborne, true, false, true);
        check(ledger.RemainingDurationMs == 300 && ledger.RelativeHoldMs == 200, "freeze interrupted or unconfirmed hold");
        Reject<InvalidOperationException>(() => ledger.Begin(VerticalDirection.Up, 300, speed, 1600), "reject rescaling balance");
        ledger.Tick(299, FlightPosture.Airborne, true, false, false);
        check(ledger.RemainingDurationMs == 1, "resume with actual milliseconds");
        ledger.Tick(long.MaxValue, FlightPosture.Airborne, true, false, false);
        check(ledger.IsComplete && ledger.RelativeHoldMs == 500, "cap hold credit");
        ledger.Begin(VerticalDirection.Down, 200, speed, 800);
        ledger.Tick(100, FlightPosture.Airborne, true, false, false);
        check(ledger.RelativeHoldMs == 400, "signed descent");
        ledger.ResetOnTeleportLanding();
        check(ledger.RelativeHoldMs == 0 && ledger.TargetDurationMs == 0 && ledger.CompletedDurationMs == 0
            && !ledger.IsComplete, "reset baseline without false completion");

        const string map = "felis";
        var tp = new Teleport("start", new(10, 20), new(12, 24));
        var hold = new VerticalHold(VerticalDirection.Up, 200);
        var observe = new ObserveSnapshot("view", 90, "level", 100);
        static FlyWaypoint Fly(double x, double y) => new(x, y, 2, "normal");
        var route = new RouteSchema(map, [tp, new Takeoff(), hold, Fly(1, 2), new GroundMove(3, 4, 2), observe]);
        var parsed = RouteSchema.Parse(route.ToJson());
        check(parsed.MapId == map && parsed.Steps.SequenceEqual(route.Steps), "six commands and distinct teleport positions round-trip");
        foreach (string step in new[]
        {
            """{"type":"Teleport","tpId":"a","clickPos":{"x":1,"y":2}}""",
            """{"type":"Teleport","tpId":"a","clickPos":{},"landingPos":{"x":1,"y":2}}""",
            """{"type":"VerticalHold","direction":"Up","durationMs":0}""",
            """{"type":"VerticalHold","direction":"East","durationMs":20}""",
            """{"type":"GroundMove","x":0,"y":1,"arrivalRadius":-1}""",
            """{"type":"Takeoff","mapId":"sprout_valley"}""",
            """{"type":"Unknown"}"""
        })
            Reject<JsonException>(() => RouteSchema.Parse($$"""{"mapId":"felis","steps":[{{step}}]}"""), $"reject {step}");

        Reject<ArgumentException>(() => new RouteCursor(route, "sprout_valley", 2), "reject mixed map");
        var loop = new RouteCursor(new(map, [Fly(-3, 0), Fly(1, 0), Fly(20, 0), Fly(0, 0)]), map, 1);
        check(!loop.TryRejoin("sprout_valley", new(0, 0), 2) && !loop.TryRejoin(map, new(0, 0), 0.5)
            && loop.Index == 0, "reject wrong map and out-of-range loop crossing");
        check(!loop.TryRejoin(map, new(0, 0), 2) && loop.TryRejoin(map, new(0, 0), 3) && loop.Index == 0,
            "rejoin never advances to a closer future waypoint");
        foreach (RouteStep barrier in new RouteStep[] { tp, hold, observe, new Takeoff(), new GroundMove(0, 0, 1) })
        {
            var cursor = new RouteCursor(new(map, [Fly(10, 0), barrier, Fly(0, 0)]), map, int.MaxValue);
            check(!cursor.TryRejoin(map, new(0, 0), 1) && cursor.Index == 0, $"barrier {barrier.GetType().Name}");
        }

        var run = new RouteCursor(new(map, [hold, tp, Fly(1, 2), Fly(1, 2)]), map, 2);
        run.BeginHold(speed, 800);
        run.TickHold(100, FlightPosture.Airborne, true, false, false);
        run.TickHold(200, FlightPosture.Airborne, true, false, true);
        Reject<InvalidOperationException>(run.ConfirmCurrent, "no manual hold completion");
        check(!run.TryRejoin(map, new(1, 2), 10) && run.RemainingDurationMs == 100, "pending hold blocks recovery");
        run.TickHold(100, FlightPosture.Airborne, true, false, false);
        check(run.Current == tp && run.RelativeHoldMs == 200, "completed hold advances once");
        for (int i = 0; i < 10; i++) run.ReportStall();
        check(run.Current == tp, "cannot skip stalled teleport");
        run.ConfirmCurrent();
        check(run.RelativeHoldMs == 0 && run.Stalls == 0, "confirmed teleport clears baseline and stalls");
        check(run.TryRejoin(map, new(1, 2), 0) && run.Index == 2, "ties favor earlier waypoint");
        for (int i = 0; i < 12; i++)
        {
            run.ReportStall();
            run.ReportProgress();
        }
        check(Enumerable.Range(0, 7).Select(_ => run.ReportStall()).SequenceEqual(new[]
        {
            RecoveryStage.Recheck, RecoveryStage.Recheck, RecoveryStage.CorrectLocally, RecoveryStage.CorrectLocally,
            RecoveryStage.Reanchor, RecoveryStage.Reanchor, RecoveryStage.Reanchor
        }), "local escalation after progress resets");
        check(run.ReportStall() == RecoveryStage.Reanchor && run.Index == 2, "stalls never advance movement");
        run.ConfirmCurrent();
        check(run.Index == 3 && run.Stalls == 0, "confirmation resets stalls");
    }
}
