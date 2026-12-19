using System.Diagnostics;
using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.DailyChests;
using OpenCvSharp;

if (args is ["--boss-bar", var directory]) return BossBarCheck.Run(directory);

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine("DailyChestsCheck --boss-bar <directory>");
    Console.Error.WriteLine("DailyChestsCheck <best.onnx> <reference.json> [threads]");
    return 2;
}
var folder = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
var settings = new ChestVisionOptions(args[0], Path.Combine(folder, "zh-CN"));
if (args.Length == 3) settings = settings with { InferenceThreads = int.Parse(args[2]) };
using var engine = new ChestPerceptionEngine(settings);
using var reference = JsonDocument.Parse(File.ReadAllBytes(args[1]));
var times = new List<double>();
var hudTimes = new List<double>();
int failures = 0, boxes = 0, amounts = 0, on = 0, off = 0, prompts = 0, essence = 0, hp = 0;
double minIou = 1, maxDiff = 0, minAcceptedIou = 1, maxAcceptedDiff = 0;
int accepted = 0, lowResolutionChecks = 0;
string? session = null;
foreach (var row in reference.RootElement.EnumerateArray())
{
    var path = row.GetProperty("path").GetString()!;
    string current = Directory.GetParent(path)!.Parent!.Name;
    if (current != session)
    {
        engine.ResetForNewRun();
        session = current;
    }
    long seq = row.GetProperty("seq").GetInt64(), ms = row.GetProperty("ms").GetInt64();
    using var bgr = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
    int w = bgr.Width, h = bgr.Height, stride = 4 * w + 16;
    var data = new byte[stride * h];
    using var dest = Mat.FromPixelData(h, w, MatType.CV_8UC4, data, stride);
    Cv2.CvtColor(bgr, dest, ColorConversionCodes.BGR2BGRA);
    using var frame = new Frame(0, seq, ms, w, h, stride, data, new(0, 0, w, h), CaptureMode.Auto, false);
    var scene = new Scene(seq, "ap.world", null, new Dictionary<string, PixelRect>());
    var start = Stopwatch.GetTimestamp();
    var hud = engine.Inspect(frame, scene, ms, detectObjects: false);
    hudTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    start = Stopwatch.GetTimestamp();
    var snap = engine.Inspect(frame, scene, ms);
    times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    var candidates = engine.Detections.ToList();
    var errors = new List<string>();
    if (hud.BestChest != null || hud.BestMimic != null || !hud.EnemyHpBars.SequenceEqual(snap.EnemyHpBars) ||
        hud != (snap with { BestChest = null, BestMimic = null, EnemyHpBars = hud.EnemyHpBars }))
        errors.Add("HUD-only mismatch");
    if (snap.Reward.YuniAmount is { } yuni)
    {
        using var small = new Mat();
        Cv2.Resize(dest, small, new Size(1920, 1080), 0, 0, InterpolationFlags.Area);
        using var low = new Frame(0, seq, ms, 1920, 1080, 7680, small.AsSpan<byte>().ToArray(),
            new(0, 0, 1920, 1080), CaptureMode.Auto, false) { CaptureId = 1 };
        if (engine.Inspect(low, scene, ms, false).Reward.YuniAmount.HasValue) errors.Add("1080p amount");
        if (snap.Reward.MeetsThreshold(200) != (yuni >= 200 || snap.Reward.EssenceCount > 0))
            errors.Add("single payout threshold");
        lowResolutionChecks++;
    }
    void Equal<T>(string name, T actual)
    {
        var expected = row.GetProperty(name).Deserialize<T>();
        if (!Equals(expected, actual)) errors.Add($"{name}={actual} expected={expected}");
    }
    Equal("amount", snap.Reward.YuniAmount);
    Equal("essence", snap.Reward.EssenceCount);
    Equal("mount", snap.MountHudVisible);
    Equal("prompt", snap.InteractPromptVisible);
    Equal("hp", snap.EnemyHpBars.Length > 0);
    if (snap.Reward.YuniAmount.HasValue) amounts++;
    if (snap.Reward.EssenceCount > 0) essence++;
    if (snap.MountHudVisible == true) on++;
    if (snap.MountHudVisible == false) off++;
    if (snap.InteractPromptVisible) prompts++;
    if (snap.EnemyHpBars.Length > 0) hp++;
    bool chest = false, mimic = false;
    foreach (var det in row.GetProperty("boxes").EnumerateArray())
    {
        bool monster = det[0].GetString() == "mimic";
        double score = det[1].GetDouble(), x = det[2].GetDouble(), y = det[3].GetDouble();
        double r = det[4].GetDouble(), b = det[5].GetDouble();
        var expected = new ChestDetectionBox((x+r)/2, (y+b)/2, r-x, b-y, score);
        var match = candidates.Where(c => c.Mimic == monster)
            .MaxBy(c => ChestPerceptionEngine.IoU(expected, c.Box));
        if (monster) mimic |= score >= settings.MimicConfidence;
        else chest |= score >= settings.ChestConfidence;
        if (match.Box is null)
        {
            errors.Add($"missing {det[0]}");
            continue;
        }
        candidates.Remove(match);
        double iou = ChestPerceptionEngine.IoU(expected, match.Box);
        double diff = Math.Abs(score - match.Box.Confidence);
        maxDiff = Math.Max(maxDiff, diff);
        minIou = Math.Min(minIou, iou);
        boxes++;
        if (score >= (monster ? settings.MimicConfidence : settings.ChestConfidence))
        {
            accepted++;
            maxAcceptedDiff = Math.Max(maxAcceptedDiff, diff);
            minAcceptedIou = Math.Min(minAcceptedIou, iou);
        }
        if (iou < .95 || diff > .02) errors.Add($"{det[0]} IoU={iou:F5} delta={diff:F5}");
    }
    if (candidates.Count > 0) errors.Add($"extra={candidates.Count}");
    if (chest != (snap.BestChest != null) || mimic != (snap.BestMimic != null)) errors.Add("threshold");
    if (errors.Count > 0) failures++;
    Console.WriteLine($"{current}#{seq} on={snap.MountHudVisible} F={snap.InteractPromptVisible} " +
        $"hp={snap.EnemyHpBars.Length} yuni={snap.Reward.YuniAmount} essence={snap.Reward.EssenceCount} " +
        $"pass={snap.Reward.MeetsThreshold(200)} chest={snap.BestChest?.Confidence:F4} mimic={snap.BestMimic?.Confidence:F4} " +
        (errors.Count == 0 ? "OK" : "FAIL " + string.Join(", ", errors)));
}
if (times.Count == 0) return 2;
times.Sort();
hudTimes.Sort();
Console.WriteLine($"activeBoxes={accepted} activeMinIoU={minAcceptedIou:F6} activeMaxDelta={maxAcceptedDiff:F6} " +
    $"lowResChecks={lowResolutionChecks} hudMedianMs={hudTimes[hudTimes.Count/2]:F1}");
Console.WriteLine($"frames={times.Count} failures={failures} boxes={boxes} minIoU={minIou:F6} maxDelta={maxDiff:F6} " +
    $"digits={amounts} essence={essence} mounted={on} off={off} prompt={prompts} hp={hp} medianMs={times[times.Count/2]:F1}");
return failures == 0 ? 0 : 1;
