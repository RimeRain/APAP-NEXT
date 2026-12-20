using OpenCvSharp;

namespace Apap.Plugins.DailyChests;

// Same gradient and edge tests at native resolution (level masking) and 1080p (combat).
internal sealed class ChestHealthBars : IDisposable
{
    private readonly Mat _mask = new(), _kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 1));

    public void Dispose()
    {
        _mask.Dispose();
        _kernel.Dispose();
    }

    public ChestDetectionBox[] Detect(Mat image)
    {
        int w = image.Width, h = image.Height, rows = (int)Math.Round(h * .88);
        var source = image.AsSpan<Vec3b>();
        _mask.Create(rows, w, MatType.CV_8UC1);
        var mask = _mask.AsSpan<byte>();
        for (int i = 0; i < mask.Length; i++)
        {
            var p = source[i];
            mask[i] = (byte)(p.Item2 >= 182 && p.Item2 - p.Item1 >= 52 && Math.Abs(p.Item0 - p.Item1) <= 24 ? 255 : 0);
        }
        Cv2.MorphologyEx(_mask, _mask, MorphTypes.Close, _kernel);
        Cv2.FindContours(_mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var hits = new List<ChestDetectionBox>();
        foreach (var contour in contours)
        {
            var box = Cv2.BoundingRect(contour);
            int bw = box.Width, bh = box.Height;
            if (bh is < 3 or > 22 || bw < 6) continue;
            double aspect = (double)bw / bh, fill = Cv2.ContourArea(contour) / (bw * bh);
            if (fill < .58 || aspect < (bw < 24 ? .55 : 2.8) || !Gradient(source, w, rows, box)) continue;
            double hudWidth = h * 16.0 / 9, offset = (w - hudWidth) / 2;
            bool boss = box.X - offset >= .28 * hudWidth && box.X - offset <= .65 * hudWidth &&
                box.Y >= .04 * h && box.Y <= .14 * h && bw >= (int)(.18 * hudWidth) && bh >= 12 && aspect >= 10 && fill >= .70;
            int estimate = boss ? (int)Math.Round(.30 * hudWidth) : bh >= 8 ? (int)Math.Round(23.6 * bh) - 8 : 25 * bh - 2;
            double length = Math.Max(bw, estimate);
            double x = box.X + length / 2, y = (box.Y + bh * .5) / h;
            double left = x / hudWidth, right = (x - 2 * offset) / hudWidth, center = (x - offset) / hudWidth;
            if (left < .145 && y < .235 || left <= 90.0 / 1920 && y >= 220.0 / 1080 && y <= 380.0 / 1080 ||
                right > .65 && y < .11 || right > .86 && y < .48 || left < .22 && y > .84 ||
                center is > .25 and < .75 && y > .875 || right > .78 && y > .8) continue;
            hits.Add(new(Math.Min(1, x / w), y, length / w, (double)bh / h, 1));
        }
        return [.. hits.OrderBy(b => Math.Abs(b.CenterX - .5)).ThenByDescending(b => b.Width)];
    }

    private static bool Gradient(ReadOnlySpan<Vec3b> image, int w, int rows, Rect r)
    {
        bool small = r.Width < 24;
        int band = r.Height / 3, n = r.Width * band;
        int red = 0, green = 0, bottom = 0;
        for (int j = 0; j < band; j++)
        for (int x = r.Left; x < r.Right; x++)
        {
            var p = image[(r.Top + j) * w + x];
            red += p.Item2;
            green += p.Item1;
            bottom += image[(r.Bottom - band + j) * w + x].Item1;
        }
        if (green - bottom < (small ? 42 : 45) * n || red < (small ? 195 : 200) * n || bottom > 108 * n) return false;
        Span<int> rg = stackalloc int[511], rb = stackalloc int[511];
        rg.Clear();
        rb.Clear();
        int deep = 0, sum = 0;
        for (int y = r.Top; y < r.Bottom; y++)
        for (int x = r.Left; x < r.Right; x++)
        {
            var p = image[y * w + x];
            int g = p.Item2 - p.Item1, b = p.Item2 - p.Item0;
            rg[g + 255]++;
            rb[b + 255]++;
            if (p.Item2 >= 175 && g >= 105 && b >= 95) deep++;
            sum += g;
        }
        int count = r.Width * r.Height;
        if (deep < .2 * count || Percentile90(rg, count) < 115 || Percentile90(rb, count) < 105) return false;
        double mean = (double)sum / count;
        double edge = double.NegativeInfinity;
        if (r.Top >= 3) edge = mean - Edge(image, w, r, r.Top - 3);
        if (r.Bottom + 3 <= rows) edge = Math.Max(edge, mean - Edge(image, w, r, r.Bottom + 1));
        return double.IsNegativeInfinity(edge) || edge >= (small ? 24 : 26);
    }

    private static double Edge(ReadOnlySpan<Vec3b> image, int w, Rect r, int start)
    {
        int sum = 0;
        for (int y = start; y < start + 2; y++)
        for (int x = r.Left; x < r.Right; x++)
        {
            var p = image[y * w + x];
            sum += p.Item2 - p.Item1;
        }
        return sum / (2.0 * r.Width);
    }

    private static double Percentile90(ReadOnlySpan<int> histogram, int count)
    {
        double rank = (count - 1) * .9;
        int lo = 0, cumulative = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            if (cumulative <= (int)rank) lo = i;
            cumulative += histogram[i];
            if (cumulative > Math.Ceiling(rank)) return lo - 255 + (i - lo) * (rank - (int)rank);
        }
        return 0;
    }
}
