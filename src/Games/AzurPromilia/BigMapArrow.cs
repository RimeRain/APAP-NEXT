using APAPNext.Core.Vision;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia;

public sealed record ArrowMatch(int X, int Y, double Score, double RunnerUp)
{
    public bool Unique => Score >= 0.78 && Score - RunnerUp >= 0.08;
}

public static class BigMapArrow
{
    public static ArrowMatch? Find(FrameSnapshot frame, byte[] maskPng)
    {
        var area = frame.Content;
        using var raw = Mat.FromPixelData(frame.Bgra.Length / frame.Stride, frame.Stride / 4,
            MatType.CV_8UC4, frame.Bgra.ToArray(), frame.Stride);
        using var image = new Mat(raw, new Rect(area.Left, area.Top, area.Width, area.Height));
        using var hsv = new Mat();
        using var yellow = new Mat();
        Cv2.CvtColor(image, hsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hsv, new Scalar(15, 130, 190), new Scalar(38, 255, 255), yellow);
        using var mask = Cv2.ImDecode(maskPng, ImreadModes.Grayscale);
        if (mask.Empty()) throw new InvalidDataException("无法读取箭头前景遮罩");
        var pivot = new Point2f((mask.Width - 1) / 2f, (mask.Height - 1) / 2f);
        var candidates = new List<(int X, int Y, double Score)>();
        Cv2.FindContours(yellow, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var regions = contours.Select(c => Cv2.BoundingRect(c)).Where(r => r.Width is >= 6 and <= 60 && r.Height is >= 6 and <= 60).ToArray();
        using var template = new Mat();
        using var scores = new Mat();
        foreach (var scale in new[] { 0.5, 0.625, 0.75, 0.875, 1.0, 1.125, 1.25, 1.5 })
        {
            var half = (int)Math.Ceiling(scale * Math.Sqrt(mask.Width * mask.Width + mask.Height * mask.Height) / 2);
            var side = half * 2 + 1;
            for (int angle = 0; angle < 360; angle += 10)
            {
                using var rotation = Cv2.GetRotationMatrix2D(pivot, angle, scale);
                rotation.Set(0, 2, rotation.At<double>(0, 2) + half - pivot.X);
                rotation.Set(1, 2, rotation.At<double>(1, 2) + half - pivot.Y);
                Cv2.WarpAffine(mask, template, rotation, new Size(side, side));
                foreach (var box in regions)
                {
                    var extent = Math.Max(box.Width, box.Height);
                    if (extent < half * 0.7 || extent > side) continue;
                    int x = box.X + box.Width / 2 - half - 6, y = box.Y + box.Height / 2 - half - 6;
                    if (x < 0 || y < 0 || x + side + 12 > area.Width || y + side + 12 > area.Height) continue;
                    using var search = new Mat(yellow, new Rect(x, y, side + 12, side + 12));
                    Cv2.MatchTemplate(search, template, scores, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(scores, out _, out var score, out _, out var peak);
                    if (score > 0) candidates.Add((x + half + peak.X, y + half + peak.Y, score));
                }
            }
        }
        if (candidates.Count == 0) return null;
        var best = candidates.MaxBy(c => c.Score);
        var second = candidates.Where(c => Math.Pow(c.X - best.X, 2) + Math.Pow(c.Y - best.Y, 2) > 144)
            .Select(c => c.Score).DefaultIfEmpty().Max();
        return new(best.X, best.Y, best.Score, second);
    }
}
