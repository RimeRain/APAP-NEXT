using System.Diagnostics;
using System.Text.Json;
using Apap.Core;
using Apap.Windows;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.DailyChests;
using OpenCvSharp;

if (args is ["--boss-bar", var directory]) return BossBarCheck.Run(directory);
if (args is ["--audit-routes" or "--locate-f11" or "--bake-static", ..])
{
    try
    {
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        return args[0] switch
        {
            "--bake-static" => StaticBakeCheck.Run(args),
            "--audit-routes" => RouteAuditCheck.Run(args),
            _ => await F11LocateCheck.Run(args)
        };
    }
    catch (Exception error) when (CheckInput.IsInputError(error))
    {
        Console.Error.WriteLine($"{args[0]}: {error.Message}");
        Console.Error.WriteLine(args[0] switch
        {
            "--bake-static" => StaticBakeCheck.Usage,
            "--audit-routes" => RouteAuditCheck.Usage,
            _ => F11LocateCheck.Usage
        });
        return 2;
    }
}

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine(StaticBakeCheck.Usage);
    Console.Error.WriteLine(RouteAuditCheck.Usage);
    Console.Error.WriteLine(F11LocateCheck.Usage);
    Console.Error.WriteLine("DailyChestsCheck --boss-bar <directory>");
    Console.Error.WriteLine("DailyChestsCheck <best.onnx> <reference.json> [threads]");
    return 2;
}
var folder = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
var settings = new ChestVisionOptions(args[0], Path.Combine(folder, "zh-CN"));
if (args.Length == 3) settings = settings with { InferenceThreads = int.Parse(args[2]) };
int nativeCalls = 0;
ReadText read = (frame, region, locale, cancel) =>
{
    nativeCalls++;
    return GameDevice.ReadTextAsync(frame, region, locale, cancel);
};
using var engine = new ChestPerceptionEngine(settings, read);
using var reference = JsonDocument.Parse(File.ReadAllBytes(args[1]));
var times = new List<double>();
var hudTimes = new List<double>();
int failures = 0, boxes = 0, amounts = 0, on = 0, off = 0, prompts = 0, essence = 0, hp = 0;
double minIou = 1, maxDiff = 0, minAcceptedIou = 1, maxAcceptedDiff = 0;
int accepted = 0, activeErrors = 0;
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
    var hud = await engine.InspectAsync(frame, scene, ms, detectObjects: false);
    hudTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    start = Stopwatch.GetTimestamp();
    var snap = engine.Inspect(frame, scene, ms);
    times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    var candidates = engine.Detections.ToList();
    var errors = new List<string>();
    if (hud.BestChest != null || hud.BestMimic != null || !hud.EnemyHpBars.SequenceEqual(snap.EnemyHpBars) ||
        hud != (snap with { BestChest = null, BestMimic = null, EnemyHpBars = hud.EnemyHpBars }))
        errors.Add("HUD-only mismatch");
    if (snap.Reward.MeetsThreshold(200) != (row.GetProperty("amount").Deserialize<int?>() >= 200 ||
        row.GetProperty("essence").GetInt32() > 0)) errors.Add("single payout threshold");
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
            if (iou < .95 || diff > .02) activeErrors++;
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
    $"activeErrors={activeErrors} nativeOcrCalls={nativeCalls} hudMedianMs={hudTimes[hudTimes.Count/2]:F1}");
Console.WriteLine($"frames={times.Count} failures={failures} boxes={boxes} minIoU={minIou:F6} maxDelta={maxDiff:F6} " +
    $"digits={amounts} essence={essence} mounted={on} off={off} prompt={prompts} hp={hp} medianMs={times[times.Count/2]:F1}");
if (nativeCalls != 0 || times.Count != 52 || amounts != 14) failures++;
foreach (var (width, height) in new[] { (1920, 1080), (2560, 1080), (2560, 1440), (3440, 1440) })
    failures += await new ResolutionCheck(width, height).Run(reference.RootElement, settings, engine);
