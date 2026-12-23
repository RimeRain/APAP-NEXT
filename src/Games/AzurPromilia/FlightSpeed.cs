namespace Apap.Games.AzurPromilia;

public sealed record FlightEstimate(int Panel, int? Base, bool Stacking, DateTimeOffset At);

/// <summary>Shared by successive routes. Only a confirmed ground launch starts a new clock.</summary>
public sealed class FlightSpeed
{
    public const int ReferencePanel = 900;
    private const double StationaryAtReference = 9;
    internal static readonly double ForwardAtReference = StationaryAtReference / Math.Sqrt(2);
    // Measured net displacement per uninterrupted diagonal hold. Spread over
    // the first second so tiny taps remain invertible and renewals never add a second allowance.
    private const double ForwardAllowance = .06;
    private static double MovingSeconds(double seconds) => seconds + ForwardAllowance * Math.Min(1, seconds);

    private readonly Lock _gate = new();
    private FlightEstimate? _estimate;
    private long? _launch;
    private long _last = -1;
    private int _candidate, _count, _steps;
    private int? _base;
    private bool _stacking;
    private double _food = 1;
    private int _foodCount;
    private double _pendingFood;

    public FlightSpeed(FlightEstimate? saved = null)
    {
        if (saved is { Panel: >= 300 and <= 2500, Base: null or (>= 300 and <= 2500) } &&
            saved.At <= DateTimeOffset.UtcNow && saved.At >= DateTimeOffset.UtcNow.AddDays(-7) &&
            (!saved.Stacking || saved.Base is { } b && saved.Panel >= b - 2 && saved.Panel <= b * 1.15 + 2))
            _estimate = saved;
    }

    public FlightEstimate? Estimate { get { lock (_gate) return _estimate; } }

    public void Launch(long at)
    {
        lock (_gate)
        {
            _launch = at;
            _base = _estimate?.Base;
            _stacking = false;
            _steps = _count = _foodCount = 0;
            _food = 1;
            _last = -1;
        }
    }

    internal void Food(double ratio)
    {
        lock (_gate)
        {
            if (_pendingFood != ratio) { _foodCount = 0; _pendingFood = ratio; }
            if (++_foodCount >= 3 && ratio > 0) _food = ratio;
        }
    }

    private int Stage(long at) => _launch is { } start ? (int)Math.Clamp((at - start) / 10000, 0, 3) : 0;
    private static int Expected(int speed, int stage) => (int)Math.Round(speed * (1 + stage * .05));

