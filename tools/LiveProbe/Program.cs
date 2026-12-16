using System.Diagnostics;
using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

// Standalone real-machine probe for capture latency, flight keycap posture, and panic hotkey readiness.
string mode = args.FirstOrDefault() ?? "--status";
if (mode is not ("--status" or "--flight" or "--latency" or "--locate"))
{
    Console.Error.WriteLine("Usage: LiveProbe [--status | --flight | --latency | --locate <mapPath> <mpp> <x> <y>]");
    return 2;
}

string processName = mode == "--locate" ? "AzurPromilia" : (args.Length > 1 ? args[1] : "AzurPromilia");
var options = new DeviceOptions(ProcessName: processName);
bool needAdmin = GameDevice.RequiresElevation(options);
using var device = new GameDevice(() => Console.WriteLine("[PANIC] Emergency hotkey triggered"));
device.Configure(options);

var sw = Stopwatch.StartNew();
Frame? sample = null;
while (sw.ElapsedMilliseconds < 4000)
{
    sample = device.Acquire();
    if (sample != null) break;
    await Task.Delay(50);
}

var status = device.Status;
Console.WriteLine($"Process={processName} State={status.State} Capture={status.Capture} Foreground={status.Foreground}");
Console.WriteLine($"Fps={status.Fps:F1} HotkeyReady={status.HotkeyReady} HeldCount={status.HeldCount} NeedsElevation={needAdmin}");

if (sample == null)
{
    Console.Error.WriteLine("No live frame captured within 4000ms.");
    return 1;
}

using (sample)
{
    long ageMs = Math.Max(0, Environment.TickCount64 - sample.CapturedMs);
    Console.WriteLine($"Frame={sample.Width}x{sample.Height} Content={sample.Content.Width}x{sample.Content.Height} AgeMs={ageMs}");
    if (mode == "--flight")
    {
        var detectSw = Stopwatch.StartNew();
        bool airborne = FlightKeycapDetector.IsAirborne(sample);
        detectSw.Stop();
        Console.WriteLine($"FlightPosture={(airborne ? "Airborne" : "Ground")} DetectUs={detectSw.Elapsed.TotalMicroseconds:F1}");
        return 0;
    }
    if (mode == "--locate" && args.Length >= 5)
    {
        string mapPath = args[1];
        double mpp = double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
        double sx = double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
        double sy = double.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture);
        string visualRoot = args.Length > 5 ? args[5] : @"D:\Code\APAP-Private\apap-next\content\games\azur-promilia\visual";
        string modelRoot = args.Length > 6 ? args[6] : @"D:\Code\APAP-Private\apap-next\publish\APAP-NEXT-fusion\data\models";
        using var vision = new GameVision(visualRoot, "zh-CN", GameDevice.ReadTextAsync, modelRoot);
        var scene = await vision.ObserveAsync(sample, null, null, CancellationToken.None);
        Console.WriteLine($"Scene: Page={scene.Page} Overlay={scene.Overlay} MiniMap={scene.MiniMap} Heading={scene.HeadingDeg} Camera={scene.CameraDeg} Flying={scene.Flying} Mounted={scene.Mounted} Combat={scene.InCombat}");
        using var locator = new MapLocator(mapPath, mpp);
        var seed = new WorldPoint(sx, sy);
        var fixSeed = locator.LocateMini(sample, scene, seed, wide: false);
        var fixWide = locator.LocateMini(sample, scene, seed, wide: true);
        var fixPrec = locator.LocateMini(sample, scene, seed, wide: false, mode: MiniLocateMode.Precision);
        Console.WriteLine($"Mini(seed): Pos={fixSeed?.Position} Dist={fixSeed?.Position?.DistanceTo(seed):F2} Score={fixSeed?.Score:F3} Amb={fixSeed?.Ambiguous}");
        Console.WriteLine($"Mini(wide): Pos={fixWide?.Position} Dist={fixWide?.Position?.DistanceTo(seed):F2} Score={fixWide?.Score:F3} Amb={fixWide?.Ambiguous}");
        Console.WriteLine($"Mini(prec): Pos={fixPrec?.Position} Dist={fixPrec?.Position?.DistanceTo(seed):F2} Score={fixPrec?.Score:F3} Amb={fixPrec?.Ambiguous}");
        if (scene.Page is "ap.map" or "ap.region" or "ap.unknown")
        {
            var mfix = locator.LocateMap(sample, scene);
            Console.WriteLine($"MapFix: Pos={mfix?.Position} Heading={mfix?.HeadingDeg} Score={mfix?.Score:F3} Inliers={mfix?.Inliers}");
        }
        return 0;
    }
}

if (mode == "--latency")
{
    int frames = 0;
    long lastSeq = -1;
    var probeSw = Stopwatch.StartNew();
    var gaps = new List<double>(120);
    long lastTick = 0;
    while (probeSw.ElapsedMilliseconds < 2500)
    {
        using var f = device.Acquire();
        if (f != null && f.Sequence != lastSeq)
        {
            long now = Stopwatch.GetTimestamp();
            if (lastTick != 0) gaps.Add((now - lastTick) * 1000.0 / Stopwatch.Frequency);
            lastTick = now;
            lastSeq = f.Sequence;
            frames++;
        }
        await Task.Delay(5);
    }
    gaps.Sort();
    double p50 = gaps.Count > 0 ? gaps[gaps.Count / 2] : 0;
    double p95 = gaps.Count > 0 ? gaps[(int)(gaps.Count * 0.95)] : 0;
    Console.WriteLine($"Samples={frames} DurationMs={probeSw.ElapsedMilliseconds} P50GapMs={p50:F1} P95GapMs={p95:F1}");
}

return 0;