Console.WriteLine($"totalFailures={failures}");
return failures == 0 ? 0 : 1;

internal sealed class ResolutionCheck(int width, int height)
{
    private readonly List<double> _times = [];
    private int _frames, _errors, _amounts, _ocrCorrect, _bankCorrect, _amountCorrect, _threshold, _unexpected;
    private int _essence, _prompt, _mount, _hp, _on, _off, _essenceHits, _promptHits, _hpHits, _inferred;
    private string _raw = "";
    private int? _parsed;

    private async ValueTask<IReadOnlyList<TextHit>> Ocr(Frame frame, PixelRect region, string locale, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        var hits = await GameDevice.ReadTextAsync(frame, region, locale, token);
        _times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        _raw = string.Join("|", hits.Select(h => h.Text));
        _parsed = ChestAmountParser.ParseYuniAmount(hits);
        return hits;
    }

    private Mat Scale(Mat original)
    {
        int standard = (int)Math.Round(height * 16.0 / 9);
        using var resized = new Mat();
        Cv2.Resize(original, resized, new Size(standard, height), 0, 0, InterpolationFlags.Area);
        if (standard == width) return resized.Clone();
        // Retain the side HUD strips and the middle of the scene. Extend only intervening background.
        int edge = standard / 6, extra = (width - standard) / 2;
        var result = new Mat(height, width, resized.Type());
        void Place(int from, int sourceWidth, int to, int targetWidth)
        {
            using var src = new Mat(resized, new Rect(from, 0, sourceWidth, height));
            using var dst = new Mat(result, new Rect(to, 0, targetWidth, height));
            if (targetWidth == sourceWidth) src.CopyTo(dst);
            else Cv2.Resize(src, dst, dst.Size());
        }
        Place(0, edge, 0, edge);
        Place(edge, edge / 8, edge, extra);
        Place(edge, standard - 2 * edge, edge + extra, standard - 2 * edge);
        Place(standard - edge - edge / 8, edge / 8, width - edge - extra, extra);
        Place(standard - edge, edge, width - edge, edge);
        return result;
    }

