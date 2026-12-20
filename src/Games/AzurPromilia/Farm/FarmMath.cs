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
    double EarlyEngageRadiusM = 48, double FlightStandoffLandingM = 10, double FlightScanSwitchIntervalS = 1.5,
    double FlightScanStopDistanceM = 100, double ClimbSpeedMps = 7, double CruiseClimbMps = 4.8,
    double FlightDashCooldownS = 4.5, double WaypointTimeoutS = 25, double EngagementLimitS = 75,
    double ReviewAfterS = 95);

/// <summary>
/// One point of a farm line. A combat point is cleared of mobs; the others are flown over. HeightM
/// is the world height the point was recorded at, when the line has one.
/// </summary>
public sealed record FarmWaypoint(WorldPoint Position, bool Combat, string Name = "", double TimeoutS = 25,
    double ToleranceM = 6.5, double? HeightM = null, Waypoint? Spatial = null);

/// <summary>A planned climb: hold the climb key for HoldS, dashing when told, then climb for CruiseS while flying.</summary>
public readonly record struct ClimbPlan(double HoldS, bool Dash, double CruiseS);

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
    /// <summary>Nearest uncleared combat point within [index - 3, index + 10) that lies inside the early engage radius.</summary>
    public static int NearestCombatZone(IReadOnlyList<FarmWaypoint> points, int index, WorldPoint position, double radiusM)
    {
        int best = -1;
        double bestDistance = double.PositiveInfinity;
        for (int i = Math.Max(0, index - 3); i < Math.Min(points.Count, index + 10); i++)
        {
            if (!points[i].Combat) continue;
            double distance = position.DistanceTo(points[i].Position);
            if (distance <= radiusM && distance < bestDistance) (best, bestDistance) = (i, distance);
        }
        return best;
    }

    /// <summary>A transit point is passed inside its tolerance, or close enough once the foot point is behind.</summary>
    public static bool ShouldAdvanceTransit(WorldPoint position, FarmWaypoint current, FarmWaypoint next, bool airborne)
    {
        double distance = position.DistanceTo(current.Position);
        if (current.Spatial != null) return distance <= current.ToleranceM;
        if (distance <= Math.Max(current.ToleranceM, airborne ? 10.5 : 7.5)) return true;
        double dx = next.Position.X - current.Position.X, dy = next.Position.Y - current.Position.Y;
        if (Math.Sqrt(dx * dx + dy * dy) < 1 || distance > (airborne ? 16 : 12)) return false;
        return (position.X - current.Position.X) * dx + (position.Y - current.Position.Y) * dy > 0;
    }

    /// <summary>Jumps to the nearest point ahead, but never past an uncleared combat point.</summary>
    public static int AdvancePassed(IReadOnlyList<FarmWaypoint> points, int index, WorldPoint position, IReadOnlySet<int> cleared)
    {
        if (index >= points.Count || points[index].Spatial != null) return index;
        int barrier = index;
        for (int i = index; i <= Math.Min(points.Count - 1, index + 8); i++)
        {
            barrier = i;
            if (points[i].Combat && !cleared.Contains(i)) break;
        }
        int best = index;
        double bestDistance = position.DistanceTo(points[index].Position);
        for (int j = index + 1; j <= barrier; j++)
        {
            double distance = position.DistanceTo(points[j].Position);
            if (distance + 1 < bestDistance) (best, bestDistance) = (j, distance);
        }
        return (!points[best].Combat || cleared.Contains(best)) && bestDistance <= 6.5 && best + 1 < points.Count
            ? best + 1 : best;
    }

    /// <summary>The combat point the current flight is heading for, or the last point when none is left.</summary>
    public static int ChainEnd(IReadOnlyList<FarmWaypoint> points, int index)
    {
        int end = index;
        while (end + 1 < points.Count && !points[end].Combat) end++;
        return end;
    }

    /// <summary>
    /// The stretch from a point up to its next combat point can be flown without stopping. The result
    /// is the highest recorded height on it, the distance to that highest point and the stretch's end.
    /// </summary>
    public static (double? PeakM, double DistanceM, int End) FlightProfile(IReadOnlyList<FarmWaypoint> points,
        int index, WorldPoint? position)
    {
        if (index < 0 || index >= points.Count) return (null, 0, index);
        int end = ChainEnd(points, index), at = index;
        double? peak = null;
        for (int j = index; j <= end; j++)
            if (points[j].HeightM is { } height && (peak is null || height >= peak - 0.05))
            {
                if (peak is null || height > peak) peak = height;
                at = j;
            }
        return (peak, position is { } from ? from.DistanceTo(points[at].Position) : 0, end);
    }

    /// <summary>
    /// How to climb from one height to another. A rise of 18 m or more on a steep stretch is climbed
    /// in one long hold with a dash. A smaller rise is a short hop, then climbing while flying. A hop
    /// may be given a minimum length (0.75 s after a blocked climb on the ground).
    /// </summary>
    public static ClimbPlan PlanClimb(FarmSettings settings, double? currentM, double? targetM, double? minimumHopS,
        double horizontalM)
    {
        double rise = currentM is { } from && targetM is { } to ? to - from : 0;
        double slope = rise / Math.Max(18, horizontalM > 1 ? horizontalM : 60);
        double speed = Math.Max(3, settings.ClimbSpeedMps), cruise = Math.Max(2.5, settings.CruiseClimbMps);
        if (rise >= 18 && slope >= 0.35) return new(Math.Clamp((rise + 7) / speed, 1.5, 8.5), true, 0);
        double hop = Math.Clamp(minimumHopS ?? (rise > 1.5 ? 0.6 : 0.65), 0.35, 1.1);
        if (rise > 1.5)
        {
            double remaining = rise + 6 - hop * speed * 0.75;
            return new(hop, false, remaining <= 0.5 ? 0 : Math.Clamp(remaining / cruise, 0.4, 5.5));
        }
        return new(hop, false, horizontalM >= 55 && rise >= -10 ? 0.55 : 0);
    }

    /// <summary>Seconds to hold the descend key before landing on a point that lies below. Short drops are left to the landing.</summary>
    public static double Descent(double dropM) => dropM < 8 ? 0 : Math.Clamp((dropM - 6) / 14, 0.45, 1.25);

    public static double ArrivalRadius(FarmWaypoint point, bool airborne, bool landed, FarmSettings settings) =>
        point.Spatial != null ? point.ToleranceM :
        airborne && point.Combat ? Math.Max(point.ToleranceM, settings.FlightStandoffLandingM) :
        airborne ? Math.Max(point.ToleranceM, 6.5) : landed ? Math.Min(point.ToleranceM, 4.5) : point.ToleranceM;

    /// <summary>clamp(16 + d / 6.5, 25, 65), never below the point's own limit.</summary>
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
