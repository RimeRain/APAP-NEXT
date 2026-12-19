using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>
/// Something to fight, in 1080p reference pixels. A nameplate reports its template scale and match
/// score; an enemy health bar has scale 1 and score 1. Width is the plate or bar width.
/// </summary>
internal readonly record struct Target(double CenterX, double CenterY, double Score, double Scale, int Width);

/// <summary>The "Lv" prefix of a mob nameplate: six grey scales, at most four peaks per scale.</summary>
internal static class Nameplates
{
    public const double MatchThreshold = 0.62, MinPeakBrightness = 165, MinPatchStdDev = 26;
    private static readonly Rect Zone = new(250, 35, 1360, 695);

    public static Target[] Detect(Mat frame, FarmTemplates templates)
    {
        if (templates.Nameplates.Length == 0 || frame.Cols < Zone.Right || frame.Rows < Zone.Bottom) return [];
        using var area = frame.SubMat(Zone.Top, Zone.Bottom, Zone.Left, Zone.Right);
        using var gray = new Mat();
        Cv2.CvtColor(area, gray, ColorConversionCodes.BGR2GRAY);
        var hits = new List<Target>();
        foreach (var (pattern, scale) in templates.Nameplates)
        {
            int patternWidth = pattern.Width, patternHeight = pattern.Height;
            if (patternWidth >= gray.Cols || patternHeight >= gray.Rows) continue;
            using var scores = new Mat();
            Cv2.MatchTemplate(gray, pattern, scores, TemplateMatchModes.CCoeffNormed);
            using var work = scores.Clone();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                Cv2.MinMaxLoc(work, out _, out double peak, out _, out Point at);
                if (double.IsNaN(peak) || peak < MatchThreshold) break;
                using var patch = gray.SubMat(at.Y, at.Y + patternHeight, at.X, at.X + patternWidth);
                Cv2.MinMaxLoc(patch, out _, out double brightness, out _, out _);
                Cv2.MeanStdDev(patch, out _, out Scalar deviation);
                if (brightness >= MinPeakBrightness && deviation.Val0 >= MinPatchStdDev)
                {
                    int width = (int)Math.Round(patternWidth * 2.6), height = (int)Math.Round(patternHeight * 1.4);
                    hits.Add(new(Zone.Left + at.X + width / 2, Zone.Top + at.Y + height / 2, peak, scale, width));
                }
                Cv2.Circle(work, at, Math.Max(patternWidth, patternHeight), Scalar.All(0.0), -1);
            }
        }
        // The best-scoring plate of a cluster wins. What remains is listed from the screen centre outwards.
        var kept = new List<Target>();
        foreach (var hit in hits.OrderByDescending(hit => hit.Score))
            if (!kept.Any(other => Math.Abs(other.CenterX - hit.CenterX) < 60 && Math.Abs(other.CenterY - hit.CenterY) < 40))
                kept.Add(hit);
        return [.. kept.OrderBy(hit => Math.Abs(hit.CenterX - 960))];
    }
}

/// <summary>The combo counter beside the centre of the screen: the sign that the party is fighting.</summary>
internal static class ComboLabel
{
    public const double Score = 0.62, EdgeScore = 0.45, InkScore = 0.42;

