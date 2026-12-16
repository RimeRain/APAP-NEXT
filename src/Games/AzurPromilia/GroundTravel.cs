using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum Arrival { Approaching, Confirmed, Skip }

/// <summary>One destination at a time. A transport request never advances the waypoint itself.</summary>
public sealed class GroundTravel
{
    private readonly GameSession _game;
    private readonly Positioning _position;
    private readonly Movement _movement;
    private readonly WorldPoint[] _anchors;
    private readonly HashSet<WorldPoint> _used = [];
    private Waypoint? _target;
    private int _continuity;
    private long _noPromptAt;
    private long _lastInteract;
    private long _launchedAt;
    private long _landingAt;
    private long? _atOriginSince;
    private bool _reviewing;
    private readonly PatrolRotation _rotation;
    private long _missingFlightAt;
    private readonly VerticalMotion _vertical = new();
    private bool _finishAfterVertical;
    private bool _arrived;
    private bool _lastPoint;
    private int _interactions;
    private int _reanchors;
    private int _headingFallbacks;
    private double? _carryHeading;
    private double _best;
    private bool _wasControlling;
    private bool _atDestination;
    private bool _canContinue;

    public GroundTravel(GameSession game, AtlasInfo atlas, Route route)
    {
        _game = game;
        _rotation = new(game.Settings.SwitchParty, game.Settings.SwitchSeconds, game.Settings.PartyKeys);
        _position = new Positioning(game);
        _movement = new Movement(game.Settings, new GroundPlanner(atlas, route, game.NavMask));
        _anchors = route.Points.Where(p => p.Teleport.HasValue).Select(p => p.Teleport!.Value).Distinct().ToArray();
    }

    public double? CalibratedTurnPixelsPerDegree =>
        _movement.IsSensitivityCalibrated ? _movement.LearnedPixelsPerDegree : null;

    public void Target(Waypoint point, WorldPoint? lastMeasured, bool continuous, bool canContinue, bool lastPoint = false)
    {
        _target = point;
        _lastPoint = lastPoint;
        _arrived = _finishAfterVertical = false;
        _used.Clear();
        _reanchors = 0;
        _headingFallbacks = 0;
        _best = double.PositiveInfinity;
        bool carry = continuous && _canContinue && _wasControlling;
        double? carriedHeading = continuous && _wasControlling ? _carryHeading : null;
        _carryHeading = null;
        _canContinue = canContinue;
        _movement.Reset(newTarget: true, keepMotion: carry);
        if (carriedHeading is { } seed) _movement.SeedHeading(seed);
        _interactions = 0;
        _atOriginSince = null;
        _reviewing = false;
        _launchedAt = _landingAt = _missingFlightAt = 0;
        _lastInteract = _noPromptAt = 0;
        _atDestination = false;
        _wasControlling = carry;
        if (!continuous || point.Teleport != null)
        {
            _game.Scanner?.Reset();
            _position.Reset(point.Teleport, lastMeasured, point);
        }
        if (point.Teleport is { } a) _used.Add(a);
        _continuity = _game.Discontinuity;
    }

    public void Reobserve()
    {
        var preservedSeed = _position.LastPosition ?? _position.MapSeed;
        _game.Scanner?.Reset();
        _movement.Reset();
        _position.Reset(_wasControlling ? null : _target?.Teleport, hint: preservedSeed, departure: _target);
        _reviewing = false;
        _atOriginSince = null;
        _landingAt = 0;
        _headingFallbacks = 0;
        _carryHeading = null;
        _vertical.Interrupt();
        _lastInteract = _noPromptAt = 0;
        _wasControlling = _atDestination = false;
        _continuity = _game.Discontinuity;
    }

