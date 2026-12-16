using System.Text.Json;
using APAPNext.Core.Screen;
using APAPNext.Core.Storage;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Tasks;
using static APAPNext.Tasks.PatrolTask.ActionKind;

internal static class M5TaskTests
{
    private static readonly FlightSpeedRef Speed = new(2, 600, 5, 10, DateTimeOffset.UnixEpoch, "median");
    private static readonly RouteSchema Route = new("map", [new GroundMove(10, 0, 1), new Takeoff(),
        new VerticalHold(VerticalDirection.Up, 500), new FlyWaypoint(30, 0, 1, "normal"),
        new Teleport("tp", new(1, 2), new(3, 4)), new ObserveSnapshot("obs", 90, "reset", 0)]);

    public static async Task RunAsync(Action<bool, string> check)
    {
        var goal = new FlyWaypoint(35.7, 2592.7, 25, "cruise");
        var start = new MapAnchor("map", 10, -806.9, 2389.8, 6);
        var pulse = new ScanPulse();
        var switches = new List<char>();
        Task Tap(char key) { switches.Add(key); return Task.CompletedTask; }
        check(await pulse.TryAsync(0, false, Tap) == null && await pulse.TryAsync(100, true, Tap) == '1' &&
            pulse.Settling(950) && !pulse.Settling(951), "first horizontal pulse starts bounded HUD debounce");
        check(await pulse.TryAsync(4599, true, Tap) == null && await pulse.TryAsync(4600, true, Tap) == '2',
            "pulse respects 4.5 second cooldown");
        check(await pulse.TryAsync(9100, false, Tap) == null && await pulse.TryAsync(20000, true, Tap) == '3' &&
            await pulse.TryAsync(20001, true, Tap) == null && await pulse.TryAsync(24500, true, Tap) == '1' &&
            new string(switches.ToArray()) == "1231", "paused scan resumes in order without bursts");
        try
        {
            await pulse.TryAsync(29000, true, _ => Task.FromCanceled(new CancellationToken(true)));
            throw new Exception("Cancelled pulse completed");
        }
        catch (OperationCanceledException) { }
        check(!pulse.Settling(29000) && await pulse.TryAsync(29001, true, Tap) == '2',
            "cancelled tap does not advance sequence or start debounce");
        var worker = new ScanWorker();
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool submitted = worker.Offer(0, () =>
        {
            barrier.Task.GetAwaiter().GetResult();
            return (100, 200, 150d);
        });
        try
        {
            check(submitted && !worker.Offer(220, () => null) && worker.Collect() == null,
                "busy scan never queues behind a previous capture or blocks control");
        }
        finally { barrier.SetResult(); }
        await worker.DrainAsync();
        check(!worker.Offer(150, () => null) && worker.Offer(200, () => null),
            "scan sampling respects 200ms budget");
        await worker.DrainAsync();
        var signal = new WaterSignal(0);
        var arrow = new APAPNext.Games.AzurPromilia.HeadingVector(0, 1);
        check(signal.Observe(50, 50, arrow, true, false) == WaterSignal.Decision.Wait &&
            signal.Observe(100, 100, arrow, true, false) == WaterSignal.Decision.Move,
            "water requires two distinct matching frames");
        check(signal.Observe(150, 150, null, true, true) == WaterSignal.Decision.Wait &&
            signal.Observe(200, 200, arrow, true, false) == WaterSignal.Decision.Wait &&
            signal.Observe(250, 250, arrow, true, false) == WaterSignal.Decision.Move,
            "water arrow flicker interrupts forward and needs two new confirmations");
        check(signal.Observe(300, 300, arrow, false, true) == WaterSignal.Decision.Wait &&
            signal.Reason.Contains("升降控件") && signal.Observe(350, 350, arrow, true, false) == WaterSignal.Decision.Wait &&
            signal.Observe(400, 400, arrow, true, false) == WaterSignal.Decision.Move &&
            signal.Observe(450, 450, new(0, -1), true, true) == WaterSignal.Decision.Recheck,
            "water HUD loss and repeated interruptions force map recheck");
        var stale = new WaterSignal(0);
        check(stale.Observe(230, 10, arrow, true, false) == WaterSignal.Decision.Wait &&
            stale.Observe(260, 250, new(.75f, 0), true, false) == WaterSignal.Decision.Wait &&
            stale.Reason.Contains("0.80") && stale.Reject(1500, false, "no frames") == WaterSignal.Decision.Timeout,
            "water stale or weak data cannot sustain input or wait forever");
        var gap = new WaterSignal(0);
        gap.Observe(50, 50, arrow, true, false);
        gap.Observe(100, 100, arrow, true, false);
        check(gap.Observe(330, 330, arrow, true, true) == WaterSignal.Decision.Wait &&
            gap.Observe(340, 330, arrow, true, false) == WaterSignal.Decision.Wait &&
            gap.Observe(380, 380, arrow, true, false) == WaterSignal.Decision.Wait &&
            gap.Observe(430, 430, arrow, true, false) == WaterSignal.Decision.Move,
            "water delayed and duplicate frames cannot confirm motion");
        var water = new WaterLeg(start, goal, 3.2768, 804);
        check(Math.Abs(water.Turn(0) - 76.46) < .1 && !water.Advance(.21, 76, 800),
            "waterfall direct bearing and stale frame guard");
        check(water.Advance(.1, 76, 900) && Math.Abs(water.Meters - .9) < .001 &&
            water.Advance(.1, 76, 2500) && water.Speed == 8.04, "water speed panel and outlier fallback");
        while (water.Advance(.1, 76, null)) { }
        check(water.Recheck && water.Meters is >= 60 and < 61 && water.Seconds < 8,
            "waterfall long leg requires intermediate map check");
        var slow = new WaterLeg(start, goal, 3.2768, 500);
        while (slow.Advance(.1, 76, null)) { }
        check(slow.Seconds is >= 8 and < 8.2 && slow.Meters < 60, "water leg time limit");
        var near = start with { X = goal.X - 30, Y = goal.Y };
        var approach = new WaterLeg(near, goal, 3.2768, 804);
        while (approach.Advance(.1, 90, 804)) { }
        check(approach.Meters < 7 && !near.Covers(goal), "integrated approach only requests recheck");
        var first = near with { X = goal.X };
        var second = first with { Time = 20, X = goal.X + 2 };
        check(!first.Confirms(first, goal) && !first.Confirms(second with { MapId = "other" }, goal) &&
            !first.Confirms(second with { Margin = 24 }, goal) && !first.Confirms(second with { X = goal.X + 10 }, goal),
            "map arrival rejects repeated frames, wrong map, excess error and drift");
        var flight = new PatrolTask(new("map", [goal]), Speed);
        var verified = new PatrolTask.Observation(30, "map", null, FlightPosture.Airborne, MapArrival: (first, second));
        flight.Next(verified with { AtMs = 25, Obscured = true });
        flight.Next(verified with { AtMs = 26, MapArrival = (near, second) });
        check(flight.Index == 0, "water arrival requires clear HUD and two measured positions");
        flight.Next(verified);
        check(flight.Index == 1, "verified map arrival completes only the current flight waypoint");

        var terminal = new PatrolTask(new("map", [goal]), Speed);
        int calls = 0;
        var finishCommands = new List<PatrolTask.ActionKind>();
        await terminal.RunAsync(1, _ => ++calls == 1 ? Task.FromResult(verified) : throw new Exception("extra fix"),
            (_, cmd, _) => { finishCommands.Add(cmd.Kind); return Task.CompletedTask; }, _ => 0, () => { }, CancellationToken.None);
        check(finishCommands is [Brake], "terminal flight dispatches exactly one brake");
        check(calls == 1, "terminal water arrival does not request another minimap fix");

        var departure = new Teleport("start", new(-900, 200), new(-850, 212));
        var hovering = new PatrolTask(new("map", [departure, new Takeoff(),
            new VerticalHold(VerticalDirection.Up, 5500)]), Speed);
        var atTp = new PatrolTask.Observation(0, "map", departure.LandingPos, FlightPosture.Airborne, LandedAt: "start");
        hovering.Next(atTp);
        hovering.Next(atTp with { AtMs = 100, Position = departure.ClickPos });
        hovering.Next(atTp with { AtMs = 160, Position = departure.ClickPos });
        check(hovering.Index == 0, "hover near click position cannot prove landing");
        hovering.Next(atTp with { AtMs = 220 });
        check(hovering.Index == 0, "single hovering observation cannot confirm TP");
        hovering.Next(atTp with { AtMs = 280 });
        check(hovering.Index == 1 && hovering.Next(atTp with { AtMs = 340 }).Kind == Wait && hovering.Index == 2,
            "verified hover skips redundant takeoff");
        check(hovering.Next(atTp with { AtMs = 400, Cruise = 0 }).HoldMs == 5500,
            "zero horizontal speed after takeoff uses authored climb time");
        check(hovering.Next(atTp with { AtMs = 460 }).HoldMs == 5500,
            "no confirmed input cannot debit hover");
        check(hovering.Next(atTp with { AtMs = 520, ConfirmedHoldMs = 60 }).HoldMs == 5440,
            "only confirmed hold interval is credited after hover");
        var walk = new PatrolTask(new("map", [departure, new GroundMove(1, 2, 1)]), Speed);
        walk.Next(atTp);
        walk.Next(atTp with { AtMs = 50 });
        walk.Next(atTp with { AtMs = 100 });
        check(walk.Index == 0, "hover does not authorize a ground departure");
        var tpRoute = new RouteSchema("map", [departure, new Takeoff()]);
        var runner = new PatrolTask(tpRoute, Speed);
        List<RouteStep?> sent = [];
        var frames = new Queue<PatrolTask.Observation>([
            new(100, "map", new(0, 0), FlightPosture.Ground),
            new(3400, "map", departure.ClickPos, FlightPosture.Ground, LandedAt: "start"),
            new(4000, "map", departure.LandingPos, FlightPosture.Ground, LandedAt: "start"),
            new(4050, "map", departure.LandingPos, FlightPosture.Ground, LandedAt: "start"),
            new(4100, "map", departure.LandingPos, FlightPosture.Ground),
            new(4150, "map", departure.LandingPos, FlightPosture.Airborne),
            new(4200, "map", departure.LandingPos, FlightPosture.Airborne)
        ]);
        await runner.RunAsync(1, _ =>
        {
            if (sent.Count == 0) throw new Exception("waited for pose before departure");
            return Task.FromResult(frames.Dequeue());
        }, (_, command, _) =>
        {
            if (command.Step is Takeoff && frames.Count != 2) throw new Exception("premature takeoff");
            sent.Add(command.Step);
            return Task.CompletedTask;
        }, _ => 0, () => { }, default);
        check(sent is [Teleport, Takeoff], "departure dispatched once before first fix, takeoff after verified landing");
        var map = new APAPNext.Games.AzurPromilia.MapRegistration("map", 1, 1.5, .08, -100, 205, 30, 24, 1);
        var xy = map.ToWorld(700, 300);
        var projected = TeleportProjection.Project(map, new(xy.X, xy.Y), 1400, 1000);
        check(projected.Visible && Math.Abs(projected.X - .5) < .0001 && Math.Abs(projected.Y - .3) < .0001,
            "TP projection inverts rotated registration");
        var edge = new TeleportProjection(3, -1);
        var drag = edge.Plan(0, .49);
        check(!edge.Visible && drag.Dx == -.46 && drag.Dy == .39, "offscreen TP requests bounded pan toward map center");
        check(!new TeleportProjection(.8, .2).Visible && !new TeleportProjection(.73, .80).Visible,
            "map controls excluded from TP clicks");
        check(Enumerable.Range(0, 3).Select(i => edge.Plan(i, .49).At(0)).Distinct().Count() == 3 &&
            (from x in new[] { -3d, 3 } from y in new[] { -3d, 3 } from i in Enumerable.Range(0, 3)
             from k in Enumerable.Range(0, 13) select new TeleportProjection(x, y).Plan(i, .49).At(k))
                .All(p => new TeleportProjection(p.X, p.Y).Visible), "full drag stays inside map and rotates start");
        check(edge.MeasuredGain(edge, drag) == 0 && Math.Abs(edge.MeasuredGain(
            new(edge.X + drag.Dx / 2, edge.Y + drag.Dy / 2), drag) - .5) < .001, "measure actual map displacement");
        Patrol(check);
        Menu(check);
        Catalog(check);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        bool released = false;
        try
        {
            await new PatrolTask(Route, Speed).RunAsync(1, _ => throw new Exception("unexpected read"),
                (_, _, _) => throw new Exception("unexpected input"), _ => throw new Exception(), () => released = true, stop.Token);
            throw new Exception("Cancellation ignored");
        }
        catch (OperationCanceledException) { check(released, "M5 cancellation precedes observation and releases input"); }

        var root = Directory.CreateTempSubdirectory("apap-m5-");
        try { await Chest(root.FullName, check); }
        finally { root.Delete(true); }
    }

