using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

/// <summary>Legacy APAP mouse integration, in NEXT's clockwise pixel convention. Rebase on a measured fix.</summary>
public sealed class MouseCourse
{
    private double? _origin;
    private double _degrees;
    private double? _candidate;
    private long _candidateAt;
    private long _lastFix;
    private long? _verticalAt;
    private long _heldMs;
    public double? Angle => (_origin + _degrees + 360) % 360;
    public long Age(long now) => now - _lastFix - _heldMs;
    public string Source { get; private set; } = "mouse";
    public bool Visual => Source == "atlas";

    public void Reset(bool keep)
    {
        Source = "mouse";
        _verticalAt = null;
        _candidate = null;
        if (!keep) _origin = null;
    }

    public void Seed(double angle, long stamp)
    {
        if (double.IsFinite(angle)) Anchor((angle % 360 + 360) % 360, stamp);
    }

    public void Turn(int pixels, double pixelsPerDegree)
    {
        Source = "mouse";
        _verticalAt = null;
        _degrees = (_degrees + pixels / pixelsPerDegree) % 360;
        _candidate = null;
    }

    public double? Observe(CameraBearing? map, double? settledArrow, double? initialArrow, long stamp,
        bool stationaryFlight = false)
    {
        // Pause prediction expiry only between consecutive measured stationary flight frames.
        // A stale bearing, capture gap or turn must never grant a fresh heading.
        if (stationaryFlight && _verticalAt is long previousFrame && stamp - previousFrame is > 0 and <= 500 &&
            Angle != null && Age(previousFrame) <= 2500) _heldMs += stamp - previousFrame;
        _verticalAt = stationaryFlight ? stamp : null;
        Source = "mouse";
        if (map is { Reliable: true } fix)
        {
            // A single conflicting snapshot must not take over steering. Confirm on another capture.
            bool agrees = Angle is not { } prior || Math.Abs(Geometry.Turn(prior, fix.Angle)) < 21;
            bool repeated = _candidate is { } last && stamp > _candidateAt && stamp - _candidateAt <= 450 &&
                Math.Abs(Geometry.Turn(last, fix.Angle)) <= 6;
            if (agrees || repeated)
            {
                Source = "atlas";
                _candidate = null;
                return Anchor(fix.Angle, stamp);
            }
            _candidate = fix.Angle;
            _candidateAt = stamp;
        }
        else _candidate = null;
        if (!stationaryFlight && (settledArrow ?? (Angle == null ? initialArrow : null)) is { } arrow)
        {
            Source = "arrow";
            return Anchor(arrow, stamp);
        }
        return Age(stamp) <= 2500 ? Angle : null;
    }

    private double Anchor(double angle, long stamp)
    {
        _origin = angle;
        _degrees = 0;
        _lastFix = stamp;
        _heldMs = 0;
        return angle;
    }
}
