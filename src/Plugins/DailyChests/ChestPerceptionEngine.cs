using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace Apap.Plugins.DailyChests;

public sealed record ChestVisionOptions(string ModelPath, string TemplateDirectory)
{
    public BossBarOptions BossBar { get; init; } = BossBarOptions.Default;
    public double ChestConfidence { get; init; } = .45;
    public double MimicConfidence { get; init; } = .65;
    public double CandidateScore { get; init; } = .25;
    public double NmsIou { get; init; } = .45;
    public int MaxDetections { get; init; } = 32;
    public double PromptScore { get; init; } = .85;
    public double CurrencyScore { get; init; } = .69;
    public double EssenceScore { get; init; } = .90;
    public double MountOn { get; init; } = .80;
    public double MountOff { get; init; } = .67;
    public int MinDigitHeight { get; init; } = 1800;
    public double DigitIou { get; init; } = .82;
    public double DigitMargin { get; init; } = .08;
    public int[] StrokeThresholds { get; init; } = [105, 120, 130];
    public long EpisodeGapMs { get; init; } = 600;
    public int InferenceThreads { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
}

/// <summary>Single consumer. No Frame reference or borrowed pixel buffer survives Inspect.</summary>
public sealed class ChestPerceptionEngine : IChestPerceptionEngine
{
    private readonly ChestVisionOptions _options;
    private readonly ChestHud _hud;
    private readonly ChestRewardTracker _tracker;
    private readonly ChestHealthBars _bars = new();
    private readonly Mat _native = new(), _combat = new(), _resized = new();
    private readonly InferenceSession _session;
    private readonly RunOptions _run = new();
    private readonly OrtValue _tensor;
    private readonly int _width, _height;
    private ChestPerceptionSnapshot? _last;
    private long _captureId;
    private bool _inferred;
    private bool _disposed;

    public IReadOnlyList<(bool Mimic, ChestDetectionBox Box)> Detections { get; private set; } = [];

