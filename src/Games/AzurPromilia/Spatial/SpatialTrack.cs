using Apap.Core;

namespace Apap.Games.AzurPromilia;

public readonly record struct AltitudeReading(double? Z, double? VerticalSpeed);

[Flags]
public enum SpatialFields { None = 0, Motion = 1, Terrain = 2, Altitude = 4, Panel = 8 }

/// <summary>One writer per map and capture stream. Read never publishes trail points or starts OCR.</summary>
public sealed class SpatialTrack(Lazy<TerrainGrid?>? terrain)
{
    private MotionTrack? _motion;
    private long _sequence = -1, _capture;
    private SpatialFix? _last;
    private SpatialFields _computed;
    private bool _restart = true;

    public SpatialFields Requested { get; set; }

    /// <summary>Optional synchronous estimator. The first sample after a break has restart=true.
    /// Return null components when uncalibrated; never substitute the terrain for the rider.</summary>
    public Func<SpatialFix, bool, AltitudeReading>? Altimeter { get; set; }

    public void Reset()
    {
        _last = null;
        _motion?.Reset();
        _restart = true;
    }

    public SpatialFix Read(long capture, long sequence, SpatialFix measurement, SpatialFields fields)
    {
        if (_capture != capture || _last != null && measurement.CapturedMs - _last.CapturedMs is < 0 or > 1000)
            Reset();
        if (_sequence != sequence || _last == null)
        {
            if ((_computed & SpatialFields.Motion) == 0) _motion?.Reset();
            _restart |= (_computed & SpatialFields.Altitude) == 0;
            _computed = SpatialFields.None;
            _last = measurement;
            _capture = capture;
            _sequence = sequence;
        }
        var needed = fields & ~_computed;
        if ((needed & SpatialFields.Motion) != 0)
        {
            var m = (_motion ??= new()).Observe(_last.Position, _last.CapturedMs);
            _last = _last with { HorizontalSpeed = m.HorizontalSpeed, CourseDeg = m.Course, IsMoving = m.IsMoving };
        }
        if ((needed & SpatialFields.Terrain) != 0)
            _last = _last with { GroundZ = terrain?.Value?.Elevation(_last.Position) };
        if ((needed & SpatialFields.Altitude) != 0 && Altimeter is { } estimate)
        {
            var altitude = estimate(_last, _restart);
            _last = _last with { Z = altitude.Z, VerticalSpeed = altitude.VerticalSpeed };
            _restart = false;
        }
        _computed |= fields;
        return _last;
    }
}
