using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum Arrival { Approaching, Confirmed, Skip, Unavailable }

/// <summary>One destination at a time. A transport request never advances the waypoint itself.</summary>
public sealed class GroundTravel
{
    private readonly GameSession _game;
    private readonly Positioning _position;
    private readonly Movement _movement;
    private readonly GroundPlanner _planner;
    private readonly Route _route;
    private int _index;
    private readonly Waypoint[] _anchors;
    private readonly HashSet<WorldPoint> _used = [];
    private Waypoint? _target;
    private Waypoint? _descentStop;
    private int _continuity;
    private long _noPromptAt;
    private long _lastInteract;
    private long _launchedAt;
    private bool _departureHandled;
    private long? _atOriginSince;
    private bool _reviewing;
    private readonly PatrolRotation _rotation;
    private long _missingFlightAt;
    private readonly VerticalMotion _vertical = new();
    private readonly FlightHeight? _height;
    private double? _launchGround;
    // The nominal plan survives loss of the observed anchor, but never a new launch.
    private double? _plannedZ, _goalZ;
    private long? _dwellStart;
    private int _adjustments;
    private double? _movingLimit;
    private double _ridge, _movingDelta;
    private long _movingStart, _movingEnd, _movingUntil, _switchAfter;
    private bool _checkedLeg;
    private WorldPoint _legStart;
    private bool Spatial => _route.SpatialVersion != null;
    private bool _finishAfterVertical;
    private bool _arrived;
    private bool _lastPoint;
    private int _interactions;
    private int _reanchors;
    private double _best;
    private bool _wasControlling;
    private bool _atDestination;
    private bool _canContinue;
    private bool _localStop;
    private bool _nudged;
    private long _nextNudge;

    private readonly (double TeleportLiftMeters, double GroundAdjustSeconds)? _commandLaunch;

    public GroundTravel(GameSession game, AtlasInfo atlas, Route route) : this(game, atlas, route, null) { }

    // Only generated segments carry signed, stationary hold commands.
    public static GroundTravel ForStationaryCommands(GameSession game, AtlasInfo atlas, Route segment,
        double mountedTeleportLiftMeters, double groundLaunchAdjustSeconds)
    {
        if (segment.SpatialVersion != null || segment.Points.Any(p => p.AltitudeMode != AltitudeMode.Stop))
            throw new DataError("route.flight");
        return new(game, atlas, segment, (Math.Clamp(mountedTeleportLiftMeters, 0, 12),
            double.IsFinite(groundLaunchAdjustSeconds) ? Math.Clamp(groundLaunchAdjustSeconds, -10, 10) : 0));
    }

    private GroundTravel(GameSession game, AtlasInfo atlas, Route route,
        (double TeleportLiftMeters, double GroundAdjustSeconds)? commandLaunch)
    {
        if (commandLaunch == null && route.Flight && route.SpatialVersion != 1)
            throw new DataError("route.spatialVersion");
        _commandLaunch = commandLaunch;
        _game = game;
        _rotation = new(commandLaunch == null && game.Settings.SwitchParty, game.Settings.SwitchSeconds, game.Settings.PartyKeys);
        _position = new Positioning(game);
        if (route.Flight) game.Spatial.Requested |= SpatialFields.Panel;
        _route = route;
        _planner = new GroundPlanner(atlas, route, game.NavMesh);
        _movement = new Movement(game.Settings, _planner, game.Calibration, game.Speed) { Locator = game.Locator };
        _movement.OnRelease = at =>
        {
            EndMovingHold(at);
            _vertical.Interrupt(at);
            _height?.Release(at);
        };
        if (route.Flight && Spatial && game.Settings.PreciseFlight)
            _height = FlightHeight.Attach(game.Spatial, game.Speed);
        _anchors = route.Points.Where(p => p.Teleport.HasValue).DistinctBy(p => p.Teleport).ToArray();
    }

