using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum DriveResult { Moving, Arrived, Blocked, NoPath, Reanchor }

/// <summary>Closed-loop ground steering. Only measured points advance the path cursor.</summary>
public sealed class Movement(Settings settings, GroundPlanner planner)
{
    private PathCursor? _path;
    private WorldPoint? _previous;
    private WorldPoint? _lastForward;
    private long _lastAt;
    private long _pulseUntil;
    private long _turnUntil;
    private long _lastProgress;
    private const double MinPpd = 1.5;
    private const double MaxPpd = 80.0;
    private double _speed = settings.MoveMetersPerSecond;
    private double _pixelsPerDeg = Math.Clamp(settings.TurnPixelsPerDegree, MinPpd, MaxPpd);
    private readonly List<double> _calSamples = new(8);
    private bool _calibrated;
    private double? _beforeTurn;
    private double? _expectedCamera;
    private int _turnsWithoutMotion;
    private int _lastTurn;
    private double? _travelHeading;
    private int _recovery;
    private long _recoveryUntil;
    private long _unorientedAt;
    private long _replanAt;
    private long _brakeUntil;
    private long _forwardSince;
    private bool _passed;
    private double _attemptDistance;
    private bool _moving;
    private long _lastAdvance;
    private WorldPoint? _anchor;

    public void Reset(bool newTarget = false, bool keepMotion = false)
    {
        _path = null;
        _passed = false;
        if (newTarget) _recovery = 0;
        _attemptDistance = 0;
        if (keepMotion) return;
        _previous = _lastForward = null;
        _pulseUntil = _turnUntil = _recoveryUntil = _unorientedAt = _lastAt = _lastProgress = _replanAt = 0;
        _beforeTurn = _travelHeading = _expectedCamera = null;
        _turnsWithoutMotion = 0;
        _speed = settings.MoveMetersPerSecond;
        if (!_calibrated) _pixelsPerDeg = Math.Clamp(settings.TurnPixelsPerDegree, MinPpd, MaxPpd);
        _moving = false;
        _brakeUntil = 0;
        _lastAdvance = 0;
        _anchor = null;
    }

    internal double Speed => Math.Max(_speed, settings.MoveMetersPerSecond);
    internal bool Cruising(long now) => _moving && now < _pulseUntil && now >= _turnUntil &&
        now >= _brakeUntil && now >= _recoveryUntil && _unorientedAt == 0;

    public void Halt(RunContext run, bool worldVisible, bool releaseAll = false)
    {
        if (_moving || releaseAll) run.Release();
        if (_moving)
        {
            if (worldVisible)
            {
                run.Send(new(InputKind.Tap, settings.Bindings["backward"], 55));
                // The marker can turn backwards during braking. Wait for the post-brake observation.
                _brakeUntil = run.NowMs + 320;
                run.Update(run.Live with { Status = "nav.stopping", Prediction = null });
            }
            _lastForward = null;
        }
        _moving = false;
        _pulseUntil = 0;
    }

    private void NewPath(WorldPoint p, WorldPoint target, RunContext run, CancellationToken token,
        WorldPoint? obstacle = null)
    {
        var line = planner.Find(p, target, token, obstacle);
        _path = line.Length > 1 ? new PathCursor(line) : null;
        _replanAt = run.NowMs;
        run.Update(run.Live with { Rejoin = line, Prediction = null });
    }