    /// <summary>One where the label shows its golden-white glyphs (H 10..36, S 50..210, V 195..255), else zero.</summary>
    public static unsafe Mat Ink(Mat colour)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(colour, hsv, ColorConversionCodes.BGR2HSV);
        var ink = new Mat(hsv.Size(), MatType.CV_32FC1, Scalar.All(0));
        int height = hsv.Height, width = hsv.Width;
        for (int y = 0; y < height; y++)
        {
            var row = (Vec3b*)hsv.Ptr(y);
            var target = (float*)ink.Ptr(y);
            for (int x = 0; x < width; x++, row++, target++)
                if (row->Item0 is >= 10 and <= 36 && row->Item1 is >= 50 and <= 210 && row->Item2 >= 195) *target = 1;
        }
        return ink;
    }

    /// <summary>Sobel gradient magnitude of the grey image. It keeps the outlines of the digits.</summary>
    public static Mat Edges(Mat colour)
    {
        using var gray = new Mat();
        Cv2.CvtColor(colour, gray, ColorConversionCodes.BGR2GRAY);
        using var horizontal = new Mat();
        using var vertical = new Mat();
        Cv2.Sobel(gray, horizontal, MatType.CV_32F, 1, 0, 3);
        Cv2.Sobel(gray, vertical, MatType.CV_32F, 0, 1, 3);
        var edges = new Mat();
        Cv2.Magnitude(horizontal, vertical, edges);
        return edges;
    }

    public static bool Visible(Mat frame, FarmTemplates templates)
    {
        if (templates.ComboEdge is not { } edges || templates.ComboInk is not { } ink) return false;
        if (frame.Cols < 640 || frame.Rows < 360) return false;
        // The counter sits in a band left of the centre, just below the top third of the screen.
        using var band = frame.SubMat((int)(frame.Rows * .28), (int)(frame.Rows * .40),
            (int)(frame.Cols * .19), (int)(frame.Cols * .33));
        if (band.Rows <= edges.Height + 2 || band.Cols <= edges.Width + 2) return false;
        using var bandEdges = Edges(band);
        using var bandInk = Ink(band);
        using var edgeScores = new Mat();
        using var inkScores = new Mat();
        Cv2.MatchTemplate(bandEdges, edges, edgeScores, TemplateMatchModes.CCoeffNormed);
        Cv2.MatchTemplate(bandInk, ink, inkScores, TemplateMatchModes.CCoeffNormed);
        using var combined = new Mat();
        Cv2.AddWeighted(edgeScores, 0.55, inkScores, 0.45, 0, combined);
        Cv2.MinMaxLoc(combined, out _, out double peak, out _, out Point at);
        return peak >= Score && edgeScores.Get<float>(at.Y, at.X) >= EdgeScore && inkScores.Get<float>(at.Y, at.X) >= InkScore;
    }
}