    public async ValueTask<Arrival> AdvanceAsync(Frame? frame, RunContext run, CancellationToken token)
    {
        var target = _target!;
        var scene = await _game.ObserveAsync(frame, run, token, acceptTeleport: _position.AwaitingDetail,
            lookForInteraction: _atDestination && target.Kind == WaypointKind.Interact, seekMap: _position.InMap,
            inTransit: _position.InTransit(run.NowMs), bossDetail: _position.ReadingBoss)
            .ConfigureAwait(false);
        if (_game.Discontinuity != _continuity)
        {
            // Never replay movement samples or a half-completed interaction after combat or capture loss,
            // but do not wipe an active map relocate/heading session on transient map-open fade frames.
            if (_position.InMap)
            {
                _movement.Reset();
                _vertical.Interrupt();
            }
            else if (_wasControlling) Reobserve();
            _continuity = _game.Discontinuity;
        }
        if (scene is { Page: "ap.world", Overlay: null } && _rotation.Settling(run.NowMs) &&
            (!scene.Flying || _vertical.Pending)) return Arrival.Approaching;
        if (scene == null || frame == null || !scene.Flying || scene.Page != "ap.world")
            _vertical.Interrupt();
        if (scene == null || frame == null) return Arrival.Approaching;

        if (_lastInteract != 0 && _atDestination && scene.Page == "ap.world" &&
            !scene.Hits.ContainsKey("interact") && run.NowMs - _lastInteract < 4500)
        {
            run.Status("nav.interacted");
            return Arrival.Confirmed;
        }
        if (scene.Page != "ap.world" && _wasControlling && !_position.InMap)
        {
            _movement.Halt(run, false);
            Reobserve();
        }
        var state = _position.Observe(frame, scene, run, token, _rotation.MapGrace(run.NowMs));
        if (!_game.IsCurrent(frame)) return Arrival.Approaching;
        if (state == LocationState.Unavailable) return Recovery(run, "nav.locationFailed");
        if (state == LocationState.Observing)
        {
            _vertical.Interrupt();
            if (_position.Failures >= 2 || _position.InMap)
            {
                if (_reviewing) _game.Scanner?.Reset();
                _reviewing = false;
                _movement.Halt(run, scene.Page == "ap.world");
            }
            return Arrival.Approaching;
        }
        _wasControlling = true;
        if (_position.ConsumeHeadingSeed() is { } seededHeading)
        {
            _movement.SeedHeading(seededHeading);
            if (target.Kind == WaypointKind.Takeoff) _carryHeading = seededHeading;
        }
        var here = _position.Position;
        if (!_arrived && !_finishAfterVertical && !_rotation.LightEffect(frame.CapturedMs) &&
            _game.Scanner?.Scan(frame, scene, here, run) == true)
        {
            // Brake once. Releasing again on each frame could cut the reverse tap short.
            if (!_reviewing)
            {
                _vertical.Interrupt();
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
        double remaining = here.DistanceTo(target.Position);
        if (target.Kind == WaypointKind.Land && _landingAt != 0)
        {
            if (!scene.Flying)
            {
                run.Status("nav.landed");
                return Arrival.Confirmed;
            }
            if (run.NowMs - _landingAt >= 12000) return Skip(run, "nav.landFailed");
            run.Send(new(InputKind.Hold, _game.Settings.Bindings["descend"], 350));
            run.Status("nav.land");
            return Arrival.Approaching;
        }
        if ((_vertical.Pending || target.Travel == Travel.Air || _arrived && target.Kind == WaypointKind.Takeoff)
            && !scene.Flying)
        {
            _movement.Halt(run, true);
            if (_missingFlightAt == 0) _missingFlightAt = run.NowMs;
            run.Status("nav.checkFlight");
            return run.NowMs - _missingFlightAt < 1800 ? Arrival.Approaching : Skip(run, "nav.flightLost");
        }
        _missingFlightAt = 0;
        if (_vertical.Pending)
        {
            int ms = _vertical.Pulse(run.NowMs);
            if (ms > 0)
            {
                run.Send(new(InputKind.Hold, _game.Settings.Bindings[_vertical.Ascending ? "jump" : "descend"], ms));
                run.Status(_vertical.Ascending ? "nav.ascend" : "nav.descend");
                if (_arrived || _finishAfterVertical) return Arrival.Approaching;
            }
        }
        if (_finishAfterVertical) return Arrival.Confirmed;
        if (_arrived) return FinishFlight(target, run);

        double takeoffRadius = target.Teleport != null ? Math.Max(target.Radius, 12.0) : target.Radius;
        if (target.Kind == WaypointKind.Takeoff && (remaining <= takeoffRadius || (target.Teleport != null && remaining > 28.0)))
        {
            if (remaining > takeoffRadius)
            {
                return Skip(run, "nav.originFar", $"dist={remaining:F1}m here={here.X:F1},{here.Y:F1}");
            }
            if (scene.Flying)
            {
                run.Status("nav.flying");
                return FinishFlight(target, run);
            }
            if (_launchedAt != 0)
                return run.NowMs - _launchedAt < 3500
                    ? Arrival.Approaching
                    : Skip(run, "nav.launchFailed", $"mode={_game.Settings.TakeoffMode} mounted={scene.Mounted}");
            _atOriginSince ??= run.NowMs;
            // The mounted and flight indicators can lag the first world frame after teleportation.
            long stable = run.NowMs - _atOriginSince.Value;
            if (stable < 450 || scene.Mounted && stable < 1800)
            {
                run.Status("nav.checkFlight");
                return Arrival.Approaching;
            }
            if (scene.Mounted) return Skip(run, "nav.stillMounted", $"dist={remaining:F1}m");
            run.Log.Add("nav.takeoff", $"mode={_game.Settings.TakeoffMode} dist={remaining:F1}m");
            run.Status("nav.takeoff");
            _launchedAt = run.NowMs;
            if (_game.Settings.TakeoffMode == "shortcut")
            {
                _game.Key(run, scene, "takeoff", 120);
                return Arrival.Approaching;
            }
            for (int press = 0; press < 3; press++)
            {
                if (press != 0) await Task.Delay(180, token).ConfigureAwait(false);
                if (!_game.IsCurrent(frame) || !_game.Foreground) return Arrival.Approaching;
                _game.Key(run, scene, "jump", 650);
            }
            return Arrival.Approaching;
        }
        if (remaining + 2 < _best)
        {
            if (double.IsFinite(_best)) _reanchors = 0;
            _best = remaining;
        }
        var result = _movement.Advance(frame, scene, target, here, _canContinue, run, token);
        if (result == DriveResult.Moving && _game.Foreground && _game.IsCurrent(frame))
            _rotation.Tick(run, scene, target, remaining, _movement.Speed, _movement.Cruising(run.NowMs), _vertical.Pending);
        switch (result)
        {
            case DriveResult.Arrived:
                _atDestination = true;
                if (target.Kind == WaypointKind.Land)
                {
                    _movement.Halt(run, true);
                    if (!scene.Flying) return Arrival.Confirmed;
                    _landingAt = run.NowMs;
                    run.Send(new(InputKind.Hold, _game.Settings.Bindings["descend"], 350));
                    run.Status("nav.land");
                    return Arrival.Approaching;
                }
                if (target.Travel == Travel.Air) return FinishFlight(target, run);
                if (target.Kind != WaypointKind.Interact) return Arrival.Confirmed;
                return Interact(scene, run);
            case DriveResult.NoPath:
                _movement.Halt(run, true);
                return Recovery(run, "nav.gap");
            case DriveResult.NeedHeading:
                _movement.Halt(run, true);
                if (_headingFallbacks++ < 2)
                {
                    _position.RequestHeadingFallback();
                    run.Status("nav.heading");
                    return Arrival.Approaching;
                }
                return Recovery(run, "nav.heading");
            case DriveResult.Blocked:
            case DriveResult.Reanchor:
                return Recovery(run, "nav.reanchor");
            default:
                _atDestination = false;
                return Arrival.Approaching;
        }
    }

    private Arrival FinishFlight(Waypoint point, RunContext run)
    {
        // A previous smooth action may outlast a short segment. Never overlap opposite inputs.
        if (_vertical.Pending)
        {
            if (point.AltitudeSeconds == 0 && !_lastPoint && point.Kind == WaypointKind.Pass)
                return Arrival.Confirmed;
            _movement.Halt(run, true);
            _arrived = true;
            return Arrival.Approaching;
        }
        if (point.AltitudeSeconds == 0) return Arrival.Confirmed;
        _vertical.Start(point.AltitudeSeconds);
        if (point.AltitudeMode == AltitudeMode.Smooth && !_lastPoint) return Arrival.Confirmed;
        _movement.Halt(run, true);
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

    private static Arrival Skip(RunContext run, string reason, string detail = "")
    {
        run.Fail(reason, detail);
        return Arrival.Skip;
    }

    private Arrival Recovery(RunContext run, string reason)
    {
        _movement.Halt(run, false);
        if (_target is { Kind: WaypointKind.Takeoff } or { Travel: Travel.Air } || _reanchors >= 2)
            return Skip(run, reason == "nav.reanchor" ? "nav.stalled" : reason);
        run.Log.Add(reason);
        _reanchors++;
        var nearest = _anchors.Where(p => !_used.Contains(p))
            .OrderBy(p => p.DistanceTo(_target!.Position)).Select(p => (WorldPoint?)p).FirstOrDefault();
        if (nearest is { } anchor) _used.Add(anchor);
        _position.Reset(nearest);
        _movement.Reset();
        _wasControlling = false;
        return Arrival.Approaching;
    }
}
