using Apap.Core;

namespace Apap.Games.AzurPromilia.Farm;

internal enum TargetState { Visible, Wait, Rescan, Clear }

internal sealed class LandingSettle
{
    private long? _since;
    public long? Since => _since;
    public void Reset() => _since = null;

    public bool Ready(long capturedMs, bool mounted)
    {
        if (mounted) { Reset(); return false; }
        _since ??= capturedMs;
        return capturedMs - _since >= 2500;
    }
}

// One pass per combat landing. A late frame never causes two switches to be sent together.
internal sealed class LandingScan(long lastSwitchAt, long arrivedAt, int partySize)
{
    public const int BrakeMs = 55;
    private long? _brakeAt = arrivedAt + 80;
    private long _observeAfter, _anchorAt;
    private WorldPoint _anchor;
    public bool Settled { get; private set; }
    public bool TimedOut(long now) => _brakeAt == null && !Settled && now - _observeAfter >= 2200;

    // Forecast only the release of W. Never use this projection as an arrival fix.
    public static bool Approaching(WorldPoint here, WorldPoint target, WorldPoint velocity, long ageMs, double radius)
    {
        if (ageMs is < 0 or > 300) return false;
        double speed = velocity.DistanceTo(default);
        if (speed < 3) return false;
        double seconds = Math.Min((ageMs + 150) / 1000d, 4 / speed);
        var projected = new WorldPoint(here.X + velocity.X * seconds, here.Y + velocity.Y * seconds);
        return projected.DistanceTo(target) <= radius;
    }

    public void ObserveStop(WorldPoint here, long capturedMs)
    {
        if (_brakeAt != null || Settled || capturedMs < _observeAfter || capturedMs <= _anchorAt) return;
        if (_anchorAt == 0 || capturedMs - _anchorAt > 500 || here.DistanceTo(_anchor) > .65)
            (_anchor, _anchorAt) = (here, capturedMs);
        else if (capturedMs - _anchorAt >= 180) Settled = true;
    }
    private const int IntervalMs = 1500;
    private readonly int[] _slots = partySize == 2 ? [0, 1, 0] : [0, 1, 2, 0];
    private int _index;
    private long _nextAt = lastSwitchAt + IntervalMs;

    // Give the cruise key time to come up before tapping it to cancel auto-forward.
    public bool TakeBrake(long now)
    {
        if (_brakeAt is not { } due || now < due) return false;
        _brakeAt = null;
        _observeAfter = now + BrakeMs;
        _nextAt = Math.Max(_nextAt, now + BrakeMs + 80);
        return true;
    }

    public bool Complete(long now) => _index == _slots.Length && now >= _nextAt;
    public void Resume(long now)
    {
        _nextAt = now + IntervalMs;
        if (_index != 0) return;
        _observeAfter = now;
        _anchorAt = 0;
        Settled = false;
    }

    public int? NextSlot(long now)
    {
        if (_brakeAt != null || _index == _slots.Length || now < _nextAt) return null;
        _nextAt = now + IntervalMs;
        return _slots[_index++];
    }
}

internal enum LockAction { Wait, Probe, Engage, Unlock, Leave, Scan, UnlockThenScan }

internal sealed class LockSearch
{
    public int Attempts { get; private set; }
    public bool SawStar { get; private set; }
    private long _deadline;

    private bool _opening;
    private long? _landingAt;
    public void Start(bool opening = false, long? landingAt = null)
    {
        (Attempts, SawStar, _opening, _landingAt) = (0, false, opening, landingAt);
        _deadline = landingAt + 2500 ?? 0;
    }
    public void Delay(long ms)
    {
        _deadline += ms;
        _landingAt += ms;
    }

    public LockAction Observe(long now, bool star, bool target, bool exhausted)
    {
        if (exhausted) return star ? LockAction.Unlock : LockAction.Leave;
        if (Attempts == 0 && !SawStar && _landingAt.HasValue && now < _deadline) return LockAction.Wait;
        if (star && !SawStar)
        {
            SawStar = true;
            _deadline = now + 5000;
        }
        if (SawStar)
        {
            if (target && now <= _deadline) return LockAction.Engage;
            if (now < _deadline) return LockAction.Wait;
            if (_opening) return star ? LockAction.UnlockThenScan : LockAction.Scan;
            return star ? LockAction.Unlock : LockAction.Leave;
        }
        if (Attempts > 0 && now < _deadline) return LockAction.Wait;
        if (Attempts >= (_opening && !_landingAt.HasValue ? 1 : 3))
            return _opening ? LockAction.Scan : LockAction.Leave;
        Attempts++;
        _deadline = now + 1000;
        // Anchor retries to the first unmounted frame, not to the previous input.
        if (_landingAt is { } start && Attempts < 3)
            _deadline = Math.Max(_deadline, start + (Attempts == 1 ? 5000 : 7000));
        return LockAction.Probe;
    }
}

internal static class FarmGuard
{
    public static bool LaunchFix(long now, long captured, long started) =>
        captured >= started && now - captured is >= 0 and <= 500;

