namespace Apap.Games.AzurPromilia;

/// <summary>Count only scheduled flight input. A missing observation cannot prolong a held key.</summary>
public sealed class VerticalMotion
{
    internal const int AscendReleaseSettleMs = 750;
    private long? _sent;
    private long _partyAfter;
    private long _settleUntil;
    private int _pulse;
    private int _remaining;
    public bool Pending => _remaining > 0;
    public bool Ascending { get; private set; }
    internal long? PulseEnd => _sent + _pulse;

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

    // Moving forward too soon after a stationary ascent adds height.
    public bool Settling(long now) => now < _settleUntil;

    internal void ResetSettling() => _settleUntil = 0;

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

    public void Cancel()
    {
        ResetSettling();
        _remaining = 0;
        _sent = null;
    }

    internal void Complete(long? releasedAt)
    {
        Cancel();
        if (Ascending && releasedAt is long at) _settleUntil = at + AscendReleaseSettleMs;
    }

    public void Start(double seconds)
    {
        if (Pending || !double.IsFinite(seconds) || Math.Abs(seconds) is <= 0 or > 30)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        ResetSettling();
        Ascending = seconds > 0;
        _remaining = Math.Max(1, (int)Math.Round(Math.Abs(seconds) * 1000));
        _sent = null;
    }

    // Pulses expire on the input thread, even if capture or recognition fails.
    public int Pulse(long now)
    {
        if (PulseEnd is long end)
        {
            Interrupt(now);
            // A late observation must not restart the wait from the observation time.
            if (!Pending) Complete(end);
        }
        if (!Pending) return 0;
        _pulse = Math.Min(300, _remaining);
        _sent = now;
        _partyAfter = now + _pulse + 400;
        return _pulse;
    }

    // Charge the elapsed portion once. Losing a frame cannot refund an already held key.
    public void Interrupt(long now)
    {
        ResetSettling();
        if (_sent is not { } sent) return;
        _remaining -= (int)Math.Clamp(now - sent, 0, _pulse);
        _sent = null;
    }
}