    public void Target(int index, WorldPoint? lastMeasured, bool continuous, bool lastPoint, Waypoint? localStop = null, bool keepMotion = true)
    {
        _vertical.ResetSettling();
        _index = index;
        _nudged = false;
        _localStop = localStop != null;
        var point = localStop ?? _route.Points[index];
        _target = point;
        _descentStop = null;
        _dwellStart = null;
        _adjustments = 0;
        _checkedLeg = false;
        _movingLimit = null;
        _goalZ = point.Vertical?.Absolute(point.Vertical.AboveGround.HasValue ? _game.Spatial.Elevation(point.Position) : null);
        if (index == 0) _plannedZ = null;
        _lastPoint = lastPoint;
        _arrived = _finishAfterVertical = false;
        _used.Clear();
        _reanchors = 0;
        _best = double.PositiveInfinity;
        bool carry = continuous && keepMotion && _canContinue && _wasControlling;
        _canContinue = localStop == null && _route.CanContinueMoving(index);
        _movement.Reset(newTarget: true, keepMotion: carry,
            keepBearing: continuous && keepMotion && _wasControlling && point.Travel == Travel.Air && point.Teleport == null);
        _interactions = 0;
        _atOriginSince = null;
        _reviewing = false;
        _launchedAt = _missingFlightAt = 0;
        _departureHandled = false;
        _lastInteract = _noPromptAt = 0;
        _atDestination = false;
        _wasControlling = carry;
        if (!continuous || point.Teleport != null)
        {
            ResetHeight();
            _game.Scanner?.Reset();
            _position.Reset(point.Teleport, lastMeasured, point, requireTeleport: Spatial && index == 0);
        }
        if (point.Teleport is { } a) _used.Add(a);
        _continuity = _game.Discontinuity;
    }

    public void SeedHeading(double degrees, long capturedMs) => _movement.SeedHeading(degrees, capturedMs);

    private void ResetHeight()
    {
        _vertical.ResetSettling();
        _launchGround = null;
        _height?.Reset();
    }

    private void LogHeight(RunContext run, string reason)
    {
        if (_height == null) return;
        var h = _height.Read(run.NowMs);
        run.Log.Add("nav.flightHeight", $"point={_index + 1} event={reason} mode={h.Mode} z={h.Z:F2} delta={h.DeltaZ:F2} speed={_game.Speed.Effective(run.NowMs):F0}");
    }

    public void Reobserve(long? releasedAt = null)
    {
        _game.Scanner?.Reset();
        _movement.Reset();
        bool restartOrigin = Spatial && _index == 0 && !_departureHandled;
        if (restartOrigin) _launchedAt = 0;
        _position.Reset(_wasControlling && !restartOrigin ? null : _target?.Teleport, departure: _target,
            requireTeleport: restartOrigin);
        _reviewing = false;
        _dwellStart = null;
        _atOriginSince = null;
        _missingFlightAt = 0;
        EndMovingHold(releasedAt ?? Environment.TickCount64);
        _movingLimit = null;
        ResetHeight();
        _vertical.Interrupt(releasedAt ?? Environment.TickCount64);
        _lastInteract = _noPromptAt = 0;
        _wasControlling = _atDestination = false;
        _continuity = _game.Discontinuity;
    }

