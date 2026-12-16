using System.Runtime.InteropServices;
using Apap.Core;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>
/// 4-class ONNX CNN special Kibo and Kibo egg detector (minimap + world buoy),
/// ported from feat/patrol-foundation with 1920x1080 baseline and 720p-4K proportional scaling.
/// </summary>
internal sealed class IconCnnDetector : IDisposable
{
    internal readonly record struct Scores(float Egg, float SpecialKibo, float OtherIcon, float Background);
    private readonly record struct Seed(Point Center, bool Egg);

    internal sealed class Classifier : IDisposable
    {
        private readonly InferenceSession _session;
        public bool IsWorld { get; }

        public Classifier(string modelPath)
        {
            using var options = new SessionOptions { IntraOpNumThreads = 1 };
            _session = new InferenceSession(modelPath, options);
            var meta = _session.ModelMetadata.CustomMetadataMap;
            if (!meta.TryGetValue("classes", out var labels) || labels != "egg,special_kibo,other_icon,background" ||
                !meta.TryGetValue("source", out var source) || source is not ("special_kibo_cnn" or "world_buoy_cnn"))
            {
                _session.Dispose();
                throw new InvalidDataException("Unexpected icon ONNX model metadata");
            }
            IsWorld = source == "world_buoy_cnn";
        }

        public Scores Predict(Mat frame, double cx, double cy, double scale, out byte[] patch)
        {
            double half = IsWorld ? Math.Max(14, Math.Round(22 * scale)) : Math.Max(6, 16 * scale);
            if (IsWorld) { cx = Math.Round(cx); cy = Math.Round(cy); }
            int left = (int)Math.Round(cx - half), right = (int)Math.Round(cx + half);
            int top = (int)Math.Round(cy - half), bottom = (int)Math.Round(cy + half);
            using var crop = frame.SubMat(Math.Max(0, top), Math.Min(frame.Height, bottom),
                Math.Max(0, left), Math.Min(frame.Width, right));
            using var rgb = new Mat();
            Cv2.CvtColor(crop, rgb, frame.Channels() == 4 ? ColorConversionCodes.BGRA2RGB : ColorConversionCodes.BGR2RGB);
            using var padded = new Mat();
            if (!IsWorld)
                Cv2.CopyMakeBorder(rgb, padded, Math.Max(0, -top), Math.Max(0, bottom - frame.Height),
                    Math.Max(0, -left), Math.Max(0, right - frame.Width), BorderTypes.Replicate | BorderTypes.Isolated);
            using var small = new Mat();
            Cv2.Resize(IsWorld ? rgb : padded, small, new Size(32, 32), interpolation: InterpolationFlags.Area);
            patch = new byte[32 * 32 * 3];
            Marshal.Copy(small.Data, patch, 0, patch.Length);
            var input = new DenseTensor<float>([1, 3, 32, 32]);
            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                var pixel = small.At<Vec3b>(y, x);
                for (int c = 0; c < 3; c++) input[0, c, y, x] = pixel[c] / 255f;
            }
            using var output = _session.Run([NamedOnnxValue.CreateFromTensor("rgb", input)]);
            var p = output.Single().AsTensor<float>();
            return new(p[0, 0], p[0, 1], p[0, 2], p[0, 3]);
        }