    public ChestPerceptionEngine(ChestVisionOptions options)
    {
        _options = options;
        _tracker = new(options.EpisodeGapMs);
        _hud = new(options);
        try
        {
            options.BossBar.Validate();
            if (options.EpisodeGapMs <= 0 || options.MinDigitHeight < 1800 || options.MaxDetections < 1 ||
                options.StrokeThresholds.Length == 0 || options.InferenceThreads < 1 ||
                new[] { options.CandidateScore, options.NmsIou, options.ChestConfidence, options.MimicConfidence,
                    options.PromptScore, options.CurrencyScore, options.EssenceScore, options.MountOn, options.MountOff,
                    options.DigitIou, options.DigitMargin }.Any(s => !double.IsFinite(s) || s is <= 0 or > 1))
                throw new DataError("dailyChests.invalidVisionOptions");
            _hud.Load();
            using var config = new SessionOptions { IntraOpNumThreads = options.InferenceThreads };
            _session = new InferenceSession(options.ModelPath, config);
            var shape = _session.InputMetadata.Single().Value.Dimensions;
            if (shape is not [1, 3, > 0, > 0]) throw new DataError("dailyChests.invalidModel");
            (_height, _width) = (shape[2], shape[3]);
            _tensor = OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance,
                TensorElementType.Float, [1, 3, _height, _width]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tensor?.Dispose();
        _run.Dispose();
        _session?.Dispose();
        _hud.Dispose();
        _bars.Dispose();
        _native.Dispose();
        _combat.Dispose();
        _resized.Dispose();
    }

    public void ResetForNewRun()
    {
        _last = null;
        Detections = [];
        _tracker.Reset();
    }

    public BossBarOptions BossBar => _options.BossBar;

    public static BossBarReading DetectBossHpBar(Frame frame, BossBarOptions? options = null) =>
        (options ?? BossBarOptions.Default).Measure(frame.Pixels, frame.Width, frame.Height, frame.Stride);

    public ChestPerceptionSnapshot Inspect(Frame frame, Scene scene, long nowMs) => Inspect(frame, scene, nowMs, true);

    public ChestPerceptionSnapshot Inspect(Frame frame, Scene scene, long nowMs, bool detectObjects)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_captureId != frame.CaptureId || _last is { } previous &&
            (previous.NativeHeight != frame.Height || previous.NativeWidth != frame.Width))
        {
            _captureId = frame.CaptureId;
            _last = null;
            _tracker.ChangeSource();
        }
        long stamp = frame.CapturedMs > 0 ? frame.CapturedMs : nowMs;
        if (_last is { } prior && (frame.Sequence > 0 && frame.Sequence <= prior.FrameSequence ||
            stamp <= prior.CapturedMs) && (!detectObjects || _inferred)) return prior;
        using var pixels = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);
        Cv2.CvtColor(pixels, _native, ColorConversionCodes.BGRA2BGR);
        var hud = _hud.Read(_native);
        var reward = _tracker.Observe(frame.Sequence, stamp, hud.Currency, hud.Amount, hud.Essence);
        Cv2.Resize(_native, _combat, new Size(1920, 1080), 0, 0, InterpolationFlags.Area);
        var hp = _bars.Detect(_combat);
        Detections = detectObjects ? Infer() : [];
        _inferred = detectObjects;
        var chest = Detections.FirstOrDefault(d => !d.Mimic && d.Box.Confidence >= _options.ChestConfidence).Box;
        var mimic = Detections.FirstOrDefault(d => d.Mimic && d.Box.Confidence >= _options.MimicConfidence).Box;
        return _last = new(frame.Sequence, stamp, frame.Width, frame.Height, hud.Prompt, hud.Mount, scene.Flying,
            chest, mimic, hp, reward, DetectBossHpBar(frame, BossBar).Hit);
    }

    private static void Suppress(Mat image, Rect roi)
    {
        roi = roi.Intersect(new Rect(0, 0, image.Width, image.Height));
        if (roi.Width <= 0 || roi.Height <= 0) return;
        using var area = new Mat(image, roi);
        using var thumb = new Mat();
        Cv2.Resize(area, thumb, new Size(Math.Max(1, roi.Width / 75), Math.Max(1, roi.Height / 75)),
            0, 0, InterpolationFlags.Area);
        Cv2.Resize(thumb, area, roi.Size, 0, 0, InterpolationFlags.Linear);
    }

    private List<(bool Mimic, ChestDetectionBox Box)> Infer()
    {
        int w = _native.Width, h = _native.Height;
        double ratio = 1035.0 / h;
        int pad = (int)Math.Floor((1920 - Math.Round(w * ratio)) / 2);
        int X(int x) => Math.Clamp((int)Math.Round((x - pad) / ratio), 0, w);
        int Y(int y) => (int)Math.Round(y / ratio);
        var nativeBars = _bars.Detect(_native);
        Suppress(_native, Rect.FromLTRB(X(1068), Y(515), X(1475), Y(580)));
        int dx = (int)Math.Round(380 * (h / 2070.0));
        foreach (var bar in nativeBars)
        {
            int x = (int)Math.Round(bar.CenterX * w), y = (int)Math.Round(bar.CenterY * h);
            Suppress(_native, Rect.FromLTRB(x - dx, y - Y(65), x + dx, y + (int)Math.Round(21 * (h / 2070.0))));
        }
        var rect = Rect.FromLTRB(X(240), Y(50), X(1680), Y(986));
        using var crop = new Mat(_native, rect);
        double scale = Math.Min((double)_width / crop.Width, (double)_height / crop.Height);
        int rw = (int)Math.Round(crop.Width * scale), rh = (int)Math.Round(crop.Height * scale);
        int left = (_width - rw) / 2, top = (_height - rh) / 2;
        Cv2.Resize(crop, _resized, new Size(rw, rh), 0, 0, InterpolationFlags.Linear);
        var rgb = _tensor.GetTensorMutableDataAsSpan<float>();
        var data = _resized.AsSpan<Vec3b>();
        const float unit = 1f / 255;
        rgb.Fill(114 * unit);
        int plane = _height * _width;
        for (int y = 0; y < rh; y++)
        {
            int dst = (y + top) * _width + left;
            for (int x = 0; x < rw; x++, dst++)
            {
                var p = data[y * rw + x];
                rgb[dst] = p.Item2 * unit;
                rgb[plane + dst] = p.Item1 * unit;
                rgb[2 * plane + dst] = p.Item0 * unit;
            }
        }
        using var outputs = _session.Run(_run, _session.InputNames, [_tensor], _session.OutputNames);
        var result = outputs.First();
        if (result.GetTensorTypeAndShape().Shape is not [1, 6, > 0]) throw new DataError("dailyChests.invalidModel");
        var raw = result.GetTensorDataAsSpan<float>();
        int n = raw.Length / 6;
        var candidates = new List<(bool Mimic, ChestDetectionBox Box)>();
        double MapX(double x) => (Math.Clamp((x - left) / scale, 0, rect.Width) + rect.Left) / w;
        double MapY(double y) => (Math.Clamp((y - top) / scale, 0, rect.Height) + rect.Top) / h;
        for (int i = 0; i < n; i++)
        {
            float a = raw[4 * n + i], b = raw[5 * n + i];
            if (Math.Max(a, b) <= _options.CandidateScore) continue;
            double cx = raw[i], cy = raw[i + n], dx2 = raw[i + 2 * n] * .5, dy2 = raw[i + 3 * n] * .5;
            double l = MapX(cx - dx2), r = MapX(cx + dx2), t = MapY(cy - dy2), bottom = MapY(cy + dy2);
            var box = new ChestDetectionBox((l + r) / 2, (t + bottom) / 2, r - l, bottom - t, Math.Max(a, b));
            if (box.IsValid) candidates.Add((b > a, box));
        }
        var kept = new List<(bool Mimic, ChestDetectionBox Box)>();
        foreach (var d in candidates.OrderByDescending(d => d.Box.Confidence))
        {
            if (kept.Any(k => k.Mimic == d.Mimic && IoU(k.Box, d.Box) > _options.NmsIou)) continue;
            kept.Add(d);
            if (kept.Count >= _options.MaxDetections) break;
        }
        return kept;
    }

    public static double IoU(ChestDetectionBox a, ChestDetectionBox b)
    {
        static double Overlap(double x, double y, double w, double v) =>
            Math.Max(0, Math.Min(Math.Min(w, v), (w + v) / 2 - Math.Abs(x - y)));
        double intersection = Overlap(a.CenterX, b.CenterX, a.Width, b.Width) *
            Overlap(a.CenterY, b.CenterY, a.Height, b.Height);
        return intersection <= 0 ? 0 : intersection / (a.Width * a.Height + b.Width * b.Height - intersection);
    }
}
