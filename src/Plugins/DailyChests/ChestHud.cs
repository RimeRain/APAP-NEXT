using OpenCvSharp;

namespace Apap.Plugins.DailyChests;

internal sealed class ChestHud(ChestVisionOptions options) : IDisposable
{
    private readonly Mat _scaled = new(), _kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
    private readonly Dictionary<string, Mat> _templates = [];
    private readonly Dictionary<int, byte[][]> _digits = [];

    public void Load()
    {
        foreach (var name in new[] { "prompt", "currency", "essence0", "essence1", "mount0", "mount1" })
            _templates[name] = LoadImage(name);
        foreach (int t in options.StrokeThresholds)
        {
            var bank = new byte[10][];
            for (int i = 0; i < bank.Length; i++)
            {
                using var image = LoadImage($"{t}-{i}");
                if (image.Size() != new Size(16, 24)) throw new InvalidDataException("dailyChests.invalidGlyph");
                bank[i] = image.AsSpan<byte>().ToArray();
            }
            _digits.Add(t, bank);
        }
    }

    private Mat LoadImage(string name)
    {
        var path = Path.Combine(options.TemplateDirectory, name + ".png");
        var mat = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Grayscale);
        if (!mat.Empty()) return mat;
        mat.Dispose();
        throw new InvalidDataException("dailyChests.invalidTemplate");
    }

    public void Dispose()
    {
        foreach (var mat in _templates.Values) mat.Dispose();
        _scaled.Dispose();
        _kernel.Dispose();
    }

    private (double Score, Point At) Match(Mat area, string name)
    {
        using var scores = new Mat();
        Cv2.MatchTemplate(area, _templates[name], scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point at);
        return (peak, at);
    }

    private void Ink(Mat dst, Rect region, int channel, bool erode)
    {
        using var area = new Mat(_scaled, region);
        using var temp = new Mat();
        Cv2.ExtractChannel(area, dst, channel);
        Cv2.ExtractChannel(area, temp, 2);
        Cv2.Subtract(dst, temp, dst);
        if (!erode) return;
        Cv2.Erode(dst, temp, _kernel);
        Cv2.Subtract(dst, temp, dst);
    }

    private bool? Mounted(int pad)
    {
        var pixels = _scaled.AsSpan<Vec3b>();
        int n = 0, w = _scaled.Width;
        double sum = 0, squares = 0;
        for (int y = 0; y < 1035; y += 24)
        for (int x = 0; x < 1920; x += 24)
        {
            var p = pixels[y * w + Math.Clamp(x - pad, 0, w - 1)];
            sum += p.Item0 + p.Item1 + p.Item2;
            squares += p.Item0 * p.Item0 + p.Item1 * p.Item1 + p.Item2 * p.Item2;
            n += 3;
        }
        if (squares / n - Math.Pow(sum / n, 2) < 36) return null;
        using var layer = new Mat();
        Ink(layer, new(1050 - pad, 722, 100, 148), 1, false);
        var a = Match(layer, "mount0");
        var b = Match(layer, "mount1");
        if (Math.Min(a.Score, b.Score) >= options.MountOn && Math.Abs(a.At.X - b.At.X) <= 5 &&
            b.At.Y - a.At.Y is >= 32 and <= 62) return true;
        return Math.Max(a.Score, b.Score) < options.MountOff ? false : null;
    }

    // Centre-anchored ROIs are shifted into the unpadded image. Left HUD uses no offset.
    public (bool? Mount, bool Prompt, bool Currency, int? Amount, bool Essence) Read(Mat bgr)
    {
        int width = (int)Math.Round(bgr.Width * 1035.0 / bgr.Height);
        int pad = (int)Math.Floor((1920 - width) / 2.0);
        if (width < 1650 || width > 3840) return (null, false, false, null, false);
        Cv2.Resize(bgr, _scaled, new Size(width, 1035), 0, 0,
            bgr.Height > 1035 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        using var area = new Mat(_scaled, new Rect(1120 - pad, 514, 130, 62));
        using var ink = new Mat();
        Cv2.CvtColor(area, ink, ColorConversionCodes.BGR2GRAY);
        bool prompt = Math.Round(Match(ink, "prompt").Score, 5) >= options.PromptScore;
        Ink(ink, new(54, 560, 185, 241), 0, true);
        var (score, at) = Match(ink, "currency");
        bool currency = Math.Round(score, 4) >= options.CurrencyScore;
        int? amount = currency && bgr.Height >= options.MinDigitHeight
            ? ReadAmount(bgr, at.X + 54, at.Y + 560) : null;
        Ink(ink, new(65, 562, 222, 238), 1, true);
        double essence = Math.Max(Match(ink, "essence0").Score, Match(ink, "essence1").Score);
        return (Mounted(pad), prompt, currency, amount, Math.Round(Math.Round(essence, 5), 4) >= options.EssenceScore);
    }

    private int? ReadAmount(Mat bgr, int x, int y)
    {
        double scale = 2070.0 / bgr.Height;
        int Project(int v) => (int)Math.Round(v / scale);
        int left = 2 * x + 76, top = 2 * y - 1;
        var roi = Rect.FromLTRB(Project(left), Project(top), Project(left + 180), Project(top + 45));
        int width = bgr.Width;
        using var mask = new Mat(roi.Size, MatType.CV_8UC1);
        var source = bgr.AsSpan<Vec3b>();
        var binary = mask.AsSpan<byte>();
        int? agreed = null;
        foreach (var (threshold, bank) in _digits)
        {
            for (int j = 0; j < roi.Height; j++)
            {
                var row = source.Slice((j + roi.Y) * width + roi.X, roi.Width);
                for (int i = 0; i < row.Length; i++)
                {
                    var p = row[i];
                    binary[j * roi.Width + i] = (byte)(p.Item0 >= 180 && p.Item1 > 90 &&
                        p.Item0 - p.Item2 >= threshold ? 255 : 0);
                }
            }
            if (Recognize(mask, bank) is not { } amount) continue;
            if (agreed.HasValue && agreed != amount) return null;
            agreed = amount;
        }
        return agreed;
    }

    private int? Recognize(Mat mask, byte[][] bank)
    {
        int w = mask.Width, h = mask.Height;
        var data = mask.AsSpan<byte>();
        var segments = new List<(Rect Box, int Count)>();
        int start = 0, top = h, bottom = 0, count = 0;
        for (int x = 0; x <= w; x++)
        {
            int before = count;
            for (int y = 0; x < w && y < h; y++)
            {
                if (data[y * w + x] == 0) continue;
                if (count++ == 0) start = x;
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
            if (count == 0 || before != count) continue;
            segments.Add((Rect.FromLTRB(start, top, x, bottom + 1), count));
            top = h;
            bottom = count = 0;
        }
        int first = segments.FindIndex(s => s.Count >= 4);
        if (first >= 0 && segments[first].Box.Right <= Math.Round(30 * w / 180.0) &&
            segments.FindIndex(first + 1, s => s.Count >= 4) >= 0)
            segments.RemoveRange(0, first + 1);
        if (segments.Count is 0 or > 6) return null;
        int value = 0;
        using var glyph = new Mat();
        foreach (var (box, pixels) in segments)
        {
            if (pixels < 4) return null;
            using var sub = new Mat(mask, box);
            Cv2.Resize(sub, glyph, new Size(16, 24), 0, 0, InterpolationFlags.Nearest);
            var test = glyph.AsSpan<byte>();
            double best = 0, runner = 0;
            int digit = 0;
            for (int d = 0; d < bank.Length; d++)
            {
                int intersection = 0, union = 0;
                for (int k = 0; k < test.Length; k++)
                {
                    if ((test[k] & bank[d][k]) != 0) intersection++;
                    if ((test[k] | bank[d][k]) != 0) union++;
                }
                double score = intersection / (double)union;
                if (score > best) (best, runner, digit) = (score, best, d);
                else runner = Math.Max(runner, score);
            }
            if (best < options.DigitIou || best - runner < options.DigitMargin) return null;
            value = value * 10 + digit;
            if (segments.Count > 1 && value == 0) return null;
        }
        return value;
    }
}
