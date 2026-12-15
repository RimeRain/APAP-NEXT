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
    private double _speed = settings.MoveMetersPerSecond;
    private double _pixelsPerDeg = settings.TurnPixelsPerDegree;
    private double? _beforeTurn;
    private int _lastTurn;
    private double? _travelHeading;
    private int _recovery;
    private long _recoveryUntil;
    private long _unorientedAt;
    private long _replanAt;
    private bool _braking;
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
        _beforeTurn = _travelHeading = null;
        _speed = settings.MoveMetersPerSecond;
        _pixelsPerDeg = settings.TurnPixelsPerDegree;
        _moving = _braking = false;
        _lastAdvance = 0;
        _anchor = null;
    }

    public void Halt(RunContext run, bool worldVisible)
    {
        if (_moving)
        {
            run.Release();
            if (worldVisible) run.Send(new(InputKind.Tap, settings.Bindings["backward"], 75));
            _braking = worldVisible;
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
        if (scene.Flying)
        {
            Halt(run, false);
            run.Status("nav.airborne");
            return DriveResult.Reanchor;
        }

        if (_anchor == null || _anchor.Value.DistanceTo(p) > 1.6)
        {
            _lastAdvance = now;
            _anchor = p;
        }
        else if (!_passed && distance > target.Radius && now - _lastAdvance > 4300)
            return Recover(p, goal, goal, run, token);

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
        if (reached || _passed)
        {
            bool needRest = _moving || (!_passed && (old == null || delta > .85));
            Halt(run, true);
            run.Status(needRest ? "nav.stopping" : "nav.arrived");
            if (needRest) return DriveResult.Moving;
            return DriveResult.Arrived;
        }
        if (_braking)
        {
            _braking = false;
            if (delta > 1) return DriveResult.Moving;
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
            _lastForward = p;
            _lastProgress = now;
            if (distance < _attemptDistance - 2)
            {
                _recovery = 0;
                _attemptDistance = distance;
            }
        }
        if (_moving && now - _lastProgress > 2400)
            return Recover(p, aim, goal, run, token);

        double? facing = scene.CameraDeg ?? scene.HeadingDeg ?? _travelHeading;
        if (facing == null)
        {
            Halt(run, true);
            if (_unorientedAt == 0) _unorientedAt = now;
            run.Status("nav.heading");
            return now - _unorientedAt > 2200 ? DriveResult.Reanchor : DriveResult.Moving;
        }
        _unorientedAt = 0;
        if (now < _turnUntil) return DriveResult.Moving;
        if (_beforeTurn is { } prior && scene.CameraDeg.HasValue)
        {
            double observed = Geometry.Turn(prior, scene.CameraDeg.Value);
            if (Math.Abs(observed) > 2 && Math.Sign(observed) == Math.Sign(_lastTurn))
            {
                double scale = _lastTurn / observed;
                if (scale is > .1 and < 100) _pixelsPerDeg = .75 * _pixelsPerDeg + .25 * scale;
            }
            _beforeTurn = null;
        }
        double direction = Geometry.Bearing(p, aim);
        double yaw = Geometry.Turn(facing.Value, direction);
        double near = Math.Max(target.Radius + _speed * 1.2, 6);
        bool precise = distance <= near || aim.DistanceTo(p) < _speed;
        if (Math.Abs(yaw) > (precise ? 6 : 12))
        {
            if (precise || Math.Abs(yaw) > 42) Halt(run, true);
            _lastTurn = (int)Math.CopySign(Math.Clamp(Math.Abs(yaw * _pixelsPerDeg), 1, 460), yaw);
            _beforeTurn = scene.CameraDeg;
            run.Send(new(InputKind.Turn, Value: _lastTurn));
            _turnUntil = now + 165;
            run.Status("nav.turn");
            return DriveResult.Moving;
        }

        // One bounded pulse near a stop. When its inertia could cross the target, brake and remeasure.
        if (_moving && target.Kind != WaypointKind.Pass &&
            (distance < target.Radius + .23 * _speed || (precise && now >= _pulseUntil)))
        {
            Halt(run, true);
            run.Status("nav.stopping");
            return DriveResult.Moving;
        }
        if (now < _pulseUntil - (precise ? 0 : 180)) return DriveResult.Moving;
        double duration = Math.Clamp((Math.Min(distance, aim.DistanceTo(p)) - target.Radius * .4) / Math.Max(.5, _speed), .5, 1.5);
        if (!_moving)
        {
            _lastProgress = now;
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

    private DriveResult Recover(WorldPoint p, WorldPoint aim, WorldPoint goal, RunContext run, CancellationToken token)
    {
        Halt(run, false);
        _recovery++;
        _lastAdvance = run.NowMs;
        _recoveryUntil = run.NowMs + 680;
        run.Status("nav.stuck");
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
}
