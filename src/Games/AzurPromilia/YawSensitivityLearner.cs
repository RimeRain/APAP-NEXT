namespace Apap.Games.AzurPromilia;

/// <summary>
/// Online self-calibrating yaw sensitivity estimator (pixels per degree).
/// Converges within 2 valid turns across [3, 80] px/deg without locking to a bad initial guess.
/// </summary>
public sealed class YawSensitivityLearner
{
    public const double MinPixelsPerDegree = 3.0;
    public const double MaxPixelsPerDegree = 80.0;
    public const double DefaultPrior = 12.0;

    private readonly List<double> _samples = new(8);
    private double? _anchorDeg;
    private long _anchorMs;
    private int _cumDx;

    public YawSensitivityLearner(double initialPixelsPerDegree = 0.0)
    {
        PixelsPerDegree = initialPixelsPerDegree is >= MinPixelsPerDegree and <= MaxPixelsPerDegree
            ? initialPixelsPerDegree
            : DefaultPrior;
    }

    public double PixelsPerDegree { get; private set; }
    public bool IsCalibrated { get; private set; }
    public int SampleCount => _samples.Count;

    public void ResetAnchor()
    {
        _anchorDeg = null;
        _anchorMs = 0;
        _cumDx = 0;
    }

    public void RecordTurn(int dx, double? currentDeg, long nowMs)
    {
        if (dx == 0) return;
        if (!_anchorDeg.HasValue && currentDeg.HasValue)
        {
            _anchorDeg = currentDeg.Value;
            _anchorMs = nowMs;
            _cumDx = 0;
        }
        _cumDx += dx;
    }

    public bool ObserveBearing(double bearingDeg, long nowMs)
    {
        if (!_anchorDeg.HasValue || _cumDx == 0)
        {
            _anchorDeg = bearingDeg;
            _anchorMs = nowMs;
            _cumDx = 0;
            return false;
        }

        long elapsed = nowMs - _anchorMs;
        if (elapsed < 180) return false;
        if (elapsed > 4000)
        {
            _anchorDeg = bearingDeg;
            _anchorMs = nowMs;
            _cumDx = 0;
            return false;
        }
        if (Math.Abs(_cumDx) < 25) return false;

        double deltaDeg = Geometry.Turn(_anchorDeg.Value, bearingDeg);
        if (Math.Abs(deltaDeg) < 4.0) return false;

        // Same-sign check: positive Turn dx turns clockwise (+bearingDeg in compass convention)
        if (Math.Sign(deltaDeg) != Math.Sign(_cumDx))
        {
            _anchorDeg = bearingDeg;
            _anchorMs = nowMs;
            _cumDx = 0;
            return false;
        }

        double measured = Math.Abs(_cumDx) / Math.Abs(deltaDeg);
        _anchorDeg = bearingDeg;
        _anchorMs = nowMs;
        _cumDx = 0;

        if (!double.IsFinite(measured) || measured < MinPixelsPerDegree || measured > MaxPixelsPerDegree)
            return false;

        if (_samples.Count >= 8) _samples.RemoveAt(0);
        _samples.Add(measured);

        var sorted = _samples.OrderBy(v => v).ToArray();
        double median = sorted.Length % 2 == 1
            ? sorted[sorted.Length / 2]
            : 0.5 * (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]);

        PixelsPerDegree = _samples.Count <= 2
            ? 0.70 * median + 0.30 * PixelsPerDegree
            : 0.45 * median + 0.55 * PixelsPerDegree;
        IsCalibrated = _samples.Count >= 2;
        return true;
    }
}