    public async ValueTask<Arrival> AdvanceAsync(Frame? frame, RunContext run, CancellationToken token)
    {
        var target = _target!;
        if (Spatial && target.Vertical != null && _goalZ == null) return Skip(run, "nav.heightUnavailable");
        var scene = await _game.ObserveAsync(frame, run, token, position: _position,
            lookForInteraction: _atDestination && target.Kind == WaypointKind.Interact)
            .ConfigureAwait(false);
        if (_game.Discontinuity != _continuity)
        {
            _vertical.ResetSettling();
            _launchGround = null;
            // Never replay movement samples or a half-completed interaction after combat or capture loss.
            if (_wasControlling) Reobserve();
            _continuity = _game.Discontinuity;
        }
        if (_game.BlockedReason is { } blocked)
        {
            run.Fail(blocked);
            return Arrival.Unavailable;
        }
        if (scene == null || frame == null)
        {
            EndMovingHold(run.NowMs, run);
            _movement.SuspendFlight();
            return Arrival.Approaching;
        }
        if (_route.Flight && (_game.Spatial.Requested & SpatialFields.Panel) != 0 && _game.IsCurrent(frame))
        {
            // Settle the preceding interval before a new HUD estimate can change its rate.
            _height?.Advance(frame.CapturedMs);
            var (food, sample) = _game.Hud.Observe(frame, scene, token, calibrating: true,
                cruising: _movement.Cruising(run.NowMs) && !_reviewing, lightEffect: _rotation.LightEffect(frame.CapturedMs));
            if (food is { } ratio) _game.Speed.Food(ratio);
            if (sample is { } p && _game.Speed.Observe(p.At, p.Speed, DateTimeOffset.UtcNow))
                run.Log.Add("nav.flightSpeed", $"panel={p.Speed} base={_game.Speed.Estimate?.Base} stacking={_game.Speed.Estimate?.Stacking}");
        }

        if (_lastInteract != 0 && _atDestination && scene.Page == "ap.world" &&
            !scene.Hits.ContainsKey("interact") && run.NowMs - _lastInteract < 4500)
        {
            run.Status("nav.interacted");
            return Arrival.Confirmed;
        }
        if (scene.Page != "ap.world" && _wasControlling)
        {
            _movement.Halt(run, false);
            Reobserve();
        }
        var state = _position.Observe(frame, scene, run, token, _rotation.MapGrace(run.NowMs), panelHandled: _route.Flight);
        if (scene.Page != "ap.world" || _position.InMap) _vertical.ResetSettling();
        bool current = _game.IsCurrent(frame);
        if (state != LocationState.Measured || !current)
        {
            EndMovingHold(run.NowMs, run);
            _movement.SuspendFlight();
            if (Spatial && _vertical.Pending && !_vertical.Ascending && _atDestination)
            {
                _movement.Halt(run, scene.Page == "ap.world", releaseAll: true);
                _atDestination = false;
            }
        }
        if (!current) return Arrival.Approaching;
        if (state == LocationState.Unavailable) return Recovery(run, "nav.locationFailed");
        if (state == LocationState.Observing)
        {
            _dwellStart = null;
            // Relocation owns the map round trip. Its transition frames must not reset the
            // search seed and retry count through Reobserve on the next discontinuity.
            if (_position.InMap) _wasControlling = false;
            if (_position.InMap || (_position.Failures >= 2 && !_rotation.FlightGrace(run.NowMs)))
            {
                // Invalidate before any blind nudge, even if XY returns within one second.
                // Keep the planned Z and outstanding timed budget until a new launch/teleport.
                if (_height is { Calibrated: true })
                {
                    ResetHeight();
                    LogHeight(run, "positionLost");
                }
                if (_reviewing) _game.Scanner?.Reset();
                _reviewing = false;
                // Only interrupt vertical hold when keys are actually released on map entry or sustained signal loss;
                // waiting for the next capture frame must keep tracking the active hold pulse.
                bool releaseVertical = _vertical.Pending;
                if (releaseVertical) _vertical.Interrupt(run.NowMs);
                _movement.Halt(run, scene.Page == "ap.world", releaseAll: releaseVertical);
                if (!_position.InMap && !_arrived && !_finishAfterVertical && !_localStop && !_vertical.Settling(run.NowMs) &&
                    _position.RecoveryPoint is { } measured)
                    TryNudge(scene, run, target, measured);
            }
            return Arrival.Approaching;
        }
        _wasControlling = true;
        var here = _position.Position;
        double remaining = here.DistanceTo(target.Position);
        bool inRadius = remaining <= target.Radius;
        if (Spatial && !inRadius)
        {
            _dwellStart = null;
            // OnRelease charges only the elapsed pulse. Leave the rest queued while returning.
            if (_descentStop != null && _atDestination && _vertical.Pending && !_vertical.Ascending)
                _movement.Halt(run, true, releaseAll: true);
            _atDestination = false;
        }
        if (!_arrived && !_finishAfterVertical && !_rotation.LightEffect(frame.CapturedMs) &&
            _game.Scanner?.Scan(frame, scene, here, run) == true)
        {
            // Brake once. Releasing again on each frame could cut the reverse tap short.
            if (!_reviewing)
            {
                _movement.Halt(run, true, releaseAll: true);
                _reviewing = true;
            }
            run.Status("discovery.review");
            return Arrival.Approaching;
        }
        if (_reviewing)
        {
            _reviewing = false;
            _movement.Reset();
        }
        if ((_vertical.Pending || _descentStop != null || target.Travel == Travel.Air || _arrived && target.Kind == WaypointKind.Takeoff)
            && !scene.Flying && !_rotation.FlightGrace(frame.CapturedMs))
        {
            _dwellStart = null;
            _movement.Halt(run, true, releaseAll: Spatial && _vertical.Pending);
            _movement.SuspendFlight();
            if (_missingFlightAt == 0)
            {
                _missingFlightAt = run.NowMs;
                ResetHeight();
            }
            run.Status("nav.checkFlight");
            return run.NowMs - _missingFlightAt < 1800 ? Arrival.Approaching : Skip(run, "nav.flightLost");
        }
        _missingFlightAt = 0;
        if (Spatial && _vertical.Pending && _game.Settings.PreciseFlight && _goalZ is double goal &&
            _height?.Read(run.NowMs).Z is double z && (_vertical.Ascending ? z >= goal : z <= goal))
        {
            // Halt interrupts the pulse. Only a hold actually scheduled needs settling.
            long? pulseEnd = _vertical.PulseEnd;
            _movement.Halt(run, true, releaseAll: true);
            _vertical.Complete(pulseEnd is long end ? Math.Min(end, run.NowMs) : null);
        }
        if (_vertical.Pending && (!Spatial || _vertical.Ascending || inRadius && _atDestination))
        {
            long at = run.NowMs;
            int ms = _vertical.Pulse(at);
            if (ms > 0)
            {
                _movement.StationaryFlight(frame, scene, here, run);
                run.Send(new(InputKind.Hold, _game.Settings.Bindings[_vertical.Ascending ? "jump" : "descend"], ms));
                if (!_movement.Recovering)
                    _height?.Hold(at, ms, _vertical.Ascending ? VerticalDirection.Up : VerticalDirection.Down, AltitudeMode.Stop);
                run.Status(_vertical.Ascending ? "nav.ascend" : "nav.descend");
                return Arrival.Approaching;
            }
            else
            {
                _height?.Release(at);
                LogHeight(run, "end");
            }
        }
        if (_vertical.Settling(run.NowMs)) return Arrival.Approaching;
        if (_finishAfterVertical) return Arrival.Confirmed;
        if (_arrived) return FinishFlight(target, run);

        if (target.Kind == WaypointKind.Takeoff && _descentStop == null)
        {
            if (remaining > target.Radius)
            {
                return Skip(run, "nav.originFar");
            }
            if (scene.Flying)
            {
                run.Status("nav.flying");
                bool compensate = !_departureHandled && _launchedAt == 0 && _position.Teleported && _index == 0;
                bool groundLaunch = !_departureHandled && _launchedAt != 0;
                if (compensate && Spatial)
                {
                    double? floor = _game.Spatial.Elevation(here);
                    _height?.Launch(floor, _game.Settings.AirTeleportRise);
                    _plannedZ = floor + _game.Settings.AirTeleportRise;
                    LogHeight(run, "airTeleport");
                }
                else if (groundLaunch)
                {
                    _game.Speed.Launch(_launchedAt);
                    if (frame.CapturedMs - _launchedAt is >= 0 and <= 3500)
                    {
                        _height?.Launch(_launchGround, _game.Settings.TakeoffRise);
                        _plannedZ = _launchGround + _game.Settings.TakeoffRise;
                    }
                    _launchGround = null;
                    LogHeight(run, "launch");
                }
                _departureHandled = true;
                if (Spatial)
                {
                    if (_plannedZ is not double origin) return Skip(run, "nav.heightUnavailable");
                    // With no explicit departure target, match a normal takeoff after an airborne teleport.
                    _goalZ ??= origin + (compensate ? 3 : 0);
                    _arrived = true;
                    return AdjustSpatial(run, target) ?? Arrival.Confirmed;
                }
                if (_commandLaunch is not { } launch) return Arrival.Confirmed;
                double adjustment = groundLaunch && _index == 0 && Math.Abs(launch.GroundAdjustSeconds) >= 0.05
                    ? launch.GroundAdjustSeconds : 0;
                double lift = compensate ? launch.TeleportLiftMeters : 0;
                if (adjustment != 0 || lift > 0 && target.AltitudeSeconds < 0)
                {
                    // Apply departure correction separately before an opposite command.
                    _movement.Halt(run, true);
                    _arrived = true;
                    StartStationaryHold(adjustment, run, lift);
                    return Arrival.Approaching;
                }
                return FinishFlight(target, run, lift);
            }
            if (_launchedAt != 0)
                return run.NowMs - _launchedAt < 3500 ? Arrival.Approaching : Skip(run, "nav.launchFailed");
            _atOriginSince ??= run.NowMs;
            // The mounted and flight indicators can lag the first world frame after teleportation.
            long stable = run.NowMs - _atOriginSince.Value;
            if (stable < 450 || scene.Mounted && stable < 1800)
            {
                run.Status("nav.checkFlight");
                return Arrival.Approaching;
            }
            if (scene.Mounted) return Skip(run, "nav.stillMounted");
            run.Status("nav.takeoff");
            double? ground = Spatial ? _game.Spatial.Elevation(here) : null;
            if (Spatial && ground == null) return Skip(run, "nav.heightUnavailable");
            _launchedAt = run.NowMs;
            for (int press = 0; press < 3; press++)
            {
                if (press != 0) await Task.Delay(Base.TakeoffTiming.IntervalMs, token).ConfigureAwait(false);
                if (!_game.IsCurrent(frame) || !_game.Foreground) return Arrival.Approaching;
                int duration = press < 2 ? Base.TakeoffTiming.TapMs : Base.TakeoffTiming.HoldMs;
                _game.Act(run, scene, new(InputKind.Tap, _game.Settings.Bindings["jump"], duration), 650);
            }
            _launchGround = ground;
            return Arrival.Approaching;
        }
        // Only overlap the part of the change that clears the sampled terrain.
        if (Spatial && !_vertical.Pending && !_movement.Recovering)
        {
            if (!_checkedLeg) CheckLeg(target, here, run.NowMs);
            if (_movingLimit != null && !OnLeg(here, target.Position))
            {
                EndMovingHold(run.NowMs, run);
                _movingLimit = null;
            }
            if (_movingLimit == null && AdjustSpatial(run, target, climbOnly: true) is { } adjusting) return adjusting;
            if (_movingLimit != null && _movingUntil == 0 && ReferenceZ(run.NowMs) is double level && level < _ridge &&
                _goalZ > level && AdjustSpatial(run, target, climbOnly: true, intermediate: _ridge) is { } preclimb)
                return preclimb;
        }
        if (remaining + 2 < _best)
        {
            if (double.IsFinite(_best)) _reanchors = 0;
            _best = remaining;
        }
        var result = _movement.Advance(frame, scene, _descentStop ?? target, here, _canContinue, run, token);
        if (_movingLimit != null)
        {
            if (result == DriveResult.Moving && !_movement.Recovering && scene.Flying && !inRadius &&
                _game.Foreground && _game.IsCurrent(frame))
                MoveVertically(run, target);
            else
            {
                EndMovingHold(run.NowMs, run);
                _movingLimit = null;
            }
        }
        if (result != DriveResult.Arrived) _dwellStart = null;
        if (_height != null && (_movement.Recovering || result is DriveResult.Blocked or DriveResult.Reanchor or DriveResult.Replanning or DriveResult.TimedOut))
        {
            if (_height.Calibrated) LogHeight(run, "blocked");
            ResetHeight();
        }
        if (result == DriveResult.Moving && !_movement.Recovering && _game.Foreground && _game.IsCurrent(frame))
            _rotation.Tick(run, scene, target, remaining, _movement.Speed, _movement.Cruising(run.NowMs),
                _vertical.BlocksParty(frame.CapturedMs) || frame.CapturedMs < _switchAfter);
        switch (result)
        {
            case DriveResult.Arrived:
                _atDestination = true;
                if (Spatial)
                {
                    // A later drift must retain the steering budget left before descent or dwell.
                    _movement.SuspendFlight();
                    if (_vertical.Pending) return Arrival.Approaching;
                    if (AdjustSpatial(run, target) is { } adjustingAtPoint) return adjustingAtPoint;
                    if (target.DwellSeconds is > 0)
                    {
                        _dwellStart ??= run.NowMs;
                        if (run.NowMs - _dwellStart < target.DwellSeconds * 1000)
                        {
                            run.Status("nav.spatialDwell");
                            return Arrival.Approaching;
                        }
                    }
                }
                if (Spatial && _lastPoint && !_localStop && !_route.Loop && _game.Settings.SwitchParty && target.Kind == WaypointKind.Stop &&
                    target.Travel == Travel.Air && !_vertical.Pending &&
                    _game.Scanner is { Disabled: false } scanner && scene.Page == "ap.world" &&
                    scene.Overlay == null && !scene.InCombat && (scene.Flying || _rotation.Finishing) && _game.Foreground)
                {
                    if (!_game.IsCurrent(frame) || _vertical.BlocksParty(frame.CapturedMs) || frame.CapturedMs < _switchAfter) return Arrival.Approaching;
                    if (!_rotation.Finish(run.NowMs, frame.CapturedMs, scene.FrameId, here,
                            scanner.ScannedFrame == frame.Sequence, out var tap))
                    {
                        if (tap is { } action)
                        {
                            run.Send(action);
                            run.MarkPulse();
                            run.Log.Add("nav.switchParty", action.Key);
                        }
                        run.Status("nav.switchParty");
                        return Arrival.Approaching;
                    }
                }
                if (target.Travel == Travel.Air) return FinishFlight(target, run);
                if (target.Kind != WaypointKind.Interact) return Arrival.Confirmed;
                return Interact(scene, run);
            case DriveResult.NoPath:
                return Recovery(run, "nav.gap", target.Travel == Travel.Air);
            case DriveResult.TimedOut:
                return Skip(run, "nav.flightTimeout");
            case DriveResult.Blocked:
            case DriveResult.Reanchor:
                return Recovery(run, "nav.reanchor", target.Travel == Travel.Air);
            default:
                _atDestination = false;
                return Arrival.Approaching;
        }
    }

