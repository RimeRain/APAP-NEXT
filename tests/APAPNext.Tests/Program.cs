using APAPNext.Core.Engine;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}

if (args is ["--kibo-replay", var kiboSource, var left, var top])
{
    KiboReplay.Run(kiboSource, int.Parse(left), int.Parse(top));
    return;
}

if (args is ["--saved-minimaps"])
{
    SavedMinimaps.Replay();
    return;
}

if (args is ["--altitude-replay"])
{
    PatrolMigrationTests.AltitudeReplay();
    return;
}

if (args is ["--aa-replay", var mapKey])
{
    PatrolMigrationTests.Replay(mapKey);
    return;
}

if (args is ["--compare-patrol"])
{
    while (Console.ReadLine() is { } line)
    {
        var samples = System.Text.Json.JsonSerializer.Deserialize<double[][]>(line)!;
        if (samples[0].Length == 3)
        {
            var rays = new APAPNext.Games.AzurPromilia.Perception.TargetBearings(1, []);
            APAPNext.Core.Storage.TargetEstimate? point = null;
            foreach (var p in samples) point = rays.Add(p[0], p[1], p[2]);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(point));
        }
        else
        {
            var course = new CameraCourse(1, 15);
            foreach (var p in samples)
                course.Observe(p[0], new(0, p[1], p[2], p[3], .2, 1), null, true, true);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(course.Camera));
        }
    }
    return;
}

if (args is ["--compare-panels"])
{
    var model = new APAPNext.Games.AzurPromilia.Flight.PanelSpeed(800);
    while (Console.ReadLine() is { } line)
    {
        var sample = System.Text.Json.JsonSerializer.Deserialize<double[]>(line)!;
        bool accepted = model.Observe((int)sample[0], sample[1], sample[2]);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { accepted, value = model.At(sample[2]) ?? 800 }));
    }
    return;
}

var area = new Viewport(12, 86, 1280, 720);
Check(CameraCourse.Wrap(-721) == 359 && CameraCourse.Wrap(1080) == 0, "wrap multiple turns");
Check(CameraCourse.Delta(1, 359) == 2 && CameraCourse.Delta(359, 1) == -2 && CameraCourse.Delta(180, 0) == -180, "signed compass delta");
var prior = Sensitivity.Default;
var learned = prior.Learn(900, 340, 30, false)!;
Check(Math.Abs(learned.Ppd - 16.65) < 1e-8 && prior.Ppd == 15, "gradual PPD across north");
Check(prior.Learn(-900, 30, 340, false)?.Ppd == learned.Ppd, "reverse turn");
Check(prior.Learn(3600, 0, 240, false)?.Ppd == 15, "unwrap past 180");
Check(prior.Learn(900, 0, 50, true) == null && prior.Learn(499, 0, 45, false) == null &&
    prior.Learn(900, 0, 310, false) == null && prior.Learn(900, 0, 140, false) == null, "reject interruptions and outliers");
var robust = new Sensitivity(15, [15, 15, 15, 15, 15, 15, 15, 15]).Learn(1000, 0, 40, false)!;
Check(robust.Ppd == 15 && robust.Samples.Length == 8 && robust.Samples[^1] == 25, "bounded median rejects spike");
Check(prior.LearnPair(825, 340, 35, 347, false) == null && prior.LearnPair(825, 340, 35, 340, true) == null,
    "discard entire interrupted or inconsistent pair");
Check(new Sensitivity(4, []).LearnPair(220, 0, 55, 0, false)?.Ppd == 4 &&
    new Sensitivity(45, []).LearnPair(2475, 0, 55, 0, false)?.Ppd == 45, "paired probe covers PPD limits");
var straight = new CoursePoint[] { new(0, 0, 0, 1, null, 0), new(0.4, 3, 0, 1, null, 0), new(0.8, 6, 0, 1, null, 0) };
Check(CameraCourse.Direction(straight) == 90, "east metric course");
Check(CameraCourse.Direction([straight[0], straight[1], straight[2] with { X = 4.49 }]) == null &&
    CameraCourse.Direction([straight[0], straight[1], straight[2] with { SigmaMeters = 2 }]) == null, "minimum distance and uncertainty");
