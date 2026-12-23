namespace Apap.Games.AzurPromilia;

/// <summary>One flight's predicted displacement. A lease is a time bound, never evidence of motion.</summary>
internal sealed class FlightHeight(FlightSpeed speed)
{
    public const double GroundRise = 5.7;
    // This offset measures the difference between launch states.
    public const double HoverLift = 6;

    internal static (double? Start, double Lift) Begin(FlightHeight? estimate, double? floor, bool airborne)
    {
        double lift = airborne ? HoverLift : 0;
        double? start = floor + GroundRise - lift;
        estimate?.Launch(airborne ? start : floor, airborne ? 0 : GroundRise);
        return (start, lift);
    }

    // A coarse legacy departure can sit inside the terrain. Never descend into the launch pad.
    internal static double DepartureGoal(double? goal, double origin, double lift, double? floor) =>
        goal == null || goal <= floor ? origin + lift : goal.Value;

    private double? _ground;
    private double _delta;
    private long _start, _cursor, _until;
    private VerticalDirection _direction;
    private AltitudeMode _mode;

    public bool Calibrated => _ground.HasValue;

    internal static FlightHeight? Attach(SpatialTrack track, FlightSpeed speed)
    {
        if (track.Altimeter != null) return null;
        var height = new FlightHeight(speed);
        track.Attach(new Altimetry(Update: (_, fix, restart) =>
        {
            if (restart) height.Reset();
            if (!fix.Flying) return default;
            return height.Read(fix.CapturedMs);
        }));
        track.Requested |= SpatialFields.Altitude | SpatialFields.Terrain;
        return height;
    }

    public void Reset()
    {
        _ground = null;
        _delta = 0;
        _start = _cursor = _until = 0;
    }

    public void Launch(double? ground, double? rise)
    {
        Reset();
        if (ground is double z && double.IsFinite(z) && rise is >= 0 and <= 100)
        {
            _ground = z;
            _delta = rise.Value;
        }
    }

    public void Hold(long at, int milliseconds, VerticalDirection direction, AltitudeMode mode)
    {
        Advance(at);
        if (_until == 0 || at > _until || direction != _direction || mode != _mode)
            _start = at;
        _direction = direction;
        _mode = mode;
        _cursor = at;
        // Like VerticalMotion, each renewal replaces the remaining lease.
        _until = at + milliseconds;
    }

    public void Release(long at)
    {
        Advance(at);
        _until = 0;
    }

    public void Advance(long at)
    {
        long end = Math.Min(at, _until);
        if (end <= _cursor) return;
        _delta += speed.VerticalDelta(_start, _cursor, end, _direction, _mode);
        _cursor = end;
    }

    public AltitudeReading Read(long at)
    {
        if (at < _cursor) return default;
        Advance(at);
        double rate = at < _until
            ? speed.VerticalDelta(_start, at, at + 1, _direction, _mode) * 1000 : 0;
        return new(_ground + _delta, rate, _delta, Calibrated ? "precise" : "fast");
    }
}