    // Only a recent measured map marker may authorize this probe. It never advances a waypoint.
    private void TryNudge(Scene scene, RunContext run, Waypoint target, WorldPoint measured)
    {
        if (_nudged || run.NowMs < _nextNudge || !_game.Foreground || target.Travel != Travel.Air ||
            scene.CameraDeg is not { } camera || scene.HeadingDeg is not { } heading) return;
        double bearing = Geometry.Bearing(measured, target.Position);
        double clearance = Math.Max(12, _movement.Speed * 1.5);
        if (measured.DistanceTo(target.Position) <= target.Radius + clearance ||
            Math.Abs(Geometry.Turn(camera, bearing)) > 12 || Math.Abs(Geometry.Turn(heading, bearing)) > 12 ||
            !_planner.Clear(measured, Geometry.Offset(measured, camera, clearance))) return;
        _nudged = true;
        _nextNudge = run.NowMs + 15000;
        _game.Act(run, scene, new(InputKind.Hold, _game.Settings.Bindings["forward"], 400), 600);
        run.Status("nav.nudge");
        run.Log.Add("nav.nudge", $"point={_index + 1} heading={heading:F1} camera={camera:F1}");
    }

    private double? ReferenceZ(long now) => (_game.Settings.PreciseFlight ? _height?.Read(now).Z : null) ?? _plannedZ;

