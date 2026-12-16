using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public readonly record struct IconHit(string Kind, double Dx, double Dy, double Score, bool InWorld);

/// <summary>Local numerical colour profiles. No screenshot data is embedded in the application.</summary>
public sealed class DiscoveryVision : IDisposable
{
    public const string Egg = "discovery.egg", Special = "discovery.special";
    public string? Fingerprint { get; private set; }
    private readonly IconCnnDetector? _cnn;
    private readonly Mat? _egg, _special, _worldEgg, _worldSpecial;
    private readonly Mat? _eggProbe, _specialProbe;

    private DiscoveryVision(IconCnnDetector cnn)
    {
        _cnn = cnn;
    }

    private DiscoveryVision(byte[] bytes)
    {
        int offset = 8;
        Mat Read(int width, int height)
        {
            using var m = Mat.FromPixelData(height, width, MatType.CV_8UC3, bytes.AsSpan(offset, width * height * 3).ToArray());
            offset += width * height * 3;
            return m.Clone();
        }
        _egg = Read(19, 23);
        _special = Read(21, 23);
        _worldEgg = Read(24, 30);
        _worldSpecial = Read(29, 31);
        _eggProbe = new Mat();
        _specialProbe = new Mat();
        Cv2.Resize(_worldEgg, _eggProbe, new Size(6, 8), interpolation: InterpolationFlags.Area);
        Cv2.Resize(_worldSpecial, _specialProbe, new Size(7, 8), interpolation: InterpolationFlags.Area);
    }

    public static DiscoveryVision? Open(string? modelRoot)
    {
        if (IconCnnDetector.TryOpen(modelRoot) is { } cnn)
            return new DiscoveryVision(cnn);
        if (string.IsNullOrEmpty(modelRoot)) return null;
        var file = new FileInfo(Path.Combine(modelRoot, "discovery", "profile-v1.bin"));
        try
        {
            if (!file.Exists || file.Length != 7625) return null;
            var data = File.ReadAllBytes(file.FullName);
            return data.Length == 7625 && data.AsSpan(0, 8).SequenceEqual("APAPVIS1"u8) ? new(data) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OpenCVException) { return null; }
    }