    public async Task<int> Run(JsonElement rows, ChestVisionOptions options, ChestPerceptionEngine sync)
    {
        using var engine = new ChestPerceptionEngine(options, Ocr);
        string? session = null;
        foreach (var row in rows.EnumerateArray())
        {
            string path = row.GetProperty("path").GetString()!;
            string current = Directory.GetParent(path)!.Parent!.Name;
            if (session != current)
            {
                session = current;
                engine.ResetForNewRun();
                sync.ResetForNewRun();
            }
            long seq = row.GetProperty("seq").GetInt64(), ms = row.GetProperty("ms").GetInt64();
            using var src = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
            using var small = Scale(src);
            using var rgba = new Mat();
            Cv2.CvtColor(small, rgba, ColorConversionCodes.BGR2BGRA);
            using var frame = new Frame(0, seq, ms, width, height, width * 4, rgba.AsSpan<byte>().ToArray(),
                new(0, 0, width, height), CaptureMode.Auto, false);
            var scene = new Scene(seq, "ap.world", null, new Dictionary<string, PixelRect>());
            int before = _times.Count;
            _raw = "";
            _parsed = null;
            int? amount = row.GetProperty("amount").Deserialize<int?>();
            int essence = row.GetProperty("essence").GetInt32();
            bool? mount = row.GetProperty("mount").Deserialize<bool?>();
            var boxes = row.GetProperty("boxes");
            bool infer = boxes.GetArrayLength() > 0 && _inferred < 2;
            if (infer) _inferred++;
            var snap = await engine.InspectAsync(frame, scene, ms, detectObjects: infer);
            int calls = _times.Count - before;
            var errors = new List<string>();
            if (infer)
            {
                var expected = boxes[0];
                var box = expected[0].GetString() == "mimic" ? snap.BestMimic : snap.BestChest;
                // Map the predicted center back to the unextended scene and check the reference rectangle.
                double x = .5 + ((box?.CenterX ?? 0) - .5) * width / (height * 16.0 / 9);
                if (box == null || x < expected[2].GetDouble() || x > expected[4].GetDouble() ||
                    box.CenterY < expected[3].GetDouble() || box.CenterY > expected[5].GetDouble())
                    errors.Add("yoloCenter");
            }
            void Match(string key, bool ok, ref int correct)
            {
                if (ok) correct++;
                else errors.Add(key);
            }
            Match("essence", snap.Reward.EssenceCount == essence, ref _essence);
            Match("prompt", snap.InteractPromptVisible == row.GetProperty("prompt").GetBoolean(), ref _prompt);
            Match("mount", snap.MountHudVisible == mount, ref _mount);
            Match("hp", (snap.EnemyHpBars.Length > 0) == row.GetProperty("hp").GetBoolean(), ref _hp);
            Match("amount", snap.Reward.YuniAmount == amount, ref _amountCorrect);
            Match("threshold", snap.Reward.MeetsThreshold(200) == (amount >= 200 || essence > 0), ref _threshold);
            if (snap.Reward.EssenceCount > 0) _essenceHits++;
            if (snap.InteractPromptVisible) _promptHits++;
            if (snap.MountHudVisible == true) _on++;
            if (snap.MountHudVisible == false) _off++;
            if (snap.EnemyHpBars.Length > 0) _hpHits++;
            if (amount != null)
            {
                _amounts++;
                var bank = sync.Inspect(frame, scene, ms, false).Reward.YuniAmount;
                Match("ocr", _parsed == amount, ref _ocrCorrect);
                if (bank == amount) _bankCorrect++;
                if (calls != 1 || snap.Reward.EvidenceSource != "currency_ocr") errors.Add("ocrSource");
                var repeated = await engine.InspectAsync(frame, scene, ms, detectObjects: false);
                if (_times.Count != before + calls || repeated.Reward != snap.Reward) errors.Add("duplicateOCR");
                Console.WriteLine($"amount {width}x{height} {current}#{seq} expected={amount} raw=[{_raw}] parsed={_parsed} " +
                    $"bank={bank} result={snap.Reward.YuniAmount} ms={(calls > 0 ? _times[^1] : 0):F3}");
            }
            else if (calls > 0) { _unexpected += calls; errors.Add("unexpectedOCR"); }
            if (errors.Count > 0)
            {
                _errors++;
                Console.WriteLine($"FAIL {width}x{height} {current}#{seq} {string.Join(',', errors)} " +
                    $"on={snap.MountHudVisible} F={snap.InteractPromptVisible} hp={snap.EnemyHpBars.Length} " +
                    $"essence={snap.Reward.EssenceCount} yuni={snap.Reward.YuniAmount}");
            }
            _frames++;
        }
        _times.Sort();
        int n = _times.Count;
        double median = n == 0 ? 0 : (_times[(n - 1) / 2] + _times[n / 2]) / 2;
        Console.WriteLine($"HUD {width}x{height} frames={_frames} failures={_errors} amount={_amountCorrect} threshold={_threshold} " +
            $"essence={_essence}({ _essenceHits}) prompt={_prompt}({_promptHits}) mount={_mount}({_on}/{_off}) hp={_hp}({_hpHits}) " +
            $"ocr={_ocrCorrect}/{_amounts} bank={_bankCorrect}/{_amounts} calls={n} unexpected={_unexpected} " +
            $"medianMs={median:F3} maxMs={_times.LastOrDefault():F3} yoloFrames={_inferred}");
        return _errors + (_amounts == 14 && _frames == 52 && _inferred > 0 ? 0 : 1);
    }
}
