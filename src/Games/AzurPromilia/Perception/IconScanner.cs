using APAPNext.Core.Storage;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia.Perception;

// Thresholds and central ellipse adapted from APAP src/image/minimap_special_icon.py.
// Each color gets a separate candidate budget so bright terrain cannot starve purple icons.
public static class IconScanner
{
    private readonly record struct Seed(Point Center, bool Egg);
    public static Point[] Candidates(Mat image, bool world) =>
        Seeds(image, world).Select(seed => seed.Center).ToArray();

    private static Seed[] Seeds(Mat image, bool world)
    {
        double scale = image.Height / 1080d;
        int cx = (int)Math.Round(144.5 * image.Width / 1920), cy = (int)Math.Round(123 * scale);
        int r = (int)Math.Round(100 * scale);
        int w = image.Width * 650 / 1920, h = image.Height * 380 / 1080;
        var roi = world ? new Rect(image.Width / 2 - w, image.Height / 2 - h, 2 * w, 2 * h)
            : new Rect(cx - r, cy - r, 2 * r, 2 * r);
        if (roi.X < 0 || roi.Y < 0 || roi.Right > image.Width || roi.Bottom > image.Height ||
            roi.Width < 8 || roi.Height < 8) return [];
        using var patch = image.SubMat(roi);
        using var sampled = new Mat();
        int stride = world ? 2 : 1;
        if (world) Cv2.Resize(patch, sampled, new Size(w, h), interpolation: InterpolationFlags.Area);
        using var hsv = new Mat();
        Cv2.CvtColor(world ? sampled : patch, hsv, ColorConversionCodes.BGR2HSV);
        using var purple = new Mat();
        using var gold = new Mat();
        using var white = new Mat();
        Cv2.InRange(hsv, world ? new Scalar(110, 30, 75) : new Scalar(108, 32, 130), new Scalar(165, 255, 255), purple);
        Cv2.InRange(hsv, new Scalar(15, 70, 130), new Scalar(38, 255, 255), gold);
        Cv2.InRange(hsv, new Scalar(0, 0, 170), new Scalar(180, 90, 255), white);
        List<Seed> points = [];
        bool Inside(Point p, bool egg = false)
        {
            if (world) return double.Hypot((p.X - image.Width / 2d) / w, (p.Y - image.Height / 2d) / h) <= 1;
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
            // World proposals use a half-resolution mask. Prefer roughly 20 px glyphs
            // over large scenery while retaining a separate budget for egg shells.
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
            // Join anti-aliased fragments. Use the original pixels for centring, not the halo.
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
        // As in _egg_shells, brighter slices separate an oval from an adjacent pale road or label.
        // Share the proposal budget across all thresholds and retain the same CNN cutoff.
        if (!world)
            foreach (int level in new[] { 190, 205 })
            {
                if (eggsLeft == 0) break;
                Cv2.InRange(hsv, new Scalar(0, 0, level), new Scalar(180, 90, 255), white);
                Add(white, true);
            }
        // A pale background sometimes joins the shell. Test only compact connected gold
        // components with white pixels on all four sides, never a whole patch of gold terrain.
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
        return points.ToArray();
    }

    // Require a compact gold center enclosed by a neutral shell. Gold terrain alone is not evidence.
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

    // Legacy special_icon_cnn.py uses the centre of the actual classifier crop.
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

    // Own a bounded copy, never capture a Mat or the full frame in the worker closure.
    public static Discovery WithEvidence(Discovery hit, Mat image, Point p, double confidence, byte[] patch)
    {
        bool world = hit.Source == "world_observer";
        double scale = image.Height / 1080d;
        int radius = Math.Max(1, (int)Math.Round((world ? 88 : 110) * scale));
        int cx = world ? p.X : (int)Math.Round(144.5 * image.Width / 1920);
        int cy = world ? p.Y : (int)Math.Round(123 * scale);
        int side = Math.Min(2 * radius, Math.Min(image.Width, image.Height));
        int left = Math.Clamp(cx - radius, 0, image.Width - side);
        int top = Math.Clamp(cy - radius, 0, image.Height - side);
        using var roi = image.SubMat(new Rect(left, top, side, side));
        using var small = new Mat();
        Cv2.Resize(roi, small, new Size(224, 224), interpolation: InterpolationFlags.Area);
        var pixels = new byte[224 * 224 * 3];
        using var bgr = Mat.FromPixelData(224, 224, MatType.CV_8UC3, pixels);
        if (small.Channels() == 4) Cv2.CvtColor(small, bgr, ColorConversionCodes.BGRA2BGR);
        else small.CopyTo(bgr);
        return hit with
        {
            Evidence = new(DateTimeOffset.Now, "", confidence, (p.X - left) / (double)side,
                (p.Y - top) / (double)side, (world ? 44 : 32) * scale / side, hit.FrameId),
            Encode = () => Encode(pixels, patch)
        };
    }

    private static (byte[], byte[]) Encode(byte[] pixels, byte[] patch)
    {
        try
        {
            using var image = Mat.FromPixelData(224, 224, MatType.CV_8UC3, pixels);
            using var rgb = Mat.FromPixelData(32, 32, MatType.CV_8UC3, patch);
            using var bgr = new Mat();
            Cv2.CvtColor(rgb, bgr, ColorConversionCodes.RGB2BGR);
            return (image.ImEncode(".jpg"), bgr.ImEncode(".png"));
        }
        catch (OpenCVException ex) { throw new IOException("截图编码失败", ex); }
    }

    public static IconObservation[] Scan(Mat image, SpecialKiboClassifier? minimap, SpecialKiboClassifier? world,
        double x, double y, double unitsPerPixel, string map, string frameId, CancellationToken token)
    {
        if (minimap?.IsWorld == true || world?.IsWorld == false) throw new ArgumentException("Wrong icon model");
        List<IconObservation> hits = [];
        double cx = Math.Round(144.5 * image.Width / 1920), cy = Math.Round(123 * image.Height / 1080d);
        foreach (var model in new[] { minimap, world })
        {
            if (model == null) continue;
            token.ThrowIfCancellationRequested();
            List<(Point Center, string Kind, float Confidence, byte[] Patch)> proposals = [];
            int refinements = 4;
            int shift = Math.Max(1, (int)Math.Round(3 * image.Height / 1080d));
            foreach (var (p, egg) in Seeds(image, model.IsWorld))
            {
                token.ThrowIfCancellationRequested();
                var score = model.Predict(image, p.X, p.Y, out var patch);
                if (!egg && !model.IsWorld && score.SpecialKibo < .9 && refinements > 0 && PurplePixels(patch) >= 4)
                {
                    refinements--;
                    foreach (var offset in new[] { new Point(-shift, 0), new Point(shift, 0), new Point(0, -shift), new Point(0, shift) })
                    {
                        token.ThrowIfCancellationRequested();
                        var retry = model.Predict(image, p.X + offset.X, p.Y + offset.Y, out var alternate);
                        if (retry.SpecialKibo < .9 || PurplePixels(alternate) < 4) continue;
                        // Keep the measured bearing even when the CNN needs a shifted crop.
                        score = retry;
                        patch = alternate;
                        break;
                    }
                }
                if (!egg && !model.IsWorld && score.SpecialKibo >= .9 && PurplePixels(patch) < 4) continue;
                var kind = egg && score.Egg >= .9 ? "egg" : !egg && score.SpecialKibo >= .9 ? "special_kibo" : null;
                if (kind == null) continue;
                proposals.Add((p, kind, egg ? score.Egg : score.SpecialKibo, patch));
            }
            // A single buoy often produces both white and colored contours. Resolve competing
            // labels within its footprint before assigning IDs or projecting coordinates.
            foreach (var (p, kind, confidence, patch) in proposals.OrderByDescending(v => v.Confidence))
            {
                double sx = p.X * 1920d / image.Width, sy = p.Y * 1080d / image.Height;
                if (hits.Any(h => (h.Hit.Source == "world_observer") == model.IsWorld &&
                    double.Hypot(sx - h.ScreenX, sy - h.ScreenY) < (model.IsWorld ? 23 : 12))) continue;
                // Bearing alone does not determine depth. World and rim hits are observations only.
                // A resized or glowing icon can move its centre two pixels inward.
                // Prefer a bearing in this band to a falsely precise nearby map coordinate.
                const double rim = 64.8;
                if (model.IsWorld || double.Hypot(p.X - cx, p.Y - cy) >= rim * image.Height / 1080d)
                {
                    string source = model.IsWorld ? "world_observer" : "rim_observer";
                    hits.Add(new(new(kind, map, x, y, source, $"{frameId}:{source}:{p.X},{p.Y}"), sx, sy));
                }
                else
                    hits.Add(new(new(kind, map, x + (p.X - cx) * unitsPerPixel, y - (p.Y - cy) * unitsPerPixel,
                        "minimap_estimate", frameId), sx, sy));
                hits[^1] = hits[^1] with
                {
                    Pixel = p, Confidence = confidence, Patch = patch,
                    StrongPurple = kind == "special_kibo" && confidence >= .95 && PurplePixels(patch) >= 32,
                    Bearing = model.IsWorld ? null : Math.Atan2(p.X - cx, cy - p.Y)
                };
            }
        }
        return hits.ToArray();
    }
}