    private static void Patrol(Action<bool, string> check)
    {
        var patrol = new PatrolTask(Route, Speed);
        var ground = new PatrolTask.Observation(0, "map", new(0, 0), FlightPosture.Ground, CameraDeg: 350);
        var air = ground with { Posture = FlightPosture.Airborne, Cruise = 300 };
        check(patrol.Next(ground) is { Step: GroundMove, TurnDeg: 100 }, "M5 compass course across north");
        patrol.Next(ground with { AtMs = 50, Position = new(10, 0) });
        check(patrol.Index == 0, "single sample cannot confirm arrival");
        patrol.Next(ground with { AtMs = 100, Position = new(10, 0) });
        check(patrol.Next(ground with { AtMs = 150 }).Step is Takeoff && patrol.Index == 1, "M5 takeoff requires evidence");
        patrol.Next(air with { AtMs = 200 });
        check(patrol.Next(air with { AtMs = 250 }).HoldMs == 1000, "M5 cruise conversion once");
        patrol.Next(air with { AtMs = 550, ConfirmedHoldMs = 300 });
        patrol.Next(air with { AtMs = 550, ConfirmedHoldMs = 300 });
        patrol.Next(air with { AtMs = 580, Interrupted = true, ConfirmedHoldMs = 30 });
        check(patrol.Next(air with { AtMs = 600, Cruise = 600 }).HoldMs == 700 && patrol.RelativeHoldMs == 300,
            "M5 interruption and duplicate cannot debit hold");
        patrol.Next(air with { AtMs = 1300, ConfirmedHoldMs = 700 });
        patrol.Next(air with { AtMs = 1400, Position = new(30, 0) });
        patrol.Next(air with { AtMs = 1450, Position = new(30, 0) });
        check(patrol.Next(air with { AtMs = 1500 }).Step is Teleport && patrol.RelativeHoldMs == 1000,
            "M5 teleport dispatch preserves ledger");
        patrol.Next(ground with { AtMs = 5000, LandedAt = "tp" });
        check(patrol.RelativeHoldMs == 1000, "one landing frame does not clear ledger");
        patrol.Next(ground with { AtMs = 5050, LandedAt = "tp" });
        check(patrol.RelativeHoldMs == 0 && patrol.Next(ground with { AtMs = 5100 }).Step is ObserveSnapshot,
            "M5 late landing resets vertical ledger");
        patrol.Next(ground with { AtMs = 5150, CapturedPoint = "obs" });
        check(patrol.Next(ground with { AtMs = 5200 }).Kind == Finished, "M5 confirmed observation completes route");

        var path = new RouteSchema("map", [new GroundMove(10, 0, 1), new GroundMove(20, 0, 1),
            new Takeoff(), new GroundMove(21, 0, 1)]);
        var resume = new PatrolTask(path, Speed);
        resume.Next(ground with { Interrupted = true });
        resume.Next(ground with { AtMs = 1, Position = new(21, 0) });
        check(resume.Index == 0, "M5 rejoin cannot select a later waypoint");
        resume.Next(ground with { AtMs = 51, Position = new(10, 0) });
        resume.Next(ground with { AtMs = 101, Position = new(0, 0) });
        check(resume.Index == 0, "one-frame jitter cannot advance cursor");
        resume.Next(ground with { AtMs = 151, Position = new(10, 0) });
        check(resume.Next(ground with { AtMs = 201, Position = new(10, 0) }).Kind == Coast && resume.Index == 1,
            "adjacent ground moves preserve forward lease");
        resume.Next(ground with { AtMs = 251, Position = new(20, 0) });
        resume.Next(ground with { AtMs = 301, Position = new(20, 0) });
        for (int i = 1; i <= 10; i++) resume.Next(ground with { AtMs = i * 2000, Posture = FlightPosture.Unknown });
        check(resume.Index == 2 && resume.Stalls == 0, "M5 unknown posture is not a physical stall");
        var stalled = new PatrolTask(path, Speed);
        ground = ground with { CameraDeg = 90 };
        stalled.Next(ground);
        var stages = Enumerable.Range(1, 7).Select(i => stalled.Next(ground with { AtMs = i * 1600 }).Recovery).ToArray();
        check(stages.Distinct().SequenceEqual(new RecoveryStage?[] { RecoveryStage.Recheck, RecoveryStage.CorrectLocally,
            RecoveryStage.Reanchor }) && stalled.Index == 0, "M5 stall budget does not prove arrival");
        check(!stalled.TryAbandonBlockedPoint(), "stall count without real anchor cannot skip");
        var blocked = new PatrolTask(path, Speed);
        blocked.Next(ground);
        for (int i = 1; i <= 5; i++) blocked.Next(ground with { AtMs = i * 1600 });
        blocked.ConfirmReanchor();
        check(!blocked.TryAbandonBlockedPoint(), "anchor must be followed by a retry");
        for (int i = 6; i <= 8; i++) blocked.Next(ground with { AtMs = i * 1600 });
        check(blocked.TryAbandonBlockedPoint() && blocked.Index == 1 && !blocked.TryAbandonBlockedPoint(),
            "bounded recovery only abandons one adjacent movement");
        stalled.Next(ground with { AtMs = 12000 });
        stalled.Next(ground with { AtMs = 14000 });
        stalled.Next(ground with { AtMs = 14100, Position = new(5, 0) });
        check(stalled.Stalls == 0, "M5 distance progress clears local stalls");
        for (int i = 1; i <= 9; i++) stalled.Next(ground with { AtMs = 14100 + i, Position = null });
        check(stalled.Index == 0 && stalled.Next(ground with { AtMs = 16000 }).Kind == Execute && stalled.Stalls == 0,
            "M5 loss of localization cannot skip a waypoint");
        var fly = new PatrolTask(new("map", [new FlyWaypoint(500, 0, 5, "normal")]), Speed);
        fly.Next(air);
        foreach (int ms in new[] { 50, 100, 150 }) fly.Next(air with { AtMs = ms, Position = new(500, 0) });
        check(fly.Index == 0 && fly.Stalls == 0, "coordinate jump cannot advance or count as a stall");
        check(fly.Next(ground with { AtMs = 200 }).Kind == Wait && fly.Next(ground with { AtMs = 400 }).Step is Takeoff,
            "persistent grounding allows takeoff only on an air leg");
        var scan = new PatrolTask(new("map", [new FlyWaypoint(500, 0, 5, "normal")]), Speed);
        check(scan.Next(air with { Reticle = true, CombatUi = true, Position = new(0, 0), CameraDeg = 90 }).Kind == Execute &&
            scan.Next(air with { AtMs = 100, Obscured = true }).Kind == Wait && !scan.InCombat,
            "patrol ignores combat observations but still pauses for overlays");
        var battle = new PatrolTask(new("map", [new VerticalHold(VerticalDirection.Down, 500)]), Speed,
            new("rotation", "test", 0, [new CombatRotation.Dodge()]));
        battle.Next(air);
        check(battle.Next(air with { AtMs = 100, Reticle = true, ConfirmedHoldMs = 100 }).Kind == Fight
            && battle.Next(air with { AtMs = 200 }).Kind == Review && battle.RemainingDurationMs == 1000,
            "M5 combat preempts hold and requests review");
        check(battle.Next(air with { AtMs = 500, CombatUi = true }).Kind == Fight
            && battle.Next(air with { AtMs = 600 }).Kind == Review, "M5 combat UI revokes pending exit");
        for (int ms = 900; ms <= 2400; ms += 300)
            if (battle.Next(air with { AtMs = ms }).Kind != Wait) throw new Exception("Premature combat exit");
        check(battle.Next(air with { AtMs = 2500 }).HoldMs == 1000, "M5 resume on fresh post-review posture");
        var hit = new Discovery("egg", "map", 1, 2, "hud", "f");
        check(PatrolTask.UniqueHits([hit, hit with { Source = "world" }, hit with { Kind = "special_kibo" },
            hit with { Kind = "other_icon" }, hit with { FrameId = "g" }]).Count() == 3, "M5 same-frame discovery identity");
    }