    // Require repeated readings from distinct sampling periods. Phase prediction needs
    // two measured plateaux above a measured base, or a corroborated previous flight.
    public bool Observe(long at, int value, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (value is < 300 or > 2500 || at < _launch || _last >= 0 && at - _last < 2500) return false;
            if (_last < 0 || at - _last > 7500 || Math.Abs(value - _candidate) > 2)
            {
                _candidate = value;
                _count = 0;
            }
            _last = at;
            int stage = Stage(at);
            bool plateau = stage > 0 && _base is { } b && Math.Abs(Expected(b, stage) - value) <= 3;
            if (++_count < (plateau || _launch.HasValue && stage == 0 ? 2 : 3)) return false;
            if (_launch.HasValue && stage == 0)
            {
                _base = value;
                _stacking = _estimate is { Stacking: true, Base: { } prior } && Math.Abs(prior - value) <= 2;
            }
            else if (plateau)
            {
                _steps |= 1 << stage;
                _stacking |= (_steps & (_steps - 1)) != 0 ||
                    _estimate is { Stacking: true, Base: { } known } && known == _base;
            }
            else if (_launch == null && _estimate is { Stacking: true, Base: { } previous } &&
                Math.Abs(Expected(previous, 3) - value) <= 3)
            {
                _base = previous;
                _stacking = true;
            }
            else
            {
                // A stable disagreement is a mount change or a normal mount. A speed
                // first seen in mid-air cannot establish the unboosted base.
                _steps = 0;
                _stacking = false;
                if (_base is { } prior && Math.Abs(prior - value) > 3) _base = null;
            }
            bool changed = _estimate?.Panel != value || _estimate.Base != _base || _estimate.Stacking != _stacking;
            if (changed || _estimate == null || now - _estimate.At > TimeSpan.FromHours(1))
                _estimate = new(value, _base, _stacking, now);
            return changed;
        }
    }

    private double Speed(long at)
    {
        if (_launch != null && _base is { } b)
        {
            if (_stacking) return Expected(b, Stage(at));
            if (Stage(at) == 0 || _steps == 0) return b;
        }
        return _estimate?.Panel ?? ReferencePanel;
    }

    public double Effective(long at) { lock (_gate) return Speed(at) * _food; }

    private static double PanelScale(double effectiveSpeed) => effectiveSpeed / ReferencePanel;

    private static double VerticalRate(AltitudeMode mode, double panel) =>
        (mode == AltitudeMode.Smooth ? ForwardAtReference : StationaryAtReference) * PanelScale(panel);

    public static double? PredictVerticalSpeed(int panelSpeed, VerticalDirection direction, AltitudeMode mode)
    {
        if (panelSpeed is < 300 or > 2500 || direction is not (VerticalDirection.Up or VerticalDirection.Down) ||
            mode is not (AltitudeMode.Stop or AltitudeMode.Smooth)) return null;
        double rate = VerticalRate(mode, panelSpeed);
        return direction == VerticalDirection.Up ? rate : -rate;
    }
    private long NextBoundary(long at) => _stacking && _launch is { } start && Stage(at) < 3
        ? start + (Stage(at) + 1) * 10000 : long.MaxValue;

    public double VerticalDelta(long startMs, long fromMs, long toMs, VerticalDirection direction, AltitudeMode mode)
    {
        lock (_gate)
        {
            double meters = 0;
            for (long t = Math.Max(startMs, fromMs); t < toMs;)
            {
                long end = Math.Min(toMs, NextBoundary(t));
                double span = mode == AltitudeMode.Smooth
                    ? MovingSeconds((end - startMs) / 1000d) - MovingSeconds((t - startMs) / 1000d)
                    : (end - t) / 1000d;
                meters += VerticalRate(mode, Speed(t) * _food) * span;
                t = end;
            }
            return direction == VerticalDirection.Up ? meters : -meters;
        }
    }

    internal double? DurationForDistance(double delta, AltitudeMode mode, long at)
    {
        if (!double.IsFinite(delta)) return null;
        double seconds = DurationCore(0, mode, at, Math.Abs(delta));
        // Ratio conversion can put an exact 30 s hold a few ULPs above the limit.
        return seconds <= 30 + 1e-12 ? Math.CopySign(Math.Min(seconds, 30), delta) : null;
    }

    public double Duration(double seconds, AltitudeMode mode, long at, double extraMeters = 0) =>
        Math.Clamp(DurationCore(seconds, mode, at, extraMeters), -30, 30);

    // Preserve the original 900-panel route format. Its offsets do not apply to measured metres.
    internal static double NominalDistance(double seconds, AltitudeMode mode)
    {
        var (rate, dead) = Parameters(mode, seconds >= 0);
        return Math.CopySign(Math.Max(0, Math.Abs(seconds) - dead) * rate, seconds);
    }

    private double DurationCore(double seconds, AltitudeMode mode, long at, double extraMeters)
    {
        lock (_gate)
        {
            var (rate, dead) = Parameters(mode, seconds >= 0);
            bool authored = seconds != 0;
            double remaining = authored ? Math.Abs(NominalDistance(seconds, mode)) : extraMeters;
            double elapsed = authored ? (remaining > 0 ? dead : Math.Abs(seconds)) : 0;
            // Integrate a known ten-second boundary inside a long hold once, before sending input.
            while (remaining > 0)
            {
                long t = at + (long)Math.Round(elapsed * 1000);
                double panel = Speed(t) * _food;
                double velocity = authored ? rate * Math.Clamp(PanelScale(panel), .55, 1.85) : VerticalRate(mode, panel);
                long boundary = NextBoundary(t);
                if (!authored && mode == AltitudeMode.Smooth && t - at < 1000)
                {
                    velocity *= 1 + ForwardAllowance;
                    boundary = Math.Min(boundary, at + 1000);
                }
                double segment = remaining / velocity;
                if (boundary == long.MaxValue) { elapsed += segment; break; }
                double until = (boundary - t) / 1000d;
                if (segment <= until) { elapsed += segment; break; }
                elapsed += until;
                remaining -= velocity * until;
            }
            if (authored && extraMeters > 0)
                elapsed += DurationCore(0, mode, at + (long)Math.Round(elapsed * 1000), extraMeters);
            return Math.CopySign(elapsed, seconds);
        }
    }

    // Split a fixed moving budget without re-pricing elapsed time after a HUD speed update.
    internal static double MovingBudget(double delta, long scheduledMs, long heldMs)
    {
        if (scheduledMs <= 0 || heldMs <= 0) return 0;
        if (heldMs >= scheduledMs) return delta;
        return delta * MovingSeconds(heldMs / 1000d) / MovingSeconds(scheduledMs / 1000d);
    }

    // Legacy authored seconds only.
    private static (double Rate, double Dead) Parameters(AltitudeMode mode, bool up) =>
        mode == AltitudeMode.Smooth ? up ? (6.21, .28) : (6.06, .19) : (StationaryAtReference, up ? .06 : .03);
    // Z1–Z3 measure net displacement after a hold. Only the fixed 800 panel
    // has been measured. A hungry or stacking mount can show the same number.
    internal static double Rate800(AltitudeMode mode) => mode == AltitudeMode.Smooth ? 5.9 : 8;

    public double? MeasuredRate(AltitudeMode mode, long at)
    {
        lock (_gate)
            return _estimate is { Panel: >= 798 and <= 802, Base: null or (>= 798 and <= 802), Stacking: false }
                && !_stacking && _steps == 0 &&
                _food == 1 && Speed(at) == 800 ? Rate800(mode) : null;
    }

    // Corrections and residuals are specified in metres, not authored seconds.
    internal double ForMeters(double meters, AltitudeMode mode, long at, double? rate) =>
        rate is { } velocity ? Math.Clamp(meters / velocity, -30, 30) :
            SurveyDuration(Seconds(meters, mode), mode, at);

    // The 900-speed route format and the editor share this time conversion.
    // Do not re-time existing routes when refining the height estimate.
    internal double SurveyDuration(double seconds, AltitudeMode mode, long at, double extraMeters = 0) =>
        RouteHold(seconds, mode, at, extraMeters, extraMeters > 0 ? MeasuredRate(mode, at) : null);

    internal double RouteHold(double seconds, AltitudeMode mode, long at, double extraMeters, double? measuredRate)
    {
        // A hovering TP is short of the jump by a distance. Use the same
        // extra time whether sent alone or appended to a stationary climb.
        if (extraMeters > 0 && mode == AltitudeMode.Stop && seconds >= 0 && measuredRate is { } rate)
            return Math.Min(30, ScaleHold(seconds, mode, at, 0) + extraMeters / rate);
        return ScaleHold(seconds, mode, at, extraMeters);
    }

    internal bool FitsHold(double meters, AltitudeMode mode, long at, bool sprinting)
    {
        var rate = sprinting ? null : MeasuredRate(mode, at);
        return rate is double velocity ? Math.Abs(meters) <= 30 * velocity :
            Math.Abs(ScaleHold(Seconds(meters, mode), mode, at, 0, limit: false)) <= 30 + 1e-8;
    }

    private double ScaleHold(double seconds, AltitudeMode mode, long at, double extraMeters, bool limit = true)
    {
        lock (_gate)
        {
            if (seconds == 0 && extraMeters == 0) return 0;
            var (rate, dead) = SurveyParameters(mode, seconds >= 0);
            double remaining = Math.Max(0, Math.Abs(seconds) - dead) * rate + extraMeters;
            double Scale(long time) => Math.Clamp(Speed(time) * _food / 900, .55, 1.85);
            // Preserve fine taps inside the measured startup region.
            if (remaining <= 0) return seconds;
            double elapsed = dead;
            // Integrate a known ten-second boundary inside a long hold once, before sending input.
            while (remaining > 0)
            {
                long t = at + (long)Math.Round(elapsed * 1000);
                double velocity = rate * Scale(t);
                double segment = remaining / velocity;
                if (!_stacking || _launch is not { } start || Stage(t) >= 3) { elapsed += segment; break; }
                double until = (start + (Stage(t) + 1) * 10000 - t) / 1000d;
                if (segment <= until) { elapsed += segment; break; }
                elapsed += until;
                remaining -= velocity * until;
            }
            return Math.CopySign(limit ? Math.Min(30, elapsed) : elapsed, seconds == 0 ? 1 : seconds);
        }
    }

    public static double Meters(double seconds, AltitudeMode mode)
    {
        var (rate, dead) = SurveyParameters(mode, seconds >= 0);
        return Math.CopySign(Math.Max(0, Math.Abs(seconds) - dead) * rate, seconds);
    }

    public static double Seconds(double meters, AltitudeMode mode = AltitudeMode.Stop)
    {
        var (rate, dead) = SurveyParameters(mode, meters >= 0);
        return meters == 0 ? 0 : Math.CopySign(Math.Abs(meters) / rate + dead, meters);
    }

    internal static bool MatchesMeters(double amount, double seconds, AltitudeMode mode)
    {
        double reference = Seconds(amount, mode);
        return Math.Abs(reference) <= 30 + 1e-8 && Math.Abs(reference - seconds) <= 1e-6;
    }

    private static (double Rate, double Dead) SurveyParameters(AltitudeMode mode, bool up) =>
        mode == AltitudeMode.Smooth ? up ? (6.21, .28) : (6.06, .19) : up ? (8.74, .34) : (8.72, .36);
}