    public DriveResult Advance(Frame frame, Scene scene, Waypoint target, WorldPoint p, bool canContinue,
        RunContext run, CancellationToken token)
    {
        long now = run.NowMs;
        var goal = target.Position;
        double distance = p.DistanceTo(goal);
        var old = _previous;
        double elapsed = Math.Clamp((frame.CapturedMs - _lastAt) / 1000d, 0, 4);
        double delta = old?.DistanceTo(p) ?? 0;
        if (scene.Flying && target.Travel == Travel.Ground)
        {
            Halt(run, false);
            run.Status("nav.airborne");
            return DriveResult.Reanchor;
        }

        if (!_moving || _anchor == null || _anchor.Value.DistanceTo(p) > 1.6)
        {
            _lastAdvance = now;
            _anchor = p;
        }
        else if (!_passed && distance > target.Radius && now - _lastAdvance > 4300)
            return Recover(p, goal, goal, scene.Flying, run, token);

        double maxStep = 2 + elapsed * Math.Max(_speed, settings.MoveMetersPerSecond) * 2;
        bool reached = planner.Reaches(target, p, old, maxStep);
        bool crossed = reached && target.Kind == WaypointKind.Pass;
        // Keep the measured segment for closely spaced pass points. Never carry it past a stop or bend.
        if (crossed && canContinue && old.HasValue)
        {
            run.Status("nav.passed");
            return DriveResult.Arrived;
        }
        _previous = p;
        _lastAt = frame.CapturedMs;
        _passed |= crossed;
        if (frame.CapturedMs < _brakeUntil) return DriveResult.Moving;
        if (reached || _passed)
        {
            bool needRest = _moving || (!_passed && (old == null || delta > .85));
            Halt(run, true);
            run.Status(needRest ? "nav.stopping" : "nav.arrived");
            if (needRest) return DriveResult.Moving;
            return DriveResult.Arrived;
        }
        if (now < _recoveryUntil) return DriveResult.Moving;
        if (_path == null) NewPath(p, goal, run, token);
        if (_path == null) return DriveResult.NoPath;
        double look = Math.Clamp(_speed * 1.7, 4, 22);
        var aim = _path.Aim(p, look, delta);
        if (!planner.Clear(p, aim) || (_path.Deviation > Math.Max(4, look * .6) && now - _replanAt > 450))
        {
            NewPath(p, goal, run, token);
            if (_path == null) return DriveResult.NoPath;
            aim = _path.Path[1];
            run.Status("nav.rejoin");
        }

        if (_lastForward is { } since && _moving && since.DistanceTo(p) >= 1.4)
        {
            double moved = since.DistanceTo(p);
            double sample = moved * 1000d / Math.Max(1, now - _lastProgress);
            if (sample is > .5 and < 60) _speed = .65 * _speed + .35 * sample;
            _travelHeading = Geometry.Bearing(since, p);
            _turnsWithoutMotion = 0;
            _lastForward = p;
            _lastProgress = now;
            if (distance < _attemptDistance - 2)
            {
                _recovery = 0;
                _attemptDistance = distance;
            }
        }
        if (_moving && now - _lastProgress > 2400)
            return Recover(p, aim, goal, scene.Flying, run, token);

        double near = Math.Max(target.Radius + _speed * 1.2, 6);
        bool precise = distance <= near || aim.DistanceTo(p) < _speed;
        if (_moving && target.Kind != WaypointKind.Pass && precise && now >= _pulseUntil)
        {
            Halt(run, true);
            return DriveResult.Moving;
        }

        if (frame.CapturedMs < _turnUntil) return DriveResult.Moving;
        if (_beforeTurn is { } prior)
        {
            double? afterTurn = scene.CameraDeg ?? (_moving ? scene.HeadingDeg : null);
            if (afterTurn is { } measuredDeg)
            {
                double observed = Geometry.Turn(prior, measuredDeg);
                if (CalibrateYaw(_lastTurn, observed))
                {
                    _expectedCamera = measuredDeg;
                    run.Log.Add("nav.yawCalibrated", $"ppd={_pixelsPerDeg:F2} samples={_calSamples.Count}");
                }
            }
            _beforeTurn = null;
        }
        double? facing = scene.CameraDeg;
        // A terrain edge crossing the translucent cone may jump between two bearings on a stationary frame.
        // Carry the last commanded bearing over a weak cone. Only measured motion can correct it.
        if (_expectedCamera is { } expected)
        {
            if (facing is { } observedCamera && Math.Abs(Geometry.Turn(expected, observedCamera)) < 21)
                _expectedCamera = observedCamera;
            else
            {
                facing = expected;
                // After forward motion settles, the arrow and observed displacement must agree.
                // Do not trust the reversed arrow during a brake or the animation of a turn.
                if (_moving && now - _forwardSince > 950 && now - _turnUntil > 500 &&
                    now - _lastProgress < 420 && _travelHeading is { } travel && scene.HeadingDeg is { } arrow &&
                    Math.Abs(Geometry.Turn(arrow, travel)) < 22)
                    facing = _expectedCamera = arrow;
            }
        }
        else facing = _expectedCamera = facing ?? scene.HeadingDeg ?? _travelHeading;
        if (facing == null)
        {
            if (_unorientedAt == 0) _unorientedAt = now;
            if (now - _unorientedAt < 350) return DriveResult.Moving;
            Halt(run, true);
            run.Status("nav.heading");
            return now - _unorientedAt > 2200 ? DriveResult.Reanchor : DriveResult.Moving;
        }
        _unorientedAt = 0;
        double direction = Geometry.Bearing(p, aim);
        double yaw = Geometry.Turn(facing.Value, direction);
        bool aimed = precise && aim.DistanceTo(goal) < .01 &&
            Geometry.InCorridor(distance, yaw, target.Radius);
        if (!aimed && Math.Abs(yaw) > (precise ? 6 : 12))
        {
            if (_moving && ((precise && target.Kind != WaypointKind.Pass) || Math.Abs(yaw) > 42))
            {
                Halt(run, true);
                return DriveResult.Moving;
            }
            _lastTurn = (int)Math.CopySign(Math.Clamp(Math.Abs(yaw * _pixelsPerDeg), 1, 460), yaw);
            if (++_turnsWithoutMotion > 10)
            {
                Halt(run, true);
                run.Status("nav.heading");
                return DriveResult.Reanchor;
            }
            _beforeTurn = scene.CameraDeg ?? scene.HeadingDeg;
            _expectedCamera = (facing.Value + _lastTurn / _pixelsPerDeg + 360) % 360;
            run.Send(new(InputKind.Turn, Value: _lastTurn));
            _turnUntil = now + 190;
            run.Status("nav.turn");
            return DriveResult.Moving;
        }

        // Inside the approach band, let the bounded pulse run until a measured arrival or expiry.
        if (now < _pulseUntil - (precise ? 0 : 450)) return DriveResult.Moving;
        double duration = Math.Clamp((Math.Min(distance, aim.DistanceTo(p)) - target.Radius * .4) / Math.Max(.5, _speed), .5, 1.5);
        if (!_moving)
        {
            _forwardSince = _lastProgress = now;
            _lastForward = p;
            if (_attemptDistance == 0) _attemptDistance = distance;
        }
        _moving = true;
        _pulseUntil = now + (int)(duration * 1000);
        run.Send(new(InputKind.Hold, settings.Bindings["forward"], (int)(duration * 1000)));
        var prediction = Geometry.Offset(p, direction, Math.Min(duration * _speed, p.DistanceTo(aim)));
        run.Update(run.Live with { Status = "nav.forward", Prediction = [p, prediction] });
        return DriveResult.Moving;
    }