    private static void Menu(Action<bool, string> check)
    {
        var area = new ScreenArea(0.2, 0.2, 0.1, 0.1);
        var model = new ScreenModel { DangerWords = ["risk"], Pages = new()
        {
            ["start"] = new(ScreenLayer.BasePage, ["a"]), ["via"] = new(ScreenLayer.BasePage, ["b"]),
            ["end"] = new(ScreenLayer.BasePage, ["c"]),
            ["popup"] = new(ScreenLayer.Overlay, ["p"], Interactions: new() { ["close"] = area })
        } };
        var graph = new PageGraph([new("direct", "start", "end", 1, PageAction.Escape),
            new("detour", "start", "via", 2, PageAction.Escape), new("finish", "via", "end", 2, PageAction.Escape),
            new("risk", "end", "start", 1, PageAction.Click, "pay", PagePermission.Purchase)]);
        var menu = new MenuNavigationTask(model, graph, "end");
        MenuNavigationTask.Evidence Hits(params string[] ids) => new(ids.ToHashSet());
        check(menu.Next(Hits("a", "p")).Dismiss?.Area == area, "M5 registered overlay precedes navigation");
        var popup = Hits("a") with { OverlayDetected = true, CloseButtons = [area], Text = [new(area, "risk")] };
        check(menu.Next(popup).Dismiss?.Action == EscapeAction.Escape && menu.Next(popup).Outcome == MenuNavigationTask.Outcome.Blocked,
            "M5 risky popup bounded escape");
        check(menu.Next(Hits("a")).Edge?.Id == "direct" && menu.Next(Hits("a")).Edge?.Id == "detour"
            && menu.Next(Hits("b")).Edge?.Id == "finish" && menu.Next(Hits("c")).Outcome == MenuNavigationTask.Outcome.Arrived,
            "M5 failed edge reroutes from actual page");
        check(new MenuNavigationTask(model, graph, "start").Next(Hits("c")).Outcome == MenuNavigationTask.Outcome.Blocked,
            "M5 purchase edge denied by default");
    }

