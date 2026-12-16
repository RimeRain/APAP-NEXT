using APAPNext.Core.Engine;
using APAPNext.Core.Vision;
using APAPNext.Core.Screen;
using APAPNext.Core.Storage;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Tasks;
using OpenCvSharp;

internal static class PerceptionTests
{
    private sealed class Inputs : IInputBackend
    {
        public HashSet<ushort> Held { get; } = [];
        public bool IsHeld(ushort key) => Held.Contains(key);
        public int Releases;
        public ushort Last;
        public List<ushort> Taps { get; } = [];
        public void ReleaseAll() { Held.Clear(); Releases++; }
        public Task KeyTapAsync(ushort key, CancellationToken token, int holdMs = 45)
        {
            token.ThrowIfCancellationRequested();
            Taps.Add(key);
            Last = key;
            return Task.CompletedTask;
        }
        public void Sustain(ushort key) => Held.Add(key);
        public void KeyDown(ushort key, int maximumMs = 15000) => throw new NotSupportedException();
        public void KeyUp(ushort key) => throw new NotSupportedException();
        public Task MouseTapAsync(bool middle, int holdMs, CancellationToken token) => throw new NotSupportedException();
        public void MoveMouseRelative(int dx, int dy) => throw new NotSupportedException();
        public Task DragNormalizedAsync(PointerDrag drag, CancellationToken token) => throw new NotSupportedException();
        public Task ClickMapAsync(double x, double y, CancellationToken token) => throw new NotSupportedException();
        public void ClickNormalized(double x, double y, bool right = false) => throw new NotSupportedException();
    }