    private DriveResult Recover(WorldPoint p, WorldPoint aim, WorldPoint goal, bool flying, RunContext run, CancellationToken token)
    {
        Halt(run, false);
        _recovery++;
        _lastAdvance = run.NowMs;
        _recoveryUntil = run.NowMs + 680;
        run.Status("nav.stuck");
        if (flying && _recovery <= 2)
        {
            // A cliff can block an otherwise clear 2D route. Release auto-run, then climb in bounded steps.
            run.Send(new(InputKind.Tap, settings.Bindings["backward"], 60));
            int climb = _recovery == 1 ? 620 : 1100;
            run.Send(new(InputKind.Hold, settings.Bindings["jump"], climb));
            _recoveryUntil = run.NowMs + climb + 200;
            _path = null;
            return DriveResult.Moving;
        }
        if (_recovery == 1)
        {
            run.Send(new(InputKind.Hold, settings.Bindings["backward"], 420));
            _path = null;
            return DriveResult.Moving;
        }
        if (_recovery == 2)
        {
            var obstruction = Geometry.Offset(p, Geometry.Bearing(p, aim), 2.6);
            NewPath(p, goal, run, token, obstruction);
            if (_path != null) return DriveResult.Moving;
        }
        return _recovery <= 3 ? DriveResult.Reanchor : DriveResult.Blocked;
    }

    /// <summary>Online robust-median mouse yaw sensitivity self-calibration (pixels per degree).</summary>
    private bool CalibrateYaw(int mouseDx, double observedDeg)
    {
        if (Math.Abs(mouseDx) < 15 || Math.Abs(observedDeg) < 4.0) return false;
        if (Math.Sign(observedDeg) != Math.Sign(mouseDx)) return false;

        double measured = Math.Abs(mouseDx / observedDeg);
        if (!double.IsFinite(measured) || measured < MinPpd || measured > MaxPpd) return false;
        if (_calibrated)
        {
            double ratio = measured / _pixelsPerDeg;
            if (ratio < 0.45 || ratio > 2.2) return false;
        }

        if (_calSamples.Count >= 8) _calSamples.RemoveAt(0);
        _calSamples.Add(measured);

        var sorted = new List<double>(_calSamples);
        sorted.Sort();
        double rawMedian = sorted[sorted.Count / 2];
        double target = rawMedian;
        if (sorted.Count >= 3)
        {
            var inliers = new List<double>(sorted.Count);
            foreach (double v in sorted)
                if (Math.Abs(v - rawMedian) <= 0.25 * rawMedian) inliers.Add(v);
            if (inliers.Count > 0) target = inliers[inliers.Count / 2];
        }

        if (_calSamples.Count == 1)
            _pixelsPerDeg = Math.Clamp(_pixelsPerDeg + 0.75 * (target - _pixelsPerDeg), MinPpd, MaxPpd);
        else if (_calSamples.Count == 2)
        {
            _pixelsPerDeg = Math.Clamp(_pixelsPerDeg + 0.65 * (target - _pixelsPerDeg), MinPpd, MaxPpd);
            _calibrated = true;
        }
        else
        {
            _calibrated = true;
            double blended = _pixelsPerDeg + 0.30 * (target - _pixelsPerDeg);
            _pixelsPerDeg = Math.Clamp(blended,
                Math.Max(MinPpd, _pixelsPerDeg * 0.80),
                Math.Min(MaxPpd, _pixelsPerDeg * 1.20));
        }
        return true;
    }
}