    // A lingering combo is evidence of combat, not proof the target is still in view.
    public static TargetState Target(bool bar, bool fighting, int misses, long absentMs)
    {
        if (bar) return TargetState.Visible;
        if (misses < 3 || absentMs < (fighting ? 1200 : 1600)) return TargetState.Wait;
        return fighting ? TargetState.Rescan : TargetState.Clear;
    }

    public static bool Cast(bool? ready, long elapsed, int fallbackMs) =>
        ready == true ? elapsed >= 1200 : ready == null && elapsed >= fallbackMs;

    // Keep the original first bias; try the other side if that escape didn't work.
    public static bool Left(int index, int attempt, int firstSideAttempt) =>
        (index + attempt - firstSideAttempt) % 2 == 0;

    public static bool Nudge(int misses, long elapsed, bool inMap, bool fighting, bool advancing, long fixAgeMs) =>
        misses == 8 && elapsed < 1800 && !inMap && !fighting && advancing && fixAgeMs is >= 0 and < 1800;
}

/// <summary>Time a continuous loss of combat observations, never a key press.</summary>
internal sealed class CombatGap
{
    private long? _start;
    private long _spent;
    public long MissingMs(long now) => _spent + Math.Max(0, now - (_start ?? now));
    public void Restart() => (_start, _spent) = (null, 0);
    public bool Active => _start.HasValue;
    public bool Expired(long now)
    {
        _start ??= now;
        return now - _start >= 6000 || MissingMs(now) >= 20000;
    }

    public long Reset(long now)
    {
        long elapsed = Math.Max(0, now - (_start ?? now));
        _spent += elapsed;
        _start = null;
        return elapsed;
    }
}

/// <summary>
/// The flight engine's own numbers. CombatClear says a fighting module clears what stands along the
/// way, not only what sits at a point. Not a user option: the engine exists for fighting lines, and
/// patrol never comes through here.
/// </summary>
public sealed record FarmSettings(
    bool CombatClear = true,
    double SteeringKp = 0.65, double SteeringKd = 0.12, double MaxTurnDegPerTick = 36, double SteeringDeadbandDeg = 3,
    double ForwardGateDeg = 58, bool AlwaysSprint = true,
    double MaxLeashM = 28, double SingleTargetTimeoutS = 24, double SpotTotalTimeoutS = 52, int MaxTargetsPerSpot = 5,
    double EarlyEngageRadiusM = 48, double FlightScanSwitchIntervalS = 1.5,
    double FlightScanStopDistanceM = 100,
    double FlightDashCooldownS = 4.5, double WaypointTimeoutS = 25, double EngagementLimitS = 75,
    double ReviewAfterS = 95);

public sealed record SteeringCommand(int MouseDx, double BearingDeg, double YawErrorDeg, bool Forward);

/// <summary>PD camera steering: a turn is only sent outside the deadband; forward needs the target inside the gate.</summary>
public sealed class FarmSteering(FarmSettings settings)
{
    private long? _lastFlightTurn;

    // Flight responds with a delay. Let one correction settle before issuing another.
    public SteeringCommand Fly(WorldPoint position, WorldPoint target, double yaw, double? camera,
        long now, double pixelsPerDegree)
    {
        double bearing = Geometry.Bearing(position, target);
        double error = Geometry.Turn(yaw, bearing);
        double correction = error;
        if (camera is { } raw)
        {
            double remaining = Geometry.Turn(raw, bearing);
            if (Math.Sign(remaining) != Math.Sign(error)) correction = Math.Abs(remaining - error) > 180 ? remaining : 0;
            else if (Math.Abs(remaining) < Math.Abs(error)) correction = remaining;
        }
        int dx = 0;
        if (Math.Abs(correction) >= settings.SteeringDeadbandDeg + 1 &&
            (_lastFlightTurn is not { } last || now - last >= 200))
        {
            dx = (int)Math.Round(Math.Clamp(0.45 * correction, -24, 24) * pixelsPerDegree);
            if (dx != 0) _lastFlightTurn = now;
        }
        return new(dx, bearing, error, Math.Abs(error) <= settings.ForwardGateDeg);
    }

    private double _previousErrorDeg;
    private bool _hasPrevious;

    public void Reset()
    {
        _lastFlightTurn = null;
        _previousErrorDeg = 0;
        _hasPrevious = false;
    }

    public SteeringCommand Compute(WorldPoint position, WorldPoint target, double yawDeg, double dtS,
        double pixelsPerDegree)
    {
        double bearing = Geometry.Bearing(position, target);
        double error = Geometry.Turn(yawDeg, bearing);
        if (Math.Abs(error) < settings.SteeringDeadbandDeg)
        {
            _previousErrorDeg = error;
            _hasPrevious = true;
            return new(0, bearing, error, true);
        }
        double rate = 0;
        if (_hasPrevious && dtS > 0.005) rate = Geometry.Turn(_previousErrorDeg, error) / dtS;
        _previousErrorDeg = error;
        _hasPrevious = true;
        double degrees = Math.Clamp(settings.SteeringKp * error + settings.SteeringKd * rate,
            -settings.MaxTurnDegPerTick, settings.MaxTurnDegPerTick);
        return new((int)Math.Round(degrees * pixelsPerDegree), bearing, error,
            Math.Abs(error) <= settings.ForwardGateDeg);
    }
}

