using System;

namespace ApapNext.Core;

public static class FrameMetrics
{
    public static double ComputeMeanAbsDiff(FramePacket a, FramePacket b, PixelRect? roi = null, int strideStep = 4)
    {
        if (a.Width != b.Width || a.Height != b.Height || a.Width <= 0 || a.Height <= 0)
            return 1.0;

        var rect = roi ?? new PixelRect(0, 0, a.Width, a.Height);
        var x0 = Math.Clamp(rect.X, 0, a.Width);
        var y0 = Math.Clamp(rect.Y, 0, a.Height);
        var x1 = Math.Clamp(rect.X + rect.Width, x0, a.Width);
        var y1 = Math.Clamp(rect.Y + rect.Height, y0, a.Height);
        var step = Math.Max(1, strideStep);

        long sum = 0;
        long samples = 0;
        var rowBytes = a.Width * 4;
        var bufA = a.BgraBuffer;
        var bufB = b.BgraBuffer;

        for (var y = y0; y < y1; y += step)
        {
            var rowOffset = y * rowBytes;
            for (var x = x0; x < x1; x += step)
            {
                var idx = rowOffset + x * 4;
                if (idx + 2 >= bufA.Length || idx + 2 >= bufB.Length)
                    continue;
                sum += Math.Abs(bufA[idx] - bufB[idx])
                     + Math.Abs(bufA[idx + 1] - bufB[idx + 1])
                     + Math.Abs(bufA[idx + 2] - bufB[idx + 2]);
                samples += 3;
            }
        }

        return samples == 0 ? 0.0 : sum / (samples * 255.0);
    }

    public static double ComputeColorRatio(
        FramePacket frame,
        PixelRect roi,
        Func<byte, byte, byte, bool> bgrPredicate,
        int strideStep = 2)
    {
        if (frame.Width <= 0 || frame.Height <= 0)
            return 0.0;

        var x0 = Math.Clamp(roi.X, 0, frame.Width);
        var y0 = Math.Clamp(roi.Y, 0, frame.Height);
        var x1 = Math.Clamp(roi.X + roi.Width, x0, frame.Width);
        var y1 = Math.Clamp(roi.Y + roi.Height, y0, frame.Height);
        var step = Math.Max(1, strideStep);

        long matched = 0;
        long total = 0;
        var rowBytes = frame.Width * 4;
        var buf = frame.BgraBuffer;

        for (var y = y0; y < y1; y += step)
        {
            var rowOffset = y * rowBytes;
            for (var x = x0; x < x1; x += step)
            {
                var idx = rowOffset + x * 4;
                if (idx + 2 >= buf.Length)
                    continue;
                total++;
                if (bgrPredicate(buf[idx], buf[idx + 1], buf[idx + 2]))
                    matched++;
            }
        }

        return total == 0 ? 0.0 : (double)matched / total;
    }
}

public sealed class FrameStabilityGate
{
    private readonly double _stableThreshold;
    private readonly int _requiredStableFrames;
    private readonly int _freezeFrameLimit;
    private FramePacket? _previous;

    public int ConsecutiveStableFrames { get; private set; }
    public bool IsStable => ConsecutiveStableFrames >= _requiredStableFrames;
    public bool IsFrozen => ConsecutiveStableFrames >= _freezeFrameLimit;

    public FrameStabilityGate(double stableThreshold = 0.015, int requiredStableFrames = 2, int freezeFrameLimit = 30)
    {
        _stableThreshold = stableThreshold;
        _requiredStableFrames = Math.Max(1, requiredStableFrames);
        _freezeFrameLimit = Math.Max(_requiredStableFrames + 1, freezeFrameLimit);
    }

    public double Observe(FramePacket current, PixelRect? roi = null)
    {
        if (_previous is null)
        {
            _previous = current;
            ConsecutiveStableFrames = 0;
            return 1.0;
        }

        var diff = FrameMetrics.ComputeMeanAbsDiff(_previous, current, roi);
        _previous = current;

        if (diff <= _stableThreshold)
            ConsecutiveStableFrames++;
        else
            ConsecutiveStableFrames = 0;

        return diff;
    }

    public void Reset()
    {
        _previous = null;
        ConsecutiveStableFrames = 0;
    }
}