    public static async Task RunAsync(Action<bool, string> check)
    {
        OcrLine Label(string text, double confidence = .99) => new(text, confidence, new Rect(100, 100, 80, 24));
        var cityLabel = Label("弗利斯城邦");
        var valleyLabel = Label("新芽山谷");
        var worldLabel = Label("世界地图");
        var cityMap = AdventureMap.Resolve([], [cityLabel], [worldLabel], []);
        var valleyMap = AdventureMap.Resolve([Label("冒险地图")], [valleyLabel], [worldLabel], []);
        var overview = AdventureMap.Resolve([], [], [], [valleyLabel, cityLabel]);
        check(cityMap.Region == "felis" && cityMap.ButtonFor("felis") == null &&
            cityMap.ButtonFor("sprout_valley") == worldLabel, "city adventure only opens world for different target");
        check(valleyMap.Region == "sprout_valley" && valleyMap.ButtonFor("felis") == worldLabel &&
            valleyMap.ButtonFor("sprout_valley") == null, "valley adventure reverse switch");
        check(overview.Layer == MapLayer.World && overview.ButtonFor("felis") == cityLabel &&
            overview.ButtonFor("sprout_valley") == valleyLabel, "world map unique region entrances");
        check(AdventureMap.Resolve([worldLabel], [], [], [cityLabel, cityLabel]).ButtonFor("felis") == null &&
            AdventureMap.Resolve([worldLabel], [], [], [Label("新芽山谷", .4)]).ButtonFor("sprout_valley") == null,
            "duplicate or weak entrances suppress click");
        check(AdventureMap.Resolve([], [Label("城邦")], [], [cityLabel]).Layer == MapLayer.Unknown &&
            AdventureMap.Resolve([worldLabel], [], [worldLabel], []).Layer == MapLayer.Unknown,
            "partial banner or mixed map layers cannot issue input");
        var hidden = AdventureMap.Resolve([], [Label("LV.72")], [worldLabel], []);
        check(hidden.Layer == MapLayer.Adventure && hidden.Region == null && hidden.ButtonFor("felis") == null,
            "obscured adventure requires terrain evidence");
        check(hidden.CanDrag("sprout_valley") &&
            AdventureMap.Resolve([], [valleyLabel], [], []).CanDrag("sprout_valley"),
            "registered valley drag survives missing top-left title");
        check(!cityMap.CanDrag("sprout_valley") && !overview.CanDrag("felis") &&
            !AdventureMap.Resolve([], [], [], []).CanDrag("felis") &&
            !AdventureMap.Resolve([], [cityLabel], [Label("创建并追踪")], []).CanDrag("felis"),
            "drag rejects wrong region, world layer, unknown screen and marking panel");
        check(AdventureMap.Resolve([Label("冒险"), Label("地图")], [], [], []).CanAnchor("felis") &&
            AdventureMap.Resolve([], [], [Label("世界"), Label("地图")], []).CanAnchor("sprout_valley"),
            "split OCR boxes support both adventure map indicators");
        check(!AdventureMap.Resolve([], [cityLabel, valleyLabel], [worldLabel], []).CanAnchor("felis") &&
            !valleyMap.CanAnchor("felis") && !overview.CanAnchor("felis"), "anchor rejects ambiguous and foreign maps");
        using (var blankVision = new TaskVision())
            check(!blankVision.WorldReady(new FrameSnapshot(new byte[320 * 180 * 4], 1280, new(0, 0, 320, 180)), default),
                "missing flight keycaps on black frame cannot prove playable HUD");
        var estimator = new PanelSpeed(800);
        check(!estimator.Observe(1100, 1, 1.1) && !estimator.Observe(1100, 1, 1.2) && estimator.At(1.2) == null,
            "single panel spike and duplicate capture do not change speed");
        check(estimator.Observe(1090, 1.4, 1.5) && estimator.At(1.45) == null && estimator.At(1.5) == 1090,
            "confirmed speed applies only from observation");
        check(!estimator.Observe(1120, 2, 2.8) && estimator.At(2.8) == 1090 && estimator.At(16.4) == null,
            "expired OCR cannot renew the panel prior");
        var events = new List<int>();
        await PointerDrag.RunAsync(() => events.Add(0), events.Add, () => events.Add(-1), default);
        check(events.SequenceEqual(Enumerable.Range(0, PointerDrag.Steps + 1).Append(-1)),
            "one mouse press spans every drag movement before release");
        using (var interrupt = new CancellationTokenSource())
        {
            events.Clear();
            try
            {
                await PointerDrag.RunAsync(() => events.Add(0), n => { events.Add(n); interrupt.Cancel(); },
                    () => events.Add(-1), interrupt.Token);
            }
            catch (OperationCanceledException) { }
            check(events.SequenceEqual([0, 1, -1]), "mid-drag cancellation immediately releases mouse");
        }
        check(PointerDrag.Absolute(-1920, -1920, 3840) is > 0 and < 18 &&
            PointerDrag.Absolute(1919, -1920, 3840) is > 65517 and < 65536, "drag supports negative virtual desktop origins");
        var consistency = new LocalFixCheck();
        long tick = System.Diagnostics.Stopwatch.Frequency / 10;
        check(!consistency.Accept(tick, 100, 100, 1, 1, .864, .078) &&
            consistency.Accept(2 * tick, 100, 100, 1, 1, .865, .079), "borderline peaks require two high-score local frames");
        check(!consistency.Accept(3 * tick, 115, 100, 8, 0, .865, .078) &&
            !consistency.Accept(4 * tick, 115, 100, 18, 0, .87, .078), "jump or distant peak cannot relax margin");
        check(!consistency.Accept(5 * tick, 100, 100, 0, 0, .85, .078) &&
            !consistency.Accept(12 * tick, 100, 100, 0, 0, .85, .078) &&
            !consistency.Accept(13 * tick, 100, 100, 0, 0, .65, .078), "stale or weak peaks cannot corroborate");
        var repeat = new PatrolFixRecovery();
        int maps = 0;
        int resumedStep = await repeat.ReadAsync(6, _ => maps < 2 ? throw new FixTimeout() : Task.FromResult(6),
            () => { }, _ => ++maps == 1 ? throw new FixTimeout() : Task.CompletedTask, _ => { }, default);
        check(maps == 2 && resumedStep == 6, "post-anchor fix timeout consumes second retry on original step");

        Discovery Seen(int id, string source, double x, double y, double at, double u = .5, double v = .5) =>
            new("egg", "felis", x, y, source, $"42:{id}", true)
            {
                Id = id, Evidence = new(DateTimeOffset.UnixEpoch.AddSeconds(at), "route", .99, u, v, .14, "sample")
            };
        var samples = new[] { Seen(1, "world_observer", -663, 2824, 0), Seen(2, "world_observer", -1030, 2784, 13.7),
            Seen(3, "rim_observer", -1030, 2773, 14, .814, .459), Seen(4, "rim_observer", -1006, 2676, 17.6, .805, .368) };
        var nest = new EggSite("nest", -699.1, 2829.4);
        var grouped = EggGroups.Attach(samples, [nest], 3.2768);
        check(grouped.All(r => r.Group is { Members.Length: 4, Site: "nest" }) &&
            grouped[0].X == samples[0].X && grouped[0].Estimate == null, "four observations share one tentative nest without replacing raw poses");
        check(EggGroups.Attach(samples, [nest, new("other", -695, 2830)], 3.2768).All(r => r.Group == null),
            "ambiguous nests remain separate");
        check(EggGroups.Attach([samples[0], samples[2] with { FrameId = "43:1" }], [nest], 3.2768).All(r => r.Group == null) &&
            EggGroups.Attach(samples[..2], [nest], 3.2768).All(r => r.Group == null), "no cross-run grouping or unsupported world-only grouping");
        var inner = Seen(40, "minimap_estimate", 0, 80, 0) with { Estimate = new(0, 80, "near", 0, 8) };
        var ambiguous = Seen(41, "rim_observer", 0, 0, 6, .5, .18);
        var nests = new EggSite[] { new("near", 0, 80), new("far", 2, 155) };
        check(EggGroups.Attach([inner, ambiguous], nests, 1).All(r => r.Group?.Site == "near") &&
            EggGroups.Attach([inner, ambiguous, ambiguous with { Id = 42, FrameId = "42:42" }], nests, 1)
                .All(r => r.Group == null), "recent inner fix supports one ambiguous rim, never two simultaneous eggs");
        var firstKibo = Seen(20, "rim_observer", 0, 0, 0) with
        {
            Kind = "special_kibo", Estimate = new(5, 100, "habitat01", 3, 5)
        };
        var again = firstKibo with { Id = 21, FrameId = "42:21", Review = "captured",
            Evidence = firstKibo.Evidence! with { Time = DateTimeOffset.UnixEpoch.AddSeconds(80) } };
        var pair = EggGroups.Attach([firstKibo, again], [], 1);
        check(pair.All(r => r.Group?.Members.Length == 2) && pair[1].Review == "captured",
            "same spawn on return shares pin and preserves reviews");
        check(EggGroups.Attach([firstKibo, again with { FrameId = "42:20:other" }], [], 1).All(r => r.Group == null) &&
            EggGroups.Attach([firstKibo, again with { Estimate = new(6, 100, "habitat02", 3, 5) }], [], 1)
                .All(r => r.Group == null), "co-visible targets and neighboring spawns never collapse");
        var geometryA = firstKibo with { Estimate = new(5, 100, null, 4, 5) };
        var geometryB = again with { Estimate = new(7, 101, null, 3, 6),
            Evidence = again.Evidence! with { Time = DateTimeOffset.UnixEpoch.AddSeconds(8) } };
        check(EggGroups.Attach([geometryA, geometryB], [], 1).All(r => r.Group?.Members.Length == 2),
            "precise matching fixes can reunite without a catalog");
        var stability = new FixStability();
        long Stamp(int ms) => ms * System.Diagnostics.Stopwatch.Frequency / 1000;
        check(!stability.Add(Stamp(0)) && !stability.Add(Stamp(0)) && !stability.Add(Stamp(80)) &&
            !stability.Add(Stamp(150)) && stability.Add(Stamp(220)), "four distinct fixes spanning 200ms before handoff");
        stability.Reset();
        check(!stability.Add(Stamp(300)) && !stability.Add(Stamp(380)) && !stability.Add(Stamp(460)) &&
            !stability.Add(Stamp(700)), "miss and long gap break the handoff streak");
        check(!PatrolFixRecovery.CanResumeFlight(false, false, 90) &&
            !PatrolFixRecovery.CanResumeFlight(true, true, null) &&
            PatrolFixRecovery.CanResumeFlight(true, true, 90) && PatrolFixRecovery.CanResumeFlight(true, false, null),
            "failed course needs stable local fixes and camera before handoff");
        check(PatrolFixRecovery.WithinGoal(new FlyWaypoint(0, 10, 25, "cruise"), 0, 35) &&
            !PatrolFixRecovery.WithinGoal(new FlyWaypoint(0, 10, 25, "cruise"), 0, 36),
            "stop straight calibration inside current flight radius");
        var unstable = new PatrolFixRecovery();
        int courseMaps = 0, tries = 0, stops = 0;
        int result = await unstable.ReadAsync(10, _ => ++tries == 1 ? throw new FixTimeout(unstableCourse: true)
            : Task.FromResult(10), () => stops++, _ => { courseMaps++; return Task.CompletedTask; }, _ => { }, default);
        check(result == 10 && stops == 1 && courseMaps == 1, "unstable course releases and reanchors same flight step");
        var recovery = new PatrolFixRecovery();
        int releases = 0, anchors = 0, reads = 0;
        Task Anchor(CancellationToken _) { anchors++; return Task.CompletedTask; }
        Task<int> Retry(Func<CancellationToken, Task<int>> read, int index = 6, CancellationToken ct = default) =>
            recovery.ReadAsync(index, read, () => releases++, Anchor, _ => { }, ct);
        var resumed = await Retry(_ => ++reads == 1 ? throw new FixTimeout(true) : Task.FromResult(6));
        check(resumed == 6 && releases == 1 && anchors == 0, "calibration gap releases input and resumes same waypoint");
        try
        {
            await Retry(_ => throw new FixTimeout(true));
            throw new Exception("unbounded calibration recovery");
        }
        catch (FixTimeout) { check(anchors == 2 && releases == 4, "repeated calibration gaps share waypoint anchor budget"); }
        reads = 0;
        await Retry(_ => ++reads == 1 ? throw new FixTimeout() : Task.FromResult(7), 7);
        check(anchors == 3, "new waypoint gets independent fix recovery");
        using (var cancel = new CancellationTokenSource())
        {
            try
            {
                await Retry(_ => { cancel.Cancel(); throw new FixTimeout(); }, 7, cancel.Token);
                throw new Exception("cancellation lost during recovery");
            }
            catch (OperationCanceledException) { check(anchors == 3, "cancel during fix loss prevents map action"); }
        }

        var approach = new FlyWaypoint(0, 40, 25, "cruise");
        check(PatrolTask.ApproachBearing(new(0, 0), approach, new FlyWaypoint(100, 40, 25, "cruise")) is > 0 and < 20,
            "fly-by bends toward next waypoint inside approach corridor");
        check(PatrolTask.ApproachBearing(new(0, 0), approach, new FlyWaypoint(0, -100, 25, "cruise")) == 0 &&
            PatrolTask.ApproachBearing(new(0, 0), approach, new VerticalHold(VerticalDirection.Up, 500)) == 0,
            "hairpins and action boundaries keep direct approach");
        check(!PatrolFixRecovery.CanCalibrate(approach, false) && PatrolFixRecovery.CanCalibrate(approach, true) &&
            !PatrolFixRecovery.CanCalibrate(new GroundMove(1, 2, 3), true), "posture mismatch prevents forward calibration");
        var guard = new PatrolFixRecovery();
        check(!guard.ConfirmHud(false, false, true) && !guard.ConfirmHud(true, false, true) &&
            !guard.ConfirmHud(true, true, true) && !guard.ConfirmHud(true, false, true) &&
            guard.ConfirmHud(true, false, true), "reanchor retries stale HUD and requires two clear frames");
        check(!MinimapTracker.Lost(3, 120) && !MinimapTracker.Lost(2, 900) && MinimapTracker.Lost(5, 660),
            "short dropout retains local search without accepting stale coordinates");
        var turn = new PatrolTask(new("map", [new FlyWaypoint(0, 300, 25, "cruise")]),
            new(2, 600, 5, 10, DateTimeOffset.UnixEpoch, "median"));
        PatrolTask.Command Face(long t, double yaw, double y = 0) =>
            turn.Next(new(t, "map", new(0, y), FlightPosture.Airborne, yaw));
        check(Face(1, 170).Kind == PatrolTask.ActionKind.Execute &&
            Face(1200, 110).Kind == PatrolTask.ActionKind.Execute && Face(2100, 75).Kind == PatrolTask.ActionKind.Execute,
            "converging large turns get time to align");
        check(Face(3700, 75).Kind == PatrolTask.ActionKind.Recover && turn.Stalls == 1,
            "frozen heading cannot renew the turn budget");
        turn.ResetPositionEvidence();
        check(Face(4000, 0, 200).Kind == PatrolTask.ActionKind.Execute && turn.Index == 0,
            "reanchor discards stale arrival baseline but keeps current waypoint");
        var region = new ScreenFeature(new(.75, .84, .22, .12), Include: ["传送"]);
        var area = new Viewport(10, 45, 1920, 1080);
        var text = new OcrLine("传　送", .95, new(1620, 980, 80, 40));
        var button = TaskVision.ButtonCenter([text], region, area);
        check(button == (1660d / 1920, 1000d / 1080), "TP uses spaced OCR text center and ignores client offset");
        check(TaskVision.ButtonCenter([text with { Confidence = .5 }], region, area) == null &&
            TaskVision.ButtonCenter([text with { Bounds = new(100, 200, 100, 40) }], region, area) == null &&
            TaskVision.ButtonCenter([text, text], region, area) == null, "reject weak, off-panel and ambiguous TP buttons");
        var input = new Inputs();
        var actions = new GameActions(input, 15);
        var ground = new GroundMove(1, 2, 3);
        await actions.Unstick(ground, default);
        check(input.Last == 'S' && input.Releases == 2, "ground recovery backs up and releases");
        await actions.Unstick(new FlyWaypoint(1, 2, 3, "normal"), default);
        check(input.Last == 'D' && input.Releases == 4, "air recovery does not debit altitude");
        try { await actions.Unstick(ground, new CancellationToken(true)); throw new Exception("ignored cancellation"); }
        catch (OperationCanceledException) { check(input.Releases == 6, "recovery cancellation releases"); }

        var route = new RouteSchema("map", [new GroundMove(20, 0, 1), new Takeoff()]);
        var patrol = new PatrolTask(route, new(2, 600, 5, 10, DateTimeOffset.UnixEpoch, "median"));
        using var vision = new TaskVision();
        var launchInput = new Inputs();
        var launchActions = new GameActions(launchInput, 15);
        var launchRun = new PatrolExecution(patrol, launchInput, launchActions, vision, 'T', true, _ => { }, _ => { });
        var groundPixels = new byte[320 * 180 * 4];
        FrameSnapshot GroundFrame() => new(groundPixels, 320 * 4, new(0, 0, 320, 180));
        await launchRun.DispatchAsync(new(PatrolTask.ActionKind.Execute, new Takeoff()),
            _ => throw new Exception(), _ => Task.FromResult(GroundFrame()), default);
        check(launchInput.Taps.SequenceEqual(new ushort[] { 'T' }) && launchInput.Releases == 2,
            "T takeoff sends one T and no Space");
        launchInput.Taps.Clear();
        var spaceRun = new PatrolExecution(patrol, launchInput, launchActions, vision, 32, true, _ => { }, _ => { });
        await spaceRun.DispatchAsync(new(PatrolTask.ActionKind.Execute, new Takeoff()),
            _ => throw new Exception(), _ => Task.FromResult(GroundFrame()), default);
        check(launchInput.Taps.SequenceEqual(new ushort[] { 32, 32, 32 }) && launchInput.Releases == 4,
            "Space takeoff sends three discrete taps and no T");
        launchInput.Taps.Clear();
        using (var abort = new CancellationTokenSource())
        {
            try
            {
                await launchActions.Launch(32, _ =>
                {
                    if (launchInput.Taps.Count == 1) abort.Cancel();
                    return Task.FromResult(GroundFrame());
                }, vision, abort.Token);
                throw new Exception("cancelled takeoff continued");
            }
            catch (OperationCanceledException)
            {
                check(launchInput.Taps.Count == 1 && launchInput.Releases == 5, "cancel between launch taps releases input");
            }
        }
        launchInput.Taps.Clear();
        var airPixels = new byte[320 * 180 * 4];
        for (int y = 0; y < 180; y++)
            if (y % 3 != 0) Array.Fill(airPixels, (byte)255, y * 1280, 1280);
        await launchActions.Launch(32, _ => Task.FromResult(new FrameSnapshot(airPixels, 1280, new(0, 0, 320, 180))), vision, default);
        check(launchInput.Taps.Count == 0, "airborne before launch burst suppresses repeated taps");
        var cruiseInput = new Inputs();
        var cruiseRun = new PatrolExecution(patrol, cruiseInput, new GameActions(cruiseInput, 15), vision,
            null, true, _ => { }, _ => { }, pulse: new ScanPulse());
        var flyStep = new FlyWaypoint(100, 0, 3, "cruise");
        async Task Cruise()
        {
            cruiseRun.Observe(new FrameSnapshot(airPixels, 1280, new(0, 0, 320, 180)),
                new(0, 0), 90, 1, flyStep, "map", 1, default);
            await cruiseRun.DispatchAsync(new(PatrolTask.ActionKind.Execute, flyStep),
                _ => throw new Exception(), _ => throw new Exception(), default);
        }
        await Cruise();
        cruiseInput.Held.Add(32);
        await Cruise();
        check(cruiseInput.Taps.Count == 0, "starting forward or holding climb suppresses scan pulse");
        cruiseInput.Held.Remove(32);
        await Cruise();
        check(cruiseInput.Taps is [49] && cruiseInput.IsHeld('W'), "horizontal scan pulse preserves W");
        var flicker = cruiseRun.Observe(GroundFrame(), new(0, 0), 90, 1, flyStep, "map", 1, default);
        check(flicker.Interrupted && flicker.Posture == FlightPosture.Unknown && !cruiseInput.IsHeld('W'),
            "party switch HUD flicker cannot trigger takeoff or advance a waypoint");
        var run = new PatrolExecution(patrol, input, actions, vision, null, true, _ => { }, _ => { });
        input.Taps.Clear();
        await run.DispatchAsync(new(PatrolTask.ActionKind.Brake), _ => throw new Exception(), _ => throw new Exception(), default);
        check(input.Taps is [87], "flight brake taps W once");
        using (var braking = new CancellationTokenSource())
        {
            var pendingBrake = run.DispatchAsync(new(PatrolTask.ActionKind.Brake), _ => throw new Exception(),
                _ => throw new Exception(), braking.Token);
            braking.Cancel();
            try { await pendingBrake; throw new Exception("brake cancellation ignored"); }
            catch (OperationCanceledException) { check(input.Taps.Count == 1, "stop during release gap prevents brake tap"); }
        }
        PatrolTask.Command Stall(int i) => patrol.Next(new(i * 1600, "map", new(0, 0), FlightPosture.Ground, 90));
        for (int i = 0; i < 3; i++) Stall(i);
        input.Last = 0;
        await run.DispatchAsync(Stall(3), _ => throw new Exception(), _ => throw new Exception(), default);
        check(input.Last == 'S', "stall dispatch executes real local correction");
        Stall(4);
        var command = Stall(5);
        try
        {
            await run.DispatchAsync(command, _ => throw new IOException(), _ => throw new Exception(), default);
            throw new Exception("anchor failure lost");
        }
        catch (IOException) { check(!patrol.HasReanchored && patrol.Index == 0, "failed anchor preserves pending point"); }
        await run.DispatchAsync(command, _ => Task.CompletedTask, _ => throw new Exception(), default);
        check(patrol.HasReanchored && patrol.Index == 0, "successful anchor retries current point");
        for (int i = 6; i <= 8; i++) Stall(i);
        check(!patrol.TryAbandonBlockedPoint(), "blocked waypoint cannot skip into takeoff");

        var temp = Directory.CreateTempSubdirectory("apap-discoveries-");
        try
        {
            var common = Directory.CreateDirectory(Path.Combine(temp.FullName, "templates", "common")).FullName;
            File.WriteAllText(Path.Combine(common, "screens.json"), """
                {"features":{"combat":{"area":{"width":1,"height":1}}},
                 "pages":{"test":{"layer":"BasePage","required":["combat"]}}}
                """);
            var starPath = Path.Combine(common, "lockon_star_tpl.png");
            File.WriteAllText(starPath, "invalid star");
            using (var scanVision = new TaskVision())
            {
                scanVision.Load(temp.FullName, GroundFrame().Content, null, [route], false);
                check(!scanVision.Locked(GroundFrame()) &&
                    !scanVision.Read(GroundFrame(), default, out _, hud: true, departure: true).Contains("combat"),
                    "scan HUD bypasses both combat feature and lock template during segmented flight");
            }
            using (var shinyVision = new TaskVision())
            {
                try
                {
                    shinyVision.Load(temp.FullName, GroundFrame().Content, null, [route], true);
                    throw new Exception("shiny skipped required reticle");
                }
                catch (InvalidDataException e) { check(e.Message.Contains("lockon_star_tpl"), "shiny still requires reticle"); }
            }
            var path = Path.Combine(temp.FullName, "test.db");
            using var db = new AppDb(path);
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var commandSetup = connection.CreateCommand();
                commandSetup.CommandText = """
                    CREATE TRIGGER fail_one BEFORE INSERT ON discoveries WHEN NEW.frame_id='invalid'
                    BEGIN SELECT RAISE(ABORT, 'simulated write failure'); END;
                    """;
                commandSetup.ExecuteNonQuery();
            }
            int lost = 0;
            var item = new Discovery("egg", "felis", 1, 2, "world_observer", "a");
            await using (var records = new DiscoveryWriter(db, (n, _) => lost = n))
            {
                records.Add(item with { FrameId = "invalid" });
                records.Add(item);
            }
            check(lost == 1 && db.Discoveries().Single() with { Id = 0 } == item, "discovery write failure isolated, queue drains");

            long old = db.Discoveries().Single().Id;
            var rays = new TargetBearings(1, []);
            check(rays.Add(0, 0, 0) == null && rays.Add(1, 0, .1) == null && rays.Add(20, 0, 0) == null,
                "stationary and parallel bearings cannot triangulate");
            var behind = new TargetBearings(1, []);
            behind.Add(0, 0, 0);
            check(behind.Add(90, 0, Math.PI * .75) == null, "reject intersection behind observer");
            check(TargetBearings.Match(1, 0, 1, [new("left", 0, 0), new("right", 2, 0)]) == null &&
                TargetBearings.Match(1, 0, 1, [new("left", 0, 0)])?.Site == "left", "reject ambiguous nest and accept isolated candidate");
            var rim = new DiscoveryTracker(1, [new("nest", 0, 70)]);
            IconObservation Line(int x) => new(new("egg", "felis", x, 0, "rim_observer", $"f{x}"), 145 - x, 55)
                { Bearing = Math.Atan2(-x, 70) };
            var kibo = new DiscoveryTracker(1, [new("nest", 0, 70)]);
            var revisionsKibo = new[] { 0, 10, 25, 45, 65 }.SelectMany((x, i) =>
                kibo.Update([Line(x) with { Hit = Line(x).Hit with { Kind = "special_kibo" } }],
                    100 + i * 350, reliable: true)).ToArray();
            check(revisionsKibo.Length == 2 && revisionsKibo[1].Refinement &&
                revisionsKibo[1].Estimate is { Site: null } k && Math.Abs(k.Y - 70) < .01,
                "special kibo rim bearings refine without snapping to an egg nest");
            var mixed = new TargetBearings(1, []);
            TargetEstimate? robust = null;
            foreach (int px in new[] { -60, -30, 0, 30, 60 })
                robust = mixed.Add(px, 0, px == 0 ? .42 : Math.Atan2(-px, 80));
            check(robust is { Bearings: 4 } && Math.Abs(robust.Y - 80) < .01,
                "one outlying ray cannot spoil four consistent bearings");
            var aligned = new DiscoveryTracker(1);
            aligned.Update([Line(0) with { Hit = Seen(22, "rim_observer", 0, 0, 0) }], 100);
            var snapshot = aligned.Update([Line(10)], 450).Single();
            check(snapshot.FrameId == "f10" && snapshot.X == 0 && snapshot.Evidence != null,
                "confirmed evidence keeps capture frame and observer together");
            rim.Update([Line(0)], 100, reliable: true);
            var seen = db.SaveDiscovery(rim.Update([Line(10)], 450, reliable: true).Single());
            check(seen.Estimate == null && db.ReviewDiscovery(seen.Id, "captured"), "weak baseline saves reviewable observer first");
            var revisions = new[] { 25, 45, 65 }.SelectMany(x => rim.Update([Line(x)], 450 + 15 * x, reliable: true)).ToArray();
            check(revisions.Length == 1 && revisions[0].Refinement && revisions[0].Estimate is { Site: "nest", Bearings: >= 3 },
                "multi-frame bearing convergence refines once");
            rim.Update([Line(30)], 5000, reliable: true);
            var returned = rim.Update([Line(34)], 5400, reliable: true).Single();
            check(returned.Estimate?.Site == "nest" && !returned.Refinement && returned.FrameId == "f34",
                "unique rim return continues geometry with separate evidence");
            var upgraded = db.SaveDiscovery(revisions.Single());
            check(upgraded.Id == seen.Id && upgraded.X == 10 && upgraded.Estimate?.Y == 70 &&
                upgraded.Review == "captured" && db.Discoveries().Count == 2, "refinement keeps original ID, observer and review");
            var raw = new TargetBearings(3.2768, []);
            raw.Add(0, 0, 0);
            var position = raw.Add(80 * 3.2768, 0, -Math.PI / 4);
            check(position != null && Math.Abs(position.Y - 80 * 3.2768) < .01 && Math.Abs(position.X) < .01,
                "triangulation respects map units and north orientation");
            check(db.EvidenceImage(old, false) == null && db.ReviewDiscovery(old, "captured"),
                "legacy row can be archived without evidence");
            check(!db.ReviewDiscovery(old, "unknown") && !db.ReviewDiscovery(999, "active"),
                "invalid review or missing discovery rejected");
            var tracks = new DiscoveryTracker();
            using (var image = new Mat(1080, 1920, MatType.CV_8UC4, new Scalar(25, 50, 175, 255)))
            {
                var patch = new byte[32 * 32 * 3];
                patch[0] = 230;
                var first = IconScanner.WithEvidence(item, image, new Point(840, 450), .97, patch);
                tracks.Update([new(first, 840, 450)], 100);
                image.SetTo(Scalar.All(0));
            }
            var hit = tracks.Update([new(item with { FrameId = "b" }, 846, 451)], 500).Single();
            check(hit.Confirmed && hit.FrameId == "b" && hit.Evidence is { FirstFrame: "a", CenterX: .5, CenterY: .5 },
                "first frame evidence survives frame release and confirmation");
            Discovery? saved = null;
            await using (var writer = new DiscoveryWriter(db, (_, _) => lost++, r => saved = r))
                writer.Add(hit);
            long key = saved!.Id;
            check(key > old && saved.Encode == null && lost == 1, "writer publishes persisted metadata without pixels");
            check(db.ReviewDiscovery(key, "false_positive"), "archive false positive");
            using var reopened = new AppDb(path);
            var restored = reopened.Discoveries(key).Single();
            check(restored.Review == "false_positive" && restored.Confirmed && restored.Evidence == hit.Evidence &&
                reopened.Discoveries(old).Single().Review == "captured", "reviews persist independently of detection");
            using var photo = Cv2.ImDecode(reopened.EvidenceImage(key, false)!, ImreadModes.Color);
            using var sample = Cv2.ImDecode(reopened.EvidenceImage(key, true)!, ImreadModes.Color);
            check(photo.Width == 224 && photo.At<Vec3b>(0, 0).Item2 > 160 && sample.Width == 32 &&
                sample.At<Vec3b>(0, 0).Item2 == 230, "owned JPEG first frame and lossless RGB classifier patch");
            check(reopened.ReviewDiscovery(key, "active") && reopened.Discoveries(key).Single().Review == "active" &&
                reopened.EvidenceImage(key, false) != null, "restore keeps screenshot");
            check(reopened.DeleteDiscovery(key) && reopened.EvidenceImage(key, false) == null &&
                reopened.Discoveries(reopened.AddDiscovery(item)).Single().Review == "active", "no orphan evidence or inherited review");
        }
        finally { temp.Delete(true); }

