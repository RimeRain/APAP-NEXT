using System;

namespace ApapNext.Core;

public sealed record TemplateImage(string Id, int Width, int Height, byte[] BgraPixels);

public sealed record TemplateMatchResult(bool Found, double Score, PixelPoint Center, PixelRect Bounds);

public static class TemplateMatcher
{
    public static TemplateMatchResult FindBestMatch(
        FramePacket frame,
        TemplateImage template,
        PixelRect? searchRoi = null,
        double threshold = 0.85,
        int coarseStep = 2,
        int pixelStep = 2)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || template.Width <= 0 || template.Height <= 0)
            return new TemplateMatchResult(false, 0.0, new PixelPoint(0, 0), new PixelRect(0, 0, 0, 0));

        var roi = searchRoi ?? new PixelRect(0, 0, frame.Width, frame.Height);
        var x0 = Math.Clamp(roi.X, 0, frame.Width);
        var y0 = Math.Clamp(roi.Y, 0, frame.Height);
        var maxX = Math.Clamp(roi.X + roi.Width, x0, frame.Width) - template.Width;
        var maxY = Math.Clamp(roi.Y + roi.Height, y0, frame.Height) - template.Height;
        if (maxX < x0 || maxY < y0)
            return new TemplateMatchResult(false, 0.0, new PixelPoint(0, 0), new PixelRect(0, 0, 0, 0));

        var step = Math.Max(1, coarseStep);
        var pStep = Math.Max(1, pixelStep);
        var bestScore = -1.0;
        var bestX = x0;
        var bestY = y0;

        for (var y = y0; y <= maxY; y += step)
        {
            for (var x = x0; x <= maxX; x += step)
            {
                var score = ScoreAt(frame, template, x, y, pStep);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestX = x;
                    bestY = y;
                }
            }
        }

        // Local 1px refinement around coarse peak
        var rx0 = Math.Max(x0, bestX - step);
        var rx1 = Math.Min(maxX, bestX + step);
        var ry0 = Math.Max(y0, bestY - step);
        var ry1 = Math.Min(maxY, bestY + step);
        bestScore = -1.0;

        for (var y = ry0; y <= ry1; y++)
        {
            for (var x = rx0; x <= rx1; x++)
            {
                var score = ScoreAt(frame, template, x, y, 1);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestX = x;
                    bestY = y;
                }
            }
        }

        var bounds = new PixelRect(bestX, bestY, template.Width, template.Height);
        var center = new PixelPoint(bestX + template.Width / 2, bestY + template.Height / 2);
        return new TemplateMatchResult(bestScore >= threshold, Math.Max(0.0, bestScore), center, bounds);
    }

    private static double ScoreAt(FramePacket frame, TemplateImage tpl, int originX, int originY, int pixelStep)
    {
        var fBuf = frame.BgraBuffer;
        var tBuf = tpl.BgraPixels;
        var fStride = frame.Width * 4;
        var tStride = tpl.Width * 4;

        long diffSum = 0;
        long channels = 0;

        for (var ty = 0; ty < tpl.Height; ty += pixelStep)
        {
            var fRow = (originY + ty) * fStride;
            var tRow = ty * tStride;
            for (var tx = 0; tx < tpl.Width; tx += pixelStep)
            {
                var fIdx = fRow + (originX + tx) * 4;
                var tIdx = tRow + tx * 4;
                if (fIdx + 2 >= fBuf.Length || tIdx + 2 >= tBuf.Length)
                    continue;
                diffSum += Math.Abs(fBuf[fIdx] - tBuf[tIdx])
                         + Math.Abs(fBuf[fIdx + 1] - tBuf[tIdx + 1])
                         + Math.Abs(fBuf[fIdx + 2] - tBuf[tIdx + 2]);
                channels += 3;
            }
        }

        return channels == 0 ? 0.0 : 1.0 - diffSum / (channels * 255.0);
    }
}