Check(CameraCourse.Direction([straight[0], straight[1] with { Y = 3 }, straight[2]]) == null &&
    CameraCourse.Direction([straight[0], straight[1] with { Time = 0.7 }, straight[2]]) == null, "reject curve and observation gap");
Check(CameraCourse.Consensus(0, [358, 359, 0, 1, 2]) == 0 && CameraCourse.Consensus(15, [0, 0, 0, 0, 0]) == 0, "circular consensus and boundary");
Check(CameraCourse.Consensus(16, [0, 0, 0, 0, 0]) == null && CameraCourse.Consensus(0, [353, 0, 0, 0, 6]) == null, "reject disagreement and spread");
Check(RoiOcr.Matches("立即领取", ["领取"], ["已领取"]) && !RoiOcr.Matches("已领取", ["领取"], ["已领取"]), "OCR exclusions take precedence");
Check(!RoiOcr.Matches("other", ["", "claim"], []) && !RoiOcr.Matches("claim", [], []), "OCR empty positives never match");
Check(area.ToPixel(0, 0) == (12, 86), "black bar offset");
Check(area.ToPixel(0.5, 0.5) == (652, 446), "viewport center");
Check(area.ToPixel(1, 1) == (1291, 805), "last valid pixel");
foreach (var invalid in new[] { -0.1, 1.1, double.NaN })
{
    try
    {
        area.ToPixel(invalid, 0);
        throw new Exception("Invalid coordinate accepted");
    }
    catch (ArgumentOutOfRangeException) { Console.WriteLine($"PASS reject {invalid}"); }
}

var runner = new TaskRunner();
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
var entered = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
var running = runner.RunAsync((id, token) =>
{
    entered.SetResult(id);
    return Task.Delay(Timeout.Infinite, token);
}, stop.Token);
var first = await entered.Task.WaitAsync(stop.Token);
try
{
    await runner.RunAsync((_, _) => Task.CompletedTask, CancellationToken.None);
    throw new Exception("Concurrent run accepted");
}
catch (InvalidOperationException) { Check(runner.ActiveRunId == first, "single active run"); }
stop.Cancel();
try
{
    await running;
    throw new Exception("Cancellation ignored");
}
catch (OperationCanceledException) { Check(runner.ActiveRunId is null, "cancel releases slot"); }
try
{
    await runner.RunAsync((_, _) => throw new FormatException(), CancellationToken.None);
    throw new Exception("Failure swallowed");
}
catch (FormatException) { Check(runner.ActiveRunId is null, "failure releases slot"); }
await runner.RunAsync((id, _) =>
{
    Check(id != first && runner.ActiveRunId == id, "restart with distinct run ID");
    return Task.CompletedTask;
}, CancellationToken.None);
M2FlightRouteTests.Run(Check);
FlightPixelTests.Run(Check);
PatrolMigrationTests.Run(Check);
M3ScreenStorageTests.Run(Check);
await M4CombatTests.RunAsync(Check);
await M5TaskTests.RunAsync(Check);
TaskPlanTests.Run(Check);
await PerceptionTests.RunAsync(Check);
if (args is ["--icon-probe", var sprites, var data]) PerceptionTests.Probe(sprites, data);
if (args is ["--icon-replay", var root, var models]) PerceptionTests.Replay(root, models);

if (args is ["--departures", var source])
{
    var speed = APAPNext.Games.AzurPromilia.Flight.FlightSpeedRef.Load(Path.Combine(source, "flight_speed_reference.json"));
    int count = 0;
    foreach (var path in Directory.EnumerateFiles(Path.Combine(source, "routes", "imported"), "*.json"))
    {
        var route = APAPNext.Games.AzurPromilia.Navigation.RouteSchema.Parse(File.ReadAllText(path));
        APAPNext.Tasks.TaskCatalog.Validate("patrol", route, speed);
        if (route.Steps[0] is not APAPNext.Games.AzurPromilia.Navigation.Teleport tp || tp.ClickPos == tp.LandingPos)
            throw new InvalidDataException(Path.GetFileName(path));
        count++;
    }
    Console.WriteLine($"Validated {count} departures");
}