        public void Dispose() => _session.Dispose();
    }

    private readonly Classifier _minimap;
    private readonly Classifier? _world;

    private IconCnnDetector(Classifier minimap, Classifier? world)
    {
        _minimap = minimap;
        _world = world;
    }

    public static (bool HasMinimap, bool HasWorld, bool ManifestVerified, string Precision) InspectStatus(
        string? modelRoot, string? iconPrecision = null)
    {
        bool preferInt8 = ResolvePreferInt8(iconPrecision);
        string precision = preferInt8 ? "int8" : "fp32";
        foreach (string dir in CandidateDirs(modelRoot))
        {
            if (!Directory.Exists(dir)) continue;
            bool hasManifest = ModelCatalog.TryLoadManifest(dir, out var manifest);
            string? miniPath = PickModel(dir, "special_kibo_cnn", preferInt8, manifest);
            if (miniPath == null) continue;
            string? worldPath = PickModel(dir, "world_buoy_cnn", preferInt8, manifest);
            bool usedInt8 = Path.GetFileName(miniPath).Contains("_int8", StringComparison.OrdinalIgnoreCase);
            return (true, worldPath != null, hasManifest, usedInt8 ? "int8" : "fp32");
        }
        return (false, false, false, precision);
    }

    private static bool ResolvePreferInt8(string? iconPrecision)
    {
        if (!string.IsNullOrWhiteSpace(iconPrecision))
            return string.Equals(iconPrecision, "int8", StringComparison.OrdinalIgnoreCase);
        return string.Equals(
            Environment.GetEnvironmentVariable("APAP_ICON_PRECISION"),
            "int8", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> CandidateDirs(string? modelRoot)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(modelRoot))
        {
            dirs.Add(Path.Combine(modelRoot, "discovery"));
            dirs.Add(modelRoot);
        }
        dirs.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "APAP-Next", "data", "models"));
        return dirs.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string? PickModel(string dir, string stem, bool int8First, ModelManifest? manifest)
    {
        string first = int8First ? $"{stem}_int8.onnx" : $"{stem}.onnx";
        if (ModelCatalog.VerifyFile(dir, first, manifest, out var firstPath) == ModelVerificationStatus.Verified)
            return firstPath;
        string second = int8First ? $"{stem}.onnx" : $"{stem}_int8.onnx";
        return ModelCatalog.VerifyFile(dir, second, manifest, out var secondPath) == ModelVerificationStatus.Verified
            ? secondPath : null;
    }

    public static IconCnnDetector? TryOpen(string? modelRoot, string? iconPrecision = null)
    {
        bool preferInt8 = ResolvePreferInt8(iconPrecision);

        foreach (string dir in CandidateDirs(modelRoot))
        {
            if (!Directory.Exists(dir)) continue;
            ModelCatalog.TryLoadManifest(dir, out var manifest);
            string? miniPath = PickModel(dir, "special_kibo_cnn", preferInt8, manifest);
            if (miniPath == null) continue;
            string? worldPath = PickModel(dir, "world_buoy_cnn", preferInt8, manifest);
            Classifier? mini = null;
            Classifier? world = null;
            try
            {
                mini = new Classifier(miniPath);
                if (mini.IsWorld) { mini.Dispose(); continue; }
                if (worldPath != null)
                {
                    var w = new Classifier(worldPath);
                    if (w.IsWorld) world = w;
                    else w.Dispose();
                }
                return new IconCnnDetector(mini, world);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OnnxRuntimeException)
            {
                world?.Dispose();
                mini?.Dispose();
            }
        }
        return null;
    }

    public IconHit[] Observe(Mat pixels, PixelRect content, PixelRect region, bool miniOnly)
    {
        double scale = content.Height / 1080.0;
        if (scale <= 0.2 || region.Width <= 4 || region.Height <= 4) return [];

        using var bgr = new Mat();
        using var contentView = pixels.Crop(content);
        if (contentView.Channels() == 4)
            Cv2.CvtColor(contentView, bgr, ColorConversionCodes.BGRA2BGR);
        else
            contentView.CopyTo(bgr);

        var localMini = new Rect(region.X - content.X, region.Y - content.Y, region.Width, region.Height)
            .Intersect(new Rect(0, 0, bgr.Width, bgr.Height));
        if (localMini.Width <= 4 || localMini.Height <= 4) return [];

        double cx = localMini.X + localMini.Width / 2.0;
        double cy = localMini.Y + localMini.Height / 2.0;
        double miniScale = localMini.Width / 184.0;

        var miniHits = DetectInView(bgr, localMini, cx, cy, scale, _minimap);
        if (miniHits.Count == 0) return [];

        bool worldEgg = false, worldSpecial = false;
        if (!miniOnly && _world != null)
        {
            var worldHits = WorldBuoyDetector.Detect(bgr, scale, _world);
            worldEgg = worldHits.Any(h => h.Kind == DiscoveryVision.Egg);
            worldSpecial = worldHits.Any(h => h.Kind == DiscoveryVision.Special);
        }

        return miniHits.Select(h => new IconHit(
            h.Kind,
            (h.Center.X - cx) / miniScale,
            (h.Center.Y - cy) / miniScale,
            h.Confidence,
            h.Kind == DiscoveryVision.Special ? worldSpecial : worldEgg)).ToArray();
    }

    private static List<(Point Center, string Kind, float Confidence)> DetectInView(
        Mat bgr, Rect roi, double cx, double cy, double scale, Classifier model)
    {
        bool world = model.IsWorld;
        var proposals = new List<(Point Center, string Kind, float Confidence)>();
        int refinements = 4;
        int shift = Math.Max(1, (int)Math.Round(3 * scale));

        foreach (var (p, egg) in Seeds(bgr, roi, cx, cy, scale, world))
        {
            var score = model.Predict(bgr, p.X, p.Y, scale, out var patch);
            if (!egg && !world && score.SpecialKibo < 0.9f && refinements > 0 && PurplePixels(patch) >= 4)
            {
                refinements--;
                foreach (var offset in new[] { new Point(-shift, 0), new Point(shift, 0), new Point(0, -shift), new Point(0, shift) })
                {
                    int nx = Math.Clamp(p.X + offset.X, 0, bgr.Width - 1);
                    int ny = Math.Clamp(p.Y + offset.Y, 0, bgr.Height - 1);
                    var retry = model.Predict(bgr, nx, ny, scale, out var alternate);
                    if (retry.SpecialKibo < 0.9f || PurplePixels(alternate) < 4) continue;
                    score = retry;
                    patch = alternate;
                    break;
                }
            }
            if (!egg && !world && score.SpecialKibo >= 0.9f && PurplePixels(patch) < 4) continue;
            if (!WorldBuoyMath.PassesStage2Gate(
                    score.Egg, score.SpecialKibo, score.OtherIcon, score.Background,
                    expectEgg: egg, out float conf, out _,
                    minConfidence: 0.85f, minMargin: 0.35f))
                continue;
            proposals.Add((p, egg ? DiscoveryVision.Egg : DiscoveryVision.Special, conf));
        }

        var accepted = new List<(Point Center, string Kind, float Confidence)>();
        double nmsDist = (world ? 23 : 12) * scale;
        foreach (var item in proposals.OrderByDescending(v => v.Confidence))
        {
            if (accepted.Any(a => double.Hypot(a.Center.X - item.Center.X, a.Center.Y - item.Center.Y) < nmsDist))
                continue;
            accepted.Add(item);
        }
        return accepted;
    }

    private static Seed[] Seeds(Mat bgr, Rect roi, double cx, double cy, double scale, bool world)
    {
        if (roi.Width < 8 || roi.Height < 8) return [];
        using var patch = bgr.SubMat(roi);
        using var sampled = new Mat();
        int stride = world ? 2 : 1;
        if (world) Cv2.Resize(patch, sampled, new Size(Math.Max(4, roi.Width / 2), Math.Max(4, roi.Height / 2)), interpolation: InterpolationFlags.Area);
        using var hsv = new Mat();
        Cv2.CvtColor(world ? sampled : patch, hsv, ColorConversionCodes.BGR2HSV);
        using var purple = new Mat();
        using var gold = new Mat();
        using var white = new Mat();
        Cv2.InRange(hsv, world ? new Scalar(110, 30, 75) : new Scalar(108, 32, 130), new Scalar(165, 255, 255), purple);
        Cv2.InRange(hsv, new Scalar(15, 70, 130), new Scalar(38, 255, 255), gold);
        Cv2.InRange(hsv, new Scalar(0, 0, 170), new Scalar(180, 90, 255), white);

        double halfW = roi.Width / 2.0, halfH = roi.Height / 2.0;
        var points = new List<Seed>();
        bool Inside(Point p, bool egg = false)
        {
            if (world) return double.Hypot((p.X - cx) / halfW, (p.Y - cy) / halfH) <= 1.0;
            double radius = double.Hypot(p.X - cx, p.Y - cy) / scale;
            return radius >= (egg ? 18 : 9) && radius <= 78;
        }

        int eggsLeft = 8;
        void Add(Mat mask, bool egg)
        {
            Cv2.FindContours(mask, out Point[][] contours, out var hierarchy,
                egg && !world ? RetrievalModes.CComp : RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            double size = scale / stride;
            int budget = egg ? eggsLeft : world ? 14 : 12;
            int maxWidth = !world ? 42 : egg ? 46 : 84;
            int maxHeight = !world ? 42 : egg ? 58 : 92;
            var boxes = contours.Where((_, i) => hierarchy[i].Parent < 0).Select(c => Cv2.BoundingRect(c))
                .Where(b => b.Width <= maxWidth * size && b.Height <= maxHeight * size &&
                    b.Width * b.Height >= (world ? 12 : 2) * size * size)
                .OrderBy(b => !egg && world
                    ? Math.Abs(b.Width * b.Height / (size * size) - 400) + 100 * Math.Abs(Math.Log((double)b.Width / b.Height))
                    : -b.Width * b.Height);
            foreach (var b in boxes)
            {
                var p = new Point(roi.X + stride * (2 * b.X + b.Width) / 2,
                    roi.Y + stride * (2 * b.Y + b.Height) / 2);
                if (!Inside(p, egg) || points.Any(q => q.Egg == egg &&
                    double.Hypot(p.X - q.Center.X, p.Y - q.Center.Y) < 5 * scale)) continue;
                if (egg && !EggShell(white, gold, b, size, world)) continue;
                points.Add(new(p, egg));
                if (egg) eggsLeft--;
                if (--budget == 0) break;
            }
        }

        Add(purple, false);
        if (!world)
        {
            int gap = Math.Max(1, (int)Math.Round(scale));
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * gap + 1, 2 * gap + 1));
            using var joined = new Mat();
            Cv2.Dilate(purple, joined, kernel);
            Cv2.FindContours(joined, out Point[][] blobs, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            foreach (var box in blobs.Select(c => Cv2.BoundingRect(c)).OrderByDescending(b => b.Width * b.Height))
            {
                if (points.Count >= 16) break;
                if (box.Width > 42 * scale || box.Height > 48 * scale) continue;
                using var part = purple.SubMat(box);
                var m = Cv2.Moments(part, true);
                if (m.M00 < Math.Max(3, 3 * scale * scale) || m.M00 > 900 * scale * scale) continue;
                var p = new Point(roi.X + box.X + (int)Math.Round(m.M10 / m.M00), roi.Y + box.Y + (int)Math.Round(m.M01 / m.M00));
                if (Inside(p) && points.All(q => double.Hypot(p.X - q.Center.X, p.Y - q.Center.Y) >= 5 * scale))
                    points.Add(new(p, false));
            }
        }

        Add(white, true);
        if (!world)
            foreach (int level in new[] { 190, 205 })
            {
                if (eggsLeft == 0) break;
                Cv2.InRange(hsv, new Scalar(0, 0, level), new Scalar(180, 90, 255), white);
                Add(white, true);
            }

        if (!world && eggsLeft > 0)
        {
            Cv2.InRange(hsv, new Scalar(0, 0, 170), new Scalar(180, 90, 255), white);
            Cv2.FindContours(gold, out Point[][] cores, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            foreach (var core in cores.OrderByDescending(c => Cv2.ContourArea(c)))
            {
                var b = Cv2.BoundingRect(core);
                if (b.Width / scale is < 6 or > 15 || b.Height / scale is < 8 or > 18 ||
                    Cv2.ContourArea(core) < .45 * b.Width * b.Height) continue;
                int x = b.X + b.Width / 2, y = b.Y + b.Height / 2 - (int)Math.Round(2 * scale);
                var p = new Point(roi.X + x, roi.Y + y);
                if (!Inside(p, true) || points.Any(q => q.Egg && double.Hypot(p.X - q.Center.X, p.Y - q.Center.Y) < 5 * scale)) continue;
                int rx = (int)Math.Round(11 * scale), ry = (int)Math.Round(13 * scale);
                if (x < rx || x + rx >= white.Width || y < ry || y + ry >= white.Height) continue;
                var box = new Rect(x - rx, y - ry, rx * 2, ry * 2);
                using var inner = new Mat(gold.Size(), MatType.CV_8UC1, Scalar.Black);
                Cv2.DrawContours(inner, new[] { core }, 0, Scalar.White, -1);
                Cv2.BitwiseAnd(inner, gold, inner);
                if (!EggShell(white, inner, box, scale, false)) continue;
                points.Add(new(p, true));
                if (--eggsLeft == 0) break;
            }
        }
        return [.. points];
    }

    private static bool EggShell(Mat white, Mat gold, Rect box, double scale, bool world)
    {
        int w = box.Width, h = box.Height;
        if (w < (world ? 17 : 10) * scale || h < (world ? 22 : 15) * scale ||
            !world && (w > 28 * scale || h > 34 * scale) || (double)w / h is < .55 or > 1.12) return false;
        using var shell = white.SubMat(box);
        using var core = gold.SubMat(box);
        if (Cv2.CountNonZero(shell) < (world ? 80 : 45) * scale * scale) return false;
        int count = 0, enclosed = 0;
        double sx = 0, sy = 0;
        bool Border(int x, int y, int dx, int dy)
        {
            for (x += dx, y += dy; x >= 0 && y >= 0 && x < w && y < h; x += dx, y += dy)
                if (shell.At<byte>(y, x) != 0) return true;
            return false;
        }
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (core.At<byte>(y, x) == 0) continue;
            count++;
            sx += x + .5;
            sy += y + .5;
            if (Border(x, y, 1, 0) && Border(x, y, -1, 0) && Border(x, y, 0, 1) && Border(x, y, 0, -1)) enclosed++;
        }
        return count >= Math.Max((world ? 25 : 12) * scale * scale, .08 * w * h) &&
            sx / count / w is >= .32 and <= .68 && sy / count / h is >= .30 and <= .78 && enclosed >= .78 * count;
    }

    private static int PurplePixels(byte[] patch)
    {
        using var rgb = Mat.FromPixelData(32, 32, MatType.CV_8UC3, patch);
        using var core = rgb.SubMat(new Rect(7, 7, 18, 18));
        using var hsv = new Mat();
        using var mask = new Mat();
        Cv2.CvtColor(core, hsv, ColorConversionCodes.RGB2HSV);
        Cv2.InRange(hsv, new Scalar(115, 40, 50), new Scalar(170, 255, 255), mask);
        return Cv2.CountNonZero(mask);
    }

    public void Dispose()
    {
        _world?.Dispose();
        _minimap.Dispose();
    }
}
