using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>An open mount wheel. Slots count 1..8 clockwise from the top; -1 when none carries a flying mount.</summary>
internal readonly record struct Wheel(int Slot, int CentreX, int CentreY);

/// <summary>Reads the radial mount menu: its title at the top and the orange wing badge of each slot.</summary>
internal static class MountWheel
{
    private const double CentreX = 960, CentreY = 504, Radius = 238, BadgeOffsetX = 58, BadgeOffsetY = -46;
    private const double HeaderScore = 0.76, BadgeScore = 0.7;
    private static readonly Rect Title = new(690, 125, 280, 90);

    /// <summary>Null when the wheel is not shown.</summary>
    public static Wheel? Read(Mat frame, FarmTemplates templates)
    {
        if (templates.WheelHeader is not { } header || frame.Cols < Title.Right || frame.Rows < Title.Bottom) return null;
        using var band = frame.SubMat(Title.Top, Title.Bottom, Title.Left, Title.Right);
        using var gray = new Mat();
        Cv2.CvtColor(band, gray, ColorConversionCodes.BGR2GRAY);
        using var scores = new Mat();
        Cv2.MatchTemplate(gray, header, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double title, out _, out _);
        if (!double.IsFinite(title) || title < HeaderScore) return null;

        int bestSlot = -1, bestX = 0, bestY = 0;
        double best = -1;
        for (int slot = 1; slot <= 8; slot++)
        {
            double angle = (slot - 1) * 45 * Math.PI / 180;
            int centreX = (int)Math.Round(CentreX + Radius * Math.Sin(angle)), centreY = (int)Math.Round(CentreY - Radius * Math.Cos(angle));
            // A 68 px square around the badge, which sits up and right of the slot centre.
            int left = (int)Math.Round(centreX + BadgeOffsetX) - 34, top = (int)Math.Round(centreY + BadgeOffsetY) - 34;
            if (left < 0 || top < 0 || left + 68 > frame.Cols || top + 68 > frame.Rows) continue;
            using var badge = frame.SubMat(top, top + 68, left, left + 68);
            var mark = new Rect(17, 20, 34, 34);
            double matched = 0;
            if (templates.WheelBadge is { } pattern)
            {
                using var matches = new Mat();
                Cv2.MatchTemplate(badge, pattern, matches, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(matches, out _, out double peak, out _, out Point at);
                if (!double.IsFinite(peak) || peak < BadgeScore) continue;
                (matched, mark) = (peak, new Rect(at.X, at.Y, pattern.Width, pattern.Height));
            }
            using var patch = badge.SubMat(mark.Top, mark.Bottom, mark.Left, mark.Right);
            using var hsv = new Mat();
            Cv2.CvtColor(patch, hsv, ColorConversionCodes.BGR2HSV);
            using var orange = new Mat();
            using var green = new Mat();
            using var white = new Mat();
            Cv2.InRange(hsv, new Scalar(8, 100, 140), new Scalar(26, 255, 255), orange);
            Cv2.InRange(hsv, new Scalar(38, 80, 120), new Scalar(85, 255, 255), green);
            Cv2.InRange(hsv, new Scalar(0, 0, 195), new Scalar(180, 50, 255), white);
            int wings = Cv2.CountNonZero(orange);
            // A flying mount has a white badge with orange wings; a land mount shows green instead.
            if (Cv2.CountNonZero(white) < 30 || wings < 16 || Cv2.CountNonZero(green) > 12) continue;
            double score = templates.WheelBadge is null ? wings / 90.0 : matched * 0.65 + Math.Min(1, wings / 90.0) * 0.35;
            if (score <= best) continue;
            (best, bestSlot, bestX, bestY) = (score, slot, centreX, centreY);
        }
        return new(bestSlot, bestX, bestY);
    }
}
