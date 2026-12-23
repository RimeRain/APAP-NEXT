namespace Apap.Games.AzurPromilia;

/// <summary>Count only scheduled flight input. A missing observation cannot prolong a held key.</summary>
public sealed class VerticalMotion
{
    private long? _sent;

    private long _partyAfter;
    // Let a stationary climb or descent settle before starting forward motion.
    internal const int ForwardSettleMs = 800;
    private long _forwardAfter;
    internal bool Settling(long now) => !Pending && now < _forwardAfter;
    private int _pulse;
    private int _remaining;
    private int _duration;
    public bool Pending => _remaining > 0;
    internal double CountedSeconds => (_duration - _remaining) / (Ascending ? 1000d : -1000d);
    internal double? Rate { get; private set; }
    internal double ProjectedMeters(double reference) =>
        Rate is { } rate ? rate * _duration / (Ascending ? 1000d : -1000d) : reference;
    public bool Ascending { get; private set; }
    internal bool SustainedClimb => Pending && Ascending && _sent.HasValue && _duration - _remaining >= 600;

    internal static (int Milliseconds, double Meters) Adjustment(FlightSpeed speed, long now, double delta, int limitMs)
    {
        if (delta == 0 || !double.IsFinite(delta) || limitMs <= 0) return default;
        var direction = delta > 0 ? VerticalDirection.Up : VerticalDirection.Down;
        double seconds = speed.DurationForDistance(delta, AltitudeMode.Stop, now) ?? Math.CopySign(30, delta);
        int ms = Math.Min(limitMs, (int)Math.Round(Math.Abs(seconds) * 1000));
        return (ms, speed.VerticalDelta(now, now, now + ms, direction, AltitudeMode.Stop));
    }

    // Space/Ctrl can still suppress a party change on the first frame after release.
    public bool BlocksParty(long capturedMs) => Pending || capturedMs < _partyAfter;

    // Only the portion above the entire sampled ridge may overlap forward travel.
    internal static double? MovingLimit(double start, double goal, double? peak, double tolerance)
    {
        if (peak is not double z || !double.IsFinite(z)) return null;
        double floor = z + 6;
        if (Math.Abs(goal - start) <= tolerance || Math.Max(start, goal) - floor <= tolerance) return null;
        return goal > start ? goal : Math.Max(goal, floor);
    }

    // Zero: no stationary hold here. Null: no safe plan; never truncate a long leg.
    internal static double? Plan(FlightSpeed speed, long now, double delta, double tolerance,
        int attempts, bool climbOnly)
    {
        if (Math.Abs(delta) <= tolerance || climbOnly && delta < 0) return 0;
        return attempts >= 3 ? null : speed.DurationForDistance(delta, AltitudeMode.Stop, now);
    }

    internal bool Reached(double remaining) => Ascending ? remaining <= 0 : remaining >= 0;

    internal void TrackHold(FlightHeight? height, long at, int ms) =>
        height?.Hold(at, ms, Ascending ? VerticalDirection.Up : VerticalDirection.Down, AltitudeMode.Stop);

    public void Cancel()
    {
        _remaining = 0;
        _sent = null;
    }

    public void Start(double seconds) => Start(seconds, null);

    // Authored time and measured distance are alternative inputs to the same hold.
    // A residual has already been priced once and never receives a second launch lift.
    internal (double Hold, double Meters, AltitudeMode Mode) StartRoute(FlightSpeed speed, long at,
        bool sprinting, double seconds, AltitudeMode mode, double extra = 0, double? residual = null,
        bool final = false)
    {
        // A final point has no outgoing leg. Convert the displacement, not the raw key time.
        double meters = residual ?? (FlightSpeed.Meters(seconds, mode) + extra);
        bool brake = final && mode == AltitudeMode.Smooth;
        var execution = brake ? AltitudeMode.Stop : mode;
        var rate = sprinting ? null : speed.MeasuredRate(execution, at);
        double hold = residual.HasValue || brake && meters != 0
            ? speed.ForMeters(meters, execution, at, rate)
            : speed.RouteHold(seconds, mode, at, extra, rate);
        Start(hold, rate);
        return (hold, ProjectedMeters(meters), execution);
    }

    internal void Start(double seconds, double? rate)
    {
        if (Pending || !double.IsFinite(seconds) || Math.Abs(seconds) is <= 0 or > 30)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        Ascending = seconds > 0;
        Rate = rate;
        _remaining = Math.Max(1, (int)Math.Round(Math.Abs(seconds) * 1000));
        _duration = _remaining;
        _sent = null;
    }

    // Pulses expire on the input thread, even if capture or recognition fails.
    public int Pulse(long now) => Pulse(now, null);

    // A moving key may only share the remaining forward lease. It must not delay
    // normal forward flight after release like a stationary Space/Ctrl hold does.
    internal int Pulse(long now, int? forwardMs)
    {
        if (_sent.HasValue)
            _remaining -= (int)Math.Clamp(now - _sent.Value, 0, _pulse);
        _pulse = Math.Min(Math.Clamp(forwardMs ?? 300, 0, 300), _remaining);
        if (_pulse == 0) { _sent = null; return 0; }
        _partyAfter = now + _pulse + 400;
        if (!forwardMs.HasValue) _forwardAfter = now + _pulse + ForwardSettleMs;
        _sent = now;
        return _pulse;
    }

    internal double RemainingMeters(double meters, AltitudeMode mode)
    {
        if (!Pending || meters == 0) return 0;
        if (Rate is { } rate) return rate * _remaining / (Ascending ? 1000d : -1000d);
        double active = Math.Abs(FlightSpeed.Meters(Math.CopySign(_duration / 1000d, meters), mode));
        double done = Math.Abs(FlightSpeed.Meters(Math.CopySign((_duration - _remaining) / 1000d, meters), mode));
        return active > 0 ? meters * Math.Clamp(1 - done / active, 0, 1) : 0;
    }

    public void Clear()
    {
        _remaining = 0;
        _sent = null;
    }

    internal bool StopPulse(long now)
    {
        if (_sent is not { } sent || !Pending) return false;
        _remaining -= (int)Math.Clamp(now - sent, 0, _pulse);
        _sent = null;
        return true;
    }

    public void Interrupt(long now) => StopPulse(now);
}