/// <summary>
/// Health bars above mobs: pink fading to red, 3..22 px high. A short remainder only counts next to
/// its dark empty trough, which keeps flowers and lock-on stars out.
/// </summary>
internal static class EnemyBars
{
    public static Target[] Detect(Mat frame)
    {
        int width = frame.Cols, height = frame.Rows;
        if (width < 640 || height < 360) return [];
        // The bottom strip only holds the party's own HUD.
        using var area = frame.SubMat(0, (int)Math.Round(height * 0.88), 0, width);
        Cv2.Split(area, out Mat[] channel);
        try
        {
            using var redMinusGreen = new Mat();
            Cv2.Subtract(channel[2], channel[1], redMinusGreen, null, MatType.CV_16S);
            using var colourSpread = new Mat();
            Cv2.Absdiff(channel[0], channel[1], colourSpread);
            using var bar = new Mat();
            using var limit = new Mat();
            Cv2.InRange(redMinusGreen, Scalar.All(52), Scalar.All(short.MaxValue), bar);
            Cv2.InRange(channel[2], Scalar.All(182), Scalar.All(255), limit);
            Cv2.BitwiseAnd(bar, limit, bar);
            Cv2.InRange(colourSpread, Scalar.All(0), Scalar.All(24), limit);
            Cv2.BitwiseAnd(bar, limit, bar);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 1));
            Cv2.MorphologyEx(bar, bar, MorphTypes.Close, kernel);
            Cv2.FindContours(bar, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            var hits = new List<Target>();
            foreach (var contour in contours)
                if (Read(contour, area, channel[1], channel[2], redMinusGreen, width, height) is { } hit) hits.Add(hit);
            return [.. hits.OrderBy(hit => Math.Abs(hit.CenterX - width * 0.5)).ThenByDescending(hit => hit.Width)];
        }
        finally
        {
            foreach (Mat part in channel) part.Dispose();
        }
    }

    private static Target? Read(Point[] contour, Mat area, Mat green, Mat red, Mat redMinusGreen, int width, int height)
    {
        var box = Cv2.BoundingRect(contour);
        if (box.Height is < 3 or > 22 || box.Width < 5) return null;
        int trough = 0;
        if (box.Width < 24)
        {
            trough = Trough(area, box);
            if (trough < 24) return null;
        }
        double aspect = (double)box.Width / box.Height;
        double fill = Cv2.ContourArea(InputArray.Create(contour)) / (double)(box.Width * box.Height);
        if (box.Width >= 24 && (aspect < 2.8 || fill < 0.58)) return null;
        bool remainder = trough >= 24;
        // Pink on top, red at the bottom. A plain red shape fails this.
        int band = Math.Max(1, box.Height / 3);
        var top = new Rect(box.X, box.Y, box.Width, band);
        var bottom = new Rect(box.X, box.Bottom - band, box.Width, band);
        if (Mean(green, top) - Mean(green, bottom) < (remainder ? 20 : 30) || Mean(red, top) < (remainder ? 185 : 200))
            return null;
        // The bar is redder than the scene directly above or below it.
        double inside = Mean(redMinusGreen, box);
        var contrast = new List<double>(2);
        if (box.Y >= 3) contrast.Add(inside - Mean(redMinusGreen, new Rect(box.X, box.Y - 3, box.Width, 2)));
        if (box.Bottom + 3 <= area.Rows) contrast.Add(inside - Mean(redMinusGreen, new Rect(box.X, box.Bottom + 1, box.Width, 2)));
        if (contrast.Count > 0 && contrast.Max() < (remainder ? 20 : 26)) return null;

        // Bar height gives the full slot length: 10 px bars fill 236 px slots, 5 px bars 127 px ones.
        bool boss = box.X >= 0.28 * width && box.X <= 0.65 * width && box.Y >= 0.04 * height && box.Y <= 0.14 * height &&
            box.Width >= 0.18 * width && box.Height >= 12 && aspect >= 10 && fill >= 0.70;
        int estimated = (int)Math.Round(box.Height * (box.Height >= 8 ? 23.6 : 25.0)) - (box.Height >= 8 ? 8 : 2);
        int total = boss ? Math.Max(box.Width, (int)Math.Round(0.30 * width)) : Math.Max(box.Width, estimated);
        double centerX = box.X + total * 0.5, centerY = box.Y + box.Height * 0.5;
        return InHud(centerX, centerY, width, height) ? null : new(centerX, centerY, 1, 1, box.Width);
    }

    private static double Mean(Mat image, Rect area)
    {
        using var part = new Mat(image, area);
        return Cv2.Mean(part).Val0;
    }

    /// <summary>
    /// Length of the dark, unsaturated trough that starts right of a short bar, up to three bright
    /// columns apart. Zero when there is none or it is not darker than the scene around it.
    /// </summary>
    private static unsafe int Trough(Mat area, Rect box)
    {
        int start = box.Right + 1, end = Math.Min(area.Cols, start + 72);
        int top = box.Y, bottom = Math.Min(area.Rows, box.Y + Math.Max(3, Math.Min(14, box.Height)));
        if (end - start < 32 || bottom - top < 3) return 0;
        byte* data = area.DataPointer;
        long stride = area.Step();
        int High(int x, int y)
        {
            byte* p = data + y * stride + x * 3;
            return Math.Max(p[0], Math.Max(p[1], p[2]));
        }
        int Low(int x, int y)
        {
            byte* p = data + y * stride + x * 3;
            return Math.Min(p[0], Math.Min(p[1], p[2]));
        }
        int run = 0, gaps = 0;
        for (int x = start; x < end; x++)
        {
            int dark = 0;
            for (int y = top; y < bottom; y++)
                if (High(x, y) <= 132 && High(x, y) - Low(x, y) <= 40) dark++;
            if (dark / (double)(bottom - top) >= 0.58)
            {
                run++;
                gaps = 0;
            }
            else if (++gaps > 3) break;
        }
        if (run < 24) return 0;
        double Brightness(int from, int until)
        {
            double sum = 0;
            for (int y = from; y < until; y++)
                for (int x = start; x < start + run; x++) sum += High(x, y);
            return sum / ((until - from) * run);
        }
        double value = Brightness(top, bottom);
        double above = top >= 4 ? Brightness(Math.Max(0, top - 4), Math.Max(1, top - 1)) : value;
        double below = bottom + 4 <= area.Rows ? Brightness(Math.Min(area.Rows - 1, bottom + 1), Math.Min(area.Rows, bottom + 4)) : value;
        return Math.Max(above - value, below - value) < 15 ? 0 : run;
    }

    /// <summary>The fixed HUD around the view: minimap, quest list, top buttons, party, chat, own bar, skills.</summary>
    private static bool InHud(double x, double y, int width, int height) =>
        x < width * 0.145 && y < height * 0.235 ||
        x <= width * (90.0 / 1920) && height * (220.0 / 1080) <= y && y <= height * (380.0 / 1080) ||
        x > width * 0.650 && y < height * 0.110 ||
        x > width * 0.860 && y < height * 0.480 ||
        x < width * 0.220 && y > height * 0.840 ||
        width * 0.250 < x && x < width * 0.750 && y > height * 0.875 ||
        x > width * 0.780 && y > height * 0.800;
}