    private void CheckLeg(Waypoint target, WorldPoint here, long now)
    {
        _checkedLeg = true;
        if (_index == 0 || _localStop || target.StationaryAltitude || target.Vertical is not { } vertical ||
            _goalZ is not double goal || ReferenceZ(now) is not double start || Math.Abs(goal - start) <= vertical.Tolerance) return;
        double distance = here.DistanceTo(target.Position);
        if (distance < target.Radius + 5 || distance > 1280) return;
        if (_game.Spatial.Peak(here, target.Position) is not double peak) return;
        _legStart = here;
        _ridge = peak + 6;
        _movingLimit = VerticalMotion.MovingLimit(start, goal, peak, vertical.Tolerance);
        // Keep the measured arrival gate until the moving action has fully covered the leg.
        if (_movingLimit != null)
        {
            _descentStop = target with { Kind = WaypointKind.Stop };
            _canContinue = false;
        }
    }

    private bool OnLeg(WorldPoint here, WorldPoint end)
    {
        double dx = end.X - _legStart.X, dy = end.Y - _legStart.Y;
        double x = here.X - _legStart.X, y = here.Y - _legStart.Y;
        double t = Math.Clamp((x * dx + y * dy) / (dx * dx + dy * dy), 0, 1);
        return Math.Pow(x - dx * t, 2) + Math.Pow(y - dy * t, 2) <= 25;
    }