    private static async Task Chest(string root, Action<bool, string> check)
    {
        // Single JPEG codec fixture for file persistence only; no capture or vision simulation.
        var jpeg = Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAACP/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AP7//2Q==");
        var path = Path.Combine(root, "test.db");
        var day = new DateOnly(2026, 12, 16);
        var point = new DailyChestManifest.Point("first", "region", "tp", 90, "level", 0, "note");
        var manifest = new DailyChestManifest([point, point with { PointId = "bad" }, point with { PointId = "last" }]);
        var order = new List<string>();
        var failures = new List<DailyChestSnapshotTask.Failure>();
        using (var db = new AppDb(path))
        {
            await DailyChestSnapshotTask.RunAsync(42, manifest, day, root, db, (p, _) =>
            {
                order.Add(p.PointId);
                return p.PointId == "bad" ? throw new TimeoutException() : Task.FromResult(new RoutePoint(3, 4));
            }, (yaw, _) => { order.Add(yaw.ToString()); return Task.CompletedTask; },
                (preset, _) => { order.Add(preset); return Task.CompletedTask; },
                _ => { order.Add("save"); return Task.FromResult<ReadOnlyMemory<byte>>(jpeg); }, failures.Add, () => { }, default);
        }
        check(order.SequenceEqual(["first", "90", "level", "save", "bad", "last", "90", "level", "save"])
            && failures is [{ RunId: 42, PointId: "bad", Error: TimeoutException }], "M5 isolated point error and action order");
        using var reopened = new AppDb(path);
        var rows = reopened.Snapshots(day).Select(r => r.Item).ToArray();
        check(rows is [{ PointId: "first" }, { PointId: "last" }] && rows.All(r => r is { Status: ReviewStatus.Pending,
            X: 3, Y: 4, Note: "note" } && Path.Combine(root, r.RelativePath) == DailyChestManifest.CapturePath(root, day, r.PointId)
            && File.ReadAllBytes(Path.Combine(root, r.RelativePath)).SequenceEqual(jpeg)), "M5 SQLite reopen and dated JPEG archive");
        using var stop = new CancellationTokenSource();
        try
        {
            await DailyChestSnapshotTask.RunAsync(43, new([point with { SettleMs = 5000 }]), day, root, reopened,
                (_, _) => Task.FromResult(new RoutePoint(1, 2)), (_, _) => Task.CompletedTask,
                (_, _) => { stop.Cancel(); return Task.CompletedTask; }, _ => throw new Exception("Unexpected capture"),
                failures.Add, () => { }, stop.Token);
            throw new Exception("Ignored cancellation while settling");
        }
        catch (OperationCanceledException)
        {
            check(failures.Count == 1 && reopened.Snapshots(day).Count == 2, "M5 cancellation bypasses point error handling");
        }
    }

    private static void Catalog(Action<bool, string> check)
    {
        void Reject(Action action, string label)
        {
            try { action(); }
            catch (Exception e) when (e is ArgumentException or JsonException) { check(true, "M5 rejects " + label); return; }
            throw new Exception("Accepted " + label);
        }
        check(TaskCatalog.Entries.Length == 4 && TaskCatalog.Validate("shiny", Route, Speed,
            new CombatRotation("a", "b", 0, [new CombatRotation.Dodge()])).RequiresRotation, "M5 task metadata");
        Reject(() => TaskCatalog.Validate("other"), "unknown task");
        Reject(() => TaskCatalog.Validate("patrol"), "missing route");
        Reject(() => TaskCatalog.Validate("patrol", Route, Speed with { Samples = 0 }), "invalid speed");
        Reject(() => TaskCatalog.Validate("shiny", Route, Speed), "missing rotation");
        Reject(() => TaskCatalog.Validate("menu", destination: " "), "blank destination");
        Reject(() => TaskCatalog.Validate("daily_chest", manifest: new([])), "empty manifest");
    }
}