    // A glowing egg can correlate with the special silhouette. Check colour coverage, centre and outline.
    private static bool Accept(Mat field, Mat pattern, Point p, bool special, bool world)
    {
        using var tile = new Mat(field, new Rect(p.X, p.Y, pattern.Width, pattern.Height));
        double error = Cv2.Norm(tile, pattern, NormTypes.L1) / (tile.Total() * 3);
        if (error > (world ? 39 : special ? 35 : 44)) return false;
        using var centre = new Mat(tile, new Rect(tile.Width / 2 - 4, tile.Height / 2 - 4, 9, 9));
        var c = Cv2.Mean(centre);
        double b = c.Val0, g = c.Val1, r = c.Val2;
        if (special ? (b < (world ? 175 : 200) || b - r < 11 || b - g < 21 || Math.Abs(g - r) > 45)
            : (r < 157 || r - b < 32 || g - b < 22)) return false;
        int count = 0, height = tile.Height, width = tile.Width;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var pix = tile.At<Vec3b>(y, x);
            if (special ? pix.Item0 > pix.Item2 + 10 && pix.Item0 > pix.Item1 + 8 && pix.Item2 > 89 && pix.Item0 > 135
                        : pix.Item2 > pix.Item0 + 40 && pix.Item2 > pix.Item1 + 12 && pix.Item2 > 140) count++;
        }
        return count >= tile.Total() * (world ? .13 : special ? .15 : .10);
    }

    private static void FindMini(Mat map, Mat pattern, bool special, List<IconHit> hits)
    {
        using var scores = new Mat();
        Cv2.MatchTemplate(map, pattern, scores, TemplateMatchModes.CCoeffNormed);
        for (int i = 0; i < 8; i++)
        {
            Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point p);
            if (peak < (special ? .57 : .69)) break;
            Cv2.Circle(scores, p, 12, Scalar.All(-1), -1);
            int dx = p.X + pattern.Width / 2 - 92, dy = p.Y + pattern.Height / 2 - 92;
            if (dx * dx + dy * dy > 74 * 74 || !Accept(map, pattern, p, special, false)) continue;
            hits.Add(new(special ? Special : Egg, dx, dy, peak, false));
        }
    }

    // Require a distinct world icon for every same-kind minimap candidate. A single world icon
    // cannot identify which of two candidates is real. Focused icons are drawn 22% larger.
    private static bool WorldMatch(Mat field, Mat coarse, Mat pattern, Mat probe, bool special, Rect exclude, int needed)
    {
        if (needed == 0) return false;
        var matches = new List<Point>();
        if (MatchSize(field, coarse, pattern, probe, special, exclude, needed, matches)) return true;
        using var enlarged = new Mat();
        using var enlargedProbe = new Mat();
        Cv2.Resize(pattern, enlarged, default, 1.22, 1.22);
        Cv2.Resize(enlarged, enlargedProbe, default, .25, .25, InterpolationFlags.Area);
        return MatchSize(field, coarse, enlarged, enlargedProbe, special, exclude, needed, matches);
    }

    private static bool MatchSize(Mat field, Mat coarse, Mat pattern, Mat probe, bool special, Rect exclude,
        int needed, List<Point> matches)
    {
        using var scores = new Mat();
        Cv2.MatchTemplate(coarse, probe, scores, TemplateMatchModes.CCoeffNormed);
        using var high = new Mat();
        for (int candidate = 0; candidate < 14; candidate++)
        {
            Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point p);
            if (peak < .48) return false;
            Cv2.Circle(scores, p, 5, Scalar.All(-1), -1);
            var box = new Rect(p.X * 4 - 7, p.Y * 4 - 7, pattern.Width + 14, pattern.Height + 14)
                .Intersect(new Rect(0, 0, field.Width, field.Height));
            if (box.Width < pattern.Width || box.Height < pattern.Height || box.IntersectsWith(exclude)) continue;
            using var tile = new Mat(field, box);
            Cv2.MatchTemplate(tile, pattern, high, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(high, out _, out peak, out _, out Point fine);
            if (peak < .66 || !Accept(tile, pattern, fine, special, true)) continue;
            var center = new Point(box.X + fine.X + pattern.Width / 2, box.Y + fine.Y + pattern.Height / 2);
            if (matches.Any(m => Math.Abs(center.X - m.X) < 15 && Math.Abs(center.Y - m.Y) < 15)) continue;
            matches.Add(center);
            if (matches.Count >= needed) return true;
        }
        return false;
    }

    /// <summary>Offsets are in the same 184-pixel reference diameter as terrain matching.</summary>
    public IconHit[] Observe(Frame frame, PixelRect region, bool miniOnly = false)
    {
        if (region.Width <= 1 || region.Height <= 1 || region.Intersect(frame.Content) != region) return [];
        using var pixels = frame.View();
        using var crop = pixels.Crop(region);
        using var reference = new Mat();
        using var map = new Mat();
        Cv2.Resize(crop, reference, new Size(184, 184), interpolation:
            crop.Width > 184 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        Cv2.CvtColor(reference, map, ColorConversionCodes.BGRA2BGR);

        if (_cnn != null)
        {
            var cnnHits = _cnn.Observe(pixels, frame.Content, region, miniOnly);
            Fingerprint = null;
            if (cnnHits.Length != 0 && map.GetArray(out Vec3b[] cnnData))
                Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Runtime.InteropServices.MemoryMarshal.AsBytes(cnnData.AsSpan())));
            return cnnHits;
        }

        if (_egg == null || _special == null || _worldEgg == null || _worldSpecial == null ||
            _eggProbe == null || _specialProbe == null) return [];

        List<IconHit> hits = [];
        FindMini(map, _special, true, hits);
        FindMini(map, _egg, false, hits);
        // Hash the normalized crop, never the icon template. Two poses cannot be hundreds
        // of metres apart while the entire minimap, down to its terrain pixels, is identical.
        Fingerprint = null;
        if (hits.Count != 0 && map.GetArray(out Vec3b[] data))
            Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan())));
        if (miniOnly || hits.Count == 0) return [.. hits];
        using var area = pixels.Crop(frame.Content);
        double ratio = 1080d / area.Height;
        int width = (int)Math.Round(ratio * area.Width / 4) * 4;
        if (width is < 400 or > 5120) return [.. hits];
        var exclude = new Rect((int)((region.X - frame.Content.X) * ratio) - 24,
            (int)((region.Y - frame.Content.Y) * ratio) - 24, (int)(region.Width * ratio) + 48,
            (int)(region.Height * ratio) + 48);
        using var scaled = new Mat();
        using var world = new Mat();
        using var coarse = new Mat();
        Cv2.Resize(area, scaled, new Size(width, 1080), interpolation:
            area.Height > 1080 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        Cv2.CvtColor(scaled, world, ColorConversionCodes.BGRA2BGR);
        Cv2.Resize(world, coarse, new Size(width / 4, 270), interpolation: InterpolationFlags.Area);
        int eggs = hits.Count(h => h.Kind == Egg);
        bool egg = WorldMatch(world, coarse, _worldEgg, _eggProbe, false, exclude, eggs);
        bool sp = WorldMatch(world, coarse, _worldSpecial, _specialProbe, true, exclude, hits.Count - eggs);
        return hits.Select(h => h with { InWorld = h.Kind == Special ? sp : egg }).ToArray();
    }

    public void Dispose()
    {
        _cnn?.Dispose();
        _egg?.Dispose();
        _special?.Dispose();
        _worldEgg?.Dispose();
        _worldSpecial?.Dispose();
        _eggProbe?.Dispose();
        _specialProbe?.Dispose();
    }
}