    // One fixed-time moving action per leg. Never let a vertical key outlive forward input.
    private void MoveVertically(RunContext run, Waypoint target)
    {
        long now = run.NowMs;
        int lease = _movement.ForwardLease(now);
        if (_movingLimit is not double limit || ReferenceZ(now) is not double start) return;
        if (_movingUntil == 0)
        {
            if (lease == 0 || !_movement.Cruising(now)) return;
            _movingDelta = limit - start;
            if (Math.Abs(_movingDelta) <= target.Vertical!.Tolerance ||
                _game.Speed.DurationForDistance(_movingDelta, AltitudeMode.Smooth, now) is not double seconds)
            {
                _movingLimit = null;
                return;
            }
            _movingStart = now;
            _movingEnd = now + (long)Math.Round(Math.Abs(seconds) * 1000);
            run.Log.Add("nav.flightHold", $"point={_index + 1} mode=Smooth precise={_game.Settings.PreciseFlight && _height?.Calibrated == true} target={limit:F2} delta={_movingDelta:F2} hold={seconds:F3}s");
        }
        else if (lease == 0 || now > _movingUntil || now >= _movingEnd || (_movingDelta > 0 ? start >= limit : start <= limit))
        {
            EndMovingHold(now, run);
            return;
        }
        int ms = (int)Math.Min(lease, _movingEnd - now);
        bool up = _movingDelta > 0;
        _movingUntil = now + ms;
        _switchAfter = _movingUntil + 400;
        run.Send(new(InputKind.Hold, _game.Settings.Bindings[up ? "jump" : "descend"], ms));
        _height?.Hold(now, ms, up ? VerticalDirection.Up : VerticalDirection.Down, AltitudeMode.Smooth);
    }