        var tracker = new DiscoveryTracker();
        IconObservation Hit(double x, string map = "felis") =>
            new(new("egg", map, x, 2, "minimap_estimate", "f"), 12, 12);
        var order = new DiscoveryTracker();
        order.Update([Hit(0), Hit(15)], 1);
        check(order.Update([Hit(7), Hit(-8)], 350).Length == 2, "only viable partner takes priority over a flexible match");
        var nearest = new DiscoveryTracker();
        nearest.Update([Hit(0), Hit(15)], 1);
        check(nearest.Update([Hit(7), Hit(-1)], 350).Length == 2,
            "global frame order keeps the best partner for a later detection");
        check(tracker.Update([Hit(10), Hit(18)], 100).Length == 0, "first sighting waits for confirmation");
        check(tracker.Update([Hit(11), Hit(19)], 450).Length == 2, "two same-kind targets remain distinct");
        check(tracker.Update([Hit(11), Hit(19)], 500).Length == 0, "movement jitter does not duplicate");
        check(tracker.Update([Hit(11, "other")], 800).Length == 0, "tracks isolated per map");
        check(tracker.Update([Hit(11)], 3100).Length == 0, "stale tracks expire");

        using var frame = new Mat(1080, 1920, MatType.CV_8UC4, Scalar.All(0));
        var purple = new Scalar(200, 40, 150, 255);
        Cv2.Circle(frame, new Point(185, 123), 6, purple, -1);
        Cv2.Circle(frame, new Point(144, 123), 6, purple, -1);
        Cv2.Circle(frame, new Point(960, 540), 7, purple, -1);
        Cv2.Circle(frame, new Point(325, 175), 7, purple, -1);
        check(IconScanner.Candidates(frame, false) is [{ X: 185, Y: 123 }], "dim purple passes, center arrow excluded");
        check(IconScanner.Candidates(frame, true).Length == 1, "world ellipse rejects UI corners");
        using (var close = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black))
        {
            Cv2.Circle(close, new Point(144, 123), 3, purple, -1);
            Cv2.Circle(close, new Point(156, 123), 4, purple, -1);
            check(IconScanner.Candidates(close, false) is [{ X: 156, Y: 123 }],
                "close special icon survives player cursor exclusion");
            for (int i = 0; i < 10; i++)
                Cv2.Circle(close, new Point(600 + 66 * i, 500), 18, purple, -1);
            Cv2.Circle(close, new Point(1304, 832), 8, purple, -1);
            check(IconScanner.Candidates(close, true).Any(p => double.Hypot(p.X - 1304, p.Y - 832) < 4),
                "small world buoy survives competing large purple contours");
        }
        Cv2.Circle(frame, new Point(105, 123), 5, new Scalar(0, 180, 240, 255), -1);
        check(IconScanner.Candidates(frame, false).Length == 1, "gold terrain alone cannot seed an egg");
        Cv2.Circle(frame, new Point(105, 123), 10, Scalar.All(255), -1);
        Cv2.Circle(frame, new Point(105, 123), 5, new Scalar(0, 180, 240, 255), -1);
        check(IconScanner.Candidates(frame, false).Length == 2, "separate egg seeds");
    }

    public static void Replay(string root, string data)
    {
        using var mini = new SpecialKiboClassifier(Path.Combine(data, "special_kibo.onnx"));
        using var world = new SpecialKiboClassifier(Path.Combine(data, "models", "world_buoy_cnn.onnx"));
        int count = 0;
        foreach (string path in Directory.EnumerateFiles(root, "latest_*.jpg", SearchOption.AllDirectories).Order())
        {
            using var image = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
            var hits = IconScanner.Scan(image, mini, world, 0, 0, 1, "replay", "replay", default);
            Console.WriteLine($"Replay {++count} {Path.GetFileName(path)} hits={hits.Length} " +
                string.Join(", ", hits.Select(h => $"{h.Hit.Source}/{h.Hit.Kind}")));
        }
        if (count == 0) throw new InvalidDataException("No replay frames");
    }

    // Optional integration probe. These are isolated legacy sprites on a plain background, not gameplay.
    public static void Probe(string sprites, string data)
    {
        using var mini = new SpecialKiboClassifier(Path.Combine(data, "special_kibo.onnx"));
        using var world = new SpecialKiboClassifier(Path.Combine(data, "models", "world_buoy_cnn.onnx"));
        string starPath = Path.Combine(data, "templates", "common", "lockon_star_tpl.png");
        using (var detector = new APAPNext.Games.AzurPromilia.Combat.LockOnReticleDetector(starPath))
        using (var source = Cv2.ImRead(starPath, ImreadModes.Color))
        using (var scene = new Mat(180, 320, MatType.CV_8UC3, Scalar.All(0)))
        using (var patch = scene.SubMat(new Rect(150, 80, source.Width, source.Height)))
        {
            source.CopyTo(patch);
            Cv2.Circle(scene, new Point(160, 90), 20, new Scalar(10, 10, 190), 3);
            if (!detector.Matches(scene)) throw new Exception("reticle template with red halo missed");
            Cv2.CvtColor(scene, scene, ColorConversionCodes.BGR2GRAY);
            Cv2.CvtColor(scene, scene, ColorConversionCodes.GRAY2BGR);
            if (detector.Matches(scene)) throw new Exception("reticle without halo accepted");
            Console.WriteLine("Reticle contrast and halo checks passed");
        }
        var bytes = new byte[1920 * 1080 * 4];
        using (var raw = Mat.FromPixelData(1080, 1920, MatType.CV_8UC4, bytes))
        {
            Cv2.Circle(raw, new Point(960, 540), 7, new Scalar(200, 40, 150, 255), -1);
            Cv2.Circle(raw, new Point(180, 123), 6, new Scalar(200, 40, 150, 255), -1);
        }
        var capture = new APAPNext.Core.Vision.FrameSnapshot(bytes, 1920 * 4, new(0, 0, 1920, 1080));
        for (int i = 0; i < 100; i++)
        {
            using var image = TaskVision.ContentImage(capture);
            if (i % 10 == 0) GC.Collect(2, GCCollectionMode.Forced, true, true);
            if (IconScanner.Candidates(image, true).Length != 1) throw new Exception("frame data lost");
            IconScanner.Scan(image, mini, world, 100, 200, 2, "felis", "stress", default);
        }
        Console.WriteLine("BGRA stress passed, 100 scans");
        for (int i = 0; i < 3; i++)
        {
            using var ocr = new RoiOcr(Path.Combine(data, "local-ocr"));
            ocr.Read(capture, new Rect(30, 50, 260, 60));
        }
        Console.WriteLine("OCR initialization and offline inference passed, 3 sessions");
        foreach (string name in new[] { "egg_icon_rgba", "special_kibo_core8_source", "egg_world_buoy_rgba", "special_world_buoy_rgba" })
        {
            var model = name.Contains("world") ? world : mini;
            using var sprite = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(sprites, name + ".png")), ImreadModes.Color);
            using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(0));
            int x = model.IsWorld ? 960 : 184, y = model.IsWorld ? 540 : 103;
            using var roi = frame.SubMat(new Rect(x - sprite.Width / 2, y - sprite.Height / 2, sprite.Width, sprite.Height));
            sprite.CopyTo(roi);
            var scores = model.Predict(frame, x, y);
            var points = IconScanner.Candidates(frame, model.IsWorld);
            var hits = IconScanner.Scan(frame, mini, world, 100, 200, 2, "felis", "test", default);
            Console.WriteLine($"{name} {sprite.Size()} {scores} seeds={string.Join(',', points.Select(p => p.ToString()))}");
            foreach (var item in hits) Console.WriteLine(item.Hit);
            if (name == "egg_icon_rgba")
            {
                using var vision = new TaskVision();
                vision.Load(data, capture.Content, null, [new RouteSchema("felis", [new GroundMove(20, 0, 1)])], false);
                using var full = Mat.FromPixelData(1080, 1920, MatType.CV_8UC4, bytes);
                Cv2.CvtColor(frame, full, ColorConversionCodes.BGR2BGRA);
                var original = bytes.ToArray();
                var tracker = new DiscoveryTracker();
                Discovery[] Scan(long ms) => vision.Scan(tracker, true, ms,
                    new FrameSnapshot(bytes, 1920 * 4, capture.Content), 100, 200, 2, "felis", 1, default);
                Scan(0);
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                if (!Scan(250).Any(h => h.Kind == "egg") || !original.AsSpan().SequenceEqual(bytes))
                    throw new Exception("snapshot scan lost egg or altered BGRA");
                Console.WriteLine("Patrol snapshot scan passed");
            }
            if (name.Contains("core8"))
            {
                // A legacy template fragment lacks the full icon context needed by the CNN.
                if (points.Length == 0) throw new Exception("Core fragment lost in candidate generation");
                continue;
            }
            var expected = name.StartsWith("egg") ? "egg" : "special_kibo";
            if (hits.Length != 1 || hits[0].Hit.Kind != expected) throw new Exception($"Unexpected detections for {name}");
            var hit = hits[0].Hit;
            if (model.IsWorld ? hit.Source != "world_observer" || hit.X != 100 || hit.Y != 200
                : hit.Source != "minimap_estimate" || hit.X <= 100 || hit.Y <= 200)
                throw new Exception("Invalid projected/observer coordinates");
        }
    }
}