/// <summary>Sine/cosine running average, alpha 0.45. It keeps a bearing across the 0/360 wrap.</summary>
public sealed class AngleSmoother(double alpha = 0.45)
{
    private double _sin, _cos;
    private bool _started;

    public double Update(double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180;
        if (!_started)
        {
            (_sin, _cos, _started) = (Math.Sin(rad), Math.Cos(rad), true);
        }
        else
        {
            _sin = alpha * Math.Sin(rad) + (1 - alpha) * _sin;
            _cos = alpha * Math.Cos(rad) + (1 - alpha) * _cos;
        }
        return (Math.Atan2(_sin, _cos) * 180 / Math.PI + 360) % 360;
    }

    public void Reset() => _started = false;
}

/// <summary>Waypoint bookkeeping of the farm line. None of it reads the screen.</summary>
public static class FarmPath
{
    /// <summary>Nearest combat point within [index - 3, index + 10) inside the early engage radius.</summary>
    public static int NearestCombatZone(Route route, int index, WorldPoint position, double radiusM)
    {
        int best = -1;
        double bestDistance = double.PositiveInfinity;
        for (int i = Math.Max(0, index - 3); i < Math.Min(route.Points.Length, index + 10); i++)
        {
            if (!route.CombatStop(route.Points[i])) continue;
            double distance = position.DistanceTo(route.Points[i].Position);
            if (distance <= radiusM && distance < bestDistance) (best, bestDistance) = (i, distance);
        }
        return best;
    }

    /// <summary>The combat point the current flight is heading for, or the last point when none is left.</summary>
    public static int ChainEnd(Route route, int index)
    {
        int end = index;
        while (end + 1 < route.Points.Length && !route.CombatStop(route.Points[end])) end++;
        return end;
    }

    /// <summary>
    /// Where the craft is now, given where a slightly older picture saw it and how it has been moving.
    /// The decision loop acts on a captured frame, so its position trails the craft by the capture and
    /// processing delay; acting on the trailed position curves the flight and overshoots the points.
    /// The game also sustains forward motion on its own once the key has been held, which widens the
    /// gap between what was commanded and where the craft is. Leading the position by the measured
    /// velocity closes both. Never leads further than <paramref name="maxSpeed"/> allows.
    /// </summary>
    public static WorldPoint Lead(WorldPoint measured, double velocityX, double velocityY, double ageMs, double maxSpeed)
    {
        if (!double.IsFinite(ageMs) || ageMs <= 0) return measured;
        double speed = double.Hypot(velocityX, velocityY);
        if (!double.IsFinite(speed) || speed <= 0.5) return measured;
        double seconds = Math.Min(ageMs, 600) / 1000.0;
        double scale = Math.Min(speed, maxSpeed) / speed * seconds;
        return new(measured.X + velocityX * scale, measured.Y + velocityY * scale);
    }

    public static double EffectiveTimeout(double baseS, double distanceM) =>
        Math.Max(baseS, Math.Clamp(16 + Math.Max(0, distanceM) / 6.5, 25, 65));

    /// <summary>Far from the flight target the party slot alternates to trigger the mount radar; near it returns to slot one.</summary>
    public static int? FlightScanSlot(bool slotTwo, double distanceM, double stopDistanceM)
    {
        if (distanceM <= Math.Max(0, stopDistanceM)) return slotTwo ? 1 : null;
        return slotTwo ? 1 : 2;
    }

    /// <summary>
    /// The camera bearing to steer by. In flight a measured motion bearing outweighs the camera when both
    /// are available; a camera jump without a matching turn is ignored for up to three frames.
    /// </summary>
    public static double? FuseYaw(double? cameraDeg, double? trustedDeg, WorldPoint? previous, WorldPoint current,
        bool movingForward, bool airborne, int lastAppliedDx, int glitchStreak, out bool glitch)
    {
        glitch = false;
        double? motion = null;
        if (movingForward && previous is { } from && from.DistanceTo(current) >= 1.1) motion = Geometry.Bearing(from, current);
        if (airborne && motion is { } flown)
        {
            if (cameraDeg is not { } camera) return flown;
            glitch = Math.Abs(Geometry.Turn(flown, camera)) > 52;
            if (glitch) return flown;
            double m = flown * Math.PI / 180, c = camera * Math.PI / 180;
            return (Math.Atan2(0.7 * Math.Sin(m) + 0.3 * Math.Sin(c), 0.7 * Math.Cos(m) + 0.3 * Math.Cos(c)) * 180 / Math.PI + 360) % 360;
        }
        if (cameraDeg is { } raw && trustedDeg is { } trusted && glitchStreak < 3 &&
            Math.Abs(Geometry.Turn(trusted, raw)) > 65 && Math.Abs(lastAppliedDx) < 120)
        {
            glitch = true;
            return trusted;
        }
        return cameraDeg ?? trustedDeg;
    }
}
