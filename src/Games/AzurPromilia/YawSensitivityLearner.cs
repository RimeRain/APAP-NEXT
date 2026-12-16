using System;
using System.Collections.Generic;

namespace ApapNext.Games.AzurPromilia;

/// <summary>
/// Online self-calibrating mouse yaw sensitivity estimator (pixels per degree).
/// Learns the user's true mouse DPI / in-game camera sensitivity from live minimap arrow
/// heading deltas while W is held, converging within ~5 seconds of turning.
/// </summary>
public sealed class YawSensitivityLearner
{
    public const double MinPixelsPerDegree = 3.0;
    public const double MaxPixelsPerDegree = 80.0;
    public const double DefaultPriorPixelsPerDegree = 12.0;

    private readonly List<double> _samples = new(8);
    private double? _anchorHeadingRad;
    private long _anchorTimeMs;
    private int _cumMouseDx;
    private double? _latestHeadingRad;
    private long _latestHeadingMs;

    public YawSensitivityLearner(double initialPixelsPerDegree = 0.0, bool preCalibrated = false)
    {
        if (initialPixelsPerDegree >= MinPixelsPerDegree && initialPixelsPerDegree <= MaxPixelsPerDegree)
        {
            PixelsPerDegree = initialPixelsPerDegree;
            IsCalibrated = preCalibrated;
        }
        else
        {
            PixelsPerDegree = DefaultPriorPixelsPerDegree;
            IsCalibrated = false;
        }
    }

    public double PixelsPerDegree { get; private set; }
    public bool IsCalibrated { get; private set; }
    public int SampleCount => _samples.Count;

    public void ResetAnchor()
    {
        _anchorHeadingRad = _latestHeadingRad;
        _anchorTimeMs = _latestHeadingMs;
        _cumMouseDx = 0;
    }

    public void RecordMouseDx(int mouseDx, long nowMs)
    {
        if (mouseDx == 0) return;

        if (!_anchorHeadingRad.HasValue)
        {
            if (!_latestHeadingRad.HasValue || nowMs - _latestHeadingMs > 1500)
                return;
            _anchorHeadingRad = _latestHeadingRad;
            _anchorTimeMs = _latestHeadingMs;
            _cumMouseDx = 0;
        }
        else if (nowMs - _anchorTimeMs > 3000 && Math.Abs(_cumMouseDx) < 30)
        {
            if (_latestHeadingRad.HasValue && nowMs - _latestHeadingMs <= 1500)
            {
                _anchorHeadingRad = _latestHeadingRad;
                _anchorTimeMs = _latestHeadingMs;
                _cumMouseDx = 0;
            }
        }

        _cumMouseDx += mouseDx;
    }

    public bool ObserveHeading(double headingRad, long nowMs)
    {
        var wrapped = MinimapSteering.WrapAngle(headingRad);
        _latestHeadingRad = wrapped;
        _latestHeadingMs = nowMs;

        if (!_anchorHeadingRad.HasValue || _cumMouseDx == 0)
        {
            _anchorHeadingRad = wrapped;
            _anchorTimeMs = nowMs;
            _cumMouseDx = 0;
            return false;
        }

        var elapsedMs = nowMs - _anchorTimeMs;
        if (elapsedMs < 300)
            return false;

        if (elapsedMs > 4000)
        {
            _anchorHeadingRad = wrapped;
            _anchorTimeMs = nowMs;
            _cumMouseDx = 0;
            return false;
        }

        if (Math.Abs(_cumMouseDx) < 30)
            return false;

        var actualDeltaDeg = MinimapSteering.WrapAngle(wrapped - _anchorHeadingRad.Value) * (180.0 / Math.PI);
        if (Math.Abs(actualDeltaDeg) < 8.0)
            return false;

        // Positive mouseDx turns clockwise (decreasing headingRad), so actualDeltaDeg * (-cumMouseDx) must be > 0.
        if (actualDeltaDeg * (-_cumMouseDx) <= 0.0)
        {
            _anchorHeadingRad = wrapped;
            _anchorTimeMs = nowMs;
            _cumMouseDx = 0;
            return false;
        }

        var measuredPpd = Math.Abs(_cumMouseDx / actualDeltaDeg);
        if (measuredPpd < MinPixelsPerDegree || measuredPpd > MaxPixelsPerDegree)
        {
            _anchorHeadingRad = wrapped;
            _anchorTimeMs = nowMs;
            _cumMouseDx = 0;
            return false;
        }

        if (IsCalibrated)
        {
            var ratio = measuredPpd / PixelsPerDegree;
            if (ratio < 0.45 || ratio > 2.2)
            {
                _anchorHeadingRad = wrapped;
                _anchorTimeMs = nowMs;
                _cumMouseDx = 0;
                return false;
            }
        }

        if (_samples.Count >= 8)
            _samples.RemoveAt(0);
        _samples.Add(measuredPpd);

        var targetPpd = ComputeRobustMedian();
        if (_samples.Count == 1)
        {
            PixelsPerDegree = Math.Clamp(
                PixelsPerDegree + 0.75 * (targetPpd - PixelsPerDegree),
                MinPixelsPerDegree,
                MaxPixelsPerDegree);
        }
        else if (_samples.Count == 2)
        {
            PixelsPerDegree = Math.Clamp(
                PixelsPerDegree + 0.65 * (targetPpd - PixelsPerDegree),
                MinPixelsPerDegree,
                MaxPixelsPerDegree);
            IsCalibrated = true;
        }
        else
        {
            IsCalibrated = true;
            var blended = PixelsPerDegree + 0.35 * (targetPpd - PixelsPerDegree);
            PixelsPerDegree = Math.Clamp(
                blended,
                Math.Max(MinPixelsPerDegree, PixelsPerDegree * 0.80),
                Math.Min(MaxPixelsPerDegree, PixelsPerDegree * 1.20));
        }

        _anchorHeadingRad = wrapped;
        _anchorTimeMs = nowMs;
        _cumMouseDx = 0;
        return true;
    }

    private double ComputeRobustMedian()
    {
        var sorted = new List<double>(_samples);
        sorted.Sort();
        var rawMedian = sorted[sorted.Count / 2];
        if (sorted.Count < 3)
            return rawMedian;

        var inliers = new List<double>(sorted.Count);
        foreach (var v in sorted)
        {
            if (Math.Abs(v - rawMedian) <= 0.25 * rawMedian)
                inliers.Add(v);
        }
        if (inliers.Count == 0)
            return rawMedian;

        return inliers[inliers.Count / 2];
    }
}