    private void EndMovingHold(long now, RunContext? run = null)
    {
        if (_movingUntil == 0) return;
        bool up = _movingDelta > 0;
        if (now < _movingUntil) run?.Send(new(InputKind.Release, _game.Settings.Bindings[up ? "jump" : "descend"]));
        long end = Math.Min(now, _movingUntil);
        _height?.Release(end);
        // Fast mode uses the scheduled budget, never the live altimeter. Charge only the consumed portion.
        _plannedZ += FlightSpeed.MovingBudget(_movingDelta, _movingEnd - _movingStart, end - _movingStart);
        _movingUntil = 0;
        _movingLimit = null;
        if (end >= _movingEnd && _target is { Kind: WaypointKind.Pass, Vertical: { } vertical } &&
            _goalZ is double goal && ReferenceZ(end) is double level && Math.Abs(goal - level) <= vertical.Tolerance)
        {
            _descentStop = null;
            _canContinue = _route.CanContinueMoving(_index);
        }
    }

    // Null means within tolerance. A timed leg advances its nominal reference only once;
    // precise mode can make bounded corrections while the predicted reference is continuous.
    private Arrival? AdjustSpatial(RunContext run, Waypoint point, bool climbOnly = false, double? intermediate = null)
    {
        long now = run.NowMs;
        double? predicted = _game.Settings.PreciseFlight ? _height?.Read(now).Z : null;
        if ((intermediate ?? _goalZ) is not double goal || (predicted ?? _plannedZ) is not double start)
            return Skip(run, "nav.heightUnavailable");
        double delta = goal - start;
        double tolerance = intermediate.HasValue ? .1 : point.Vertical?.Tolerance ?? .1;
        if (delta < -tolerance)
        {
            // Require a measured stop even on a straight pass. A launched origin is now approached in air.
            if (_descentStop == null)
            {
                _descentStop = point with { Kind = WaypointKind.Stop, Travel = Travel.Air };
                _canContinue = _arrived = _atDestination = false;
            }
            if (climbOnly) return null;
            if (!_atDestination || _position.Position.DistanceTo(point.Position) > point.Radius)
                return Arrival.Approaching;
        }
        if (VerticalMotion.Plan(_game.Speed, now, delta, tolerance, _adjustments, climbOnly) is not double seconds)
            return Skip(run, "nav.heightUnavailable");
        if (seconds == 0) return null;
        _movement.Halt(run, true);
        _dwellStart = null;
        _vertical.Start(seconds);
        _plannedZ = goal;
        _adjustments++;
        run.Log.Add("nav.flightHold", $"point={_index + 1} mode=Stop precise={predicted.HasValue} target={goal:F2} delta={delta:F2} hold={seconds:F3}s");
        return Arrival.Approaching;
    }

    private void StartStationaryHold(double seconds, RunContext run, double extra)
    {
        long at = run.NowMs;
        double hold = _game.Speed.Duration(seconds, AltitudeMode.Stop, at, extra);
        _vertical.Start(hold);
        run.Log.Add("nav.flightHold", $"point={_index + 1} mode=Stop speed={_game.Speed.Effective(at):F0} ref={seconds:F3}s hold={hold:F3}s extra={extra:F1}m");
    }

    private Arrival FinishFlight(Waypoint point, RunContext run, double extra = 0)
    {
        if (Spatial) return AdjustSpatial(run, point) ?? Arrival.Confirmed;
        if (_commandLaunch == null || point.AltitudeSeconds == 0 && extra == 0) return Arrival.Confirmed;
        _movement.Halt(run, true);
        StartStationaryHold(point.AltitudeSeconds, run, extra);
        _finishAfterVertical = true;
        return Arrival.Approaching;
    }

    private Arrival Interact(Scene scene, RunContext run)
    {
        if (_lastInteract > 0 && run.NowMs - _lastInteract < 1600) return Arrival.Approaching;
        if (scene.Hits.ContainsKey("interact") && _interactions < 3)
        {
            _game.Key(run, scene, "interact", 350);
            _lastInteract = run.NowMs;
            _interactions++;
            run.Status("nav.interacting");
            return Arrival.Approaching;
        }
        _noPromptAt = _noPromptAt == 0 ? run.NowMs : _noPromptAt;
        if (run.NowMs - _noPromptAt < 3000) return Arrival.Approaching;
        return Skip(run, "nav.noInteraction");
    }

    private Arrival Skip(RunContext run, string reason)
    {
        run.Fail(reason);
        return _route.Flight ? Arrival.Unavailable : Arrival.Skip;
    }

    private Arrival Recovery(RunContext run, string reason, bool flying = false)
    {
        _movement.Halt(run, flying || reason == "nav.gap", releaseAll: true);
        string failure = reason == "nav.reanchor" ? "nav.stalled" : reason;
        if (_target is { Travel: Travel.Air })
        {
            // Movement has already tried local avoidance. Re-register here without teleporting to the start.
            if (_reanchors == 0)
            {
                _reanchors++;
                Reobserve();
                run.Status("nav.relocate");
                return Arrival.Approaching;
            }
            if (flying && _descentStop == null && !_vertical.Pending && _planner.CanRejoinFlight(_route, _index, _position.Position))
            {
                _movement.Reset();
                run.Fail(failure);
                return Arrival.Skip;
            }
            return Skip(run, failure);
        }
        if (_target is { Kind: WaypointKind.Takeoff } || _reanchors >= 2) return Skip(run, failure);
        run.Log.Add(reason);
        _reanchors++;
        var nearest = _localStop ? null : _anchors.Where(p => !_used.Contains(p.Teleport!.Value))
            .MinBy(p => p.Teleport!.Value.DistanceTo(_target!.Position));
        if (nearest?.Teleport is { } anchor) _used.Add(anchor);
        _position.Reset(nearest?.Teleport, departure: nearest);
        _movement.Reset();
        _wasControlling = false;
        return Arrival.Approaching;
    }
}
